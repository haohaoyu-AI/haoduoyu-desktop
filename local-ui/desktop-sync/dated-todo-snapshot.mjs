import {entityKey, offlineValue} from '../frontend/web/offline/db.mjs';
import {byCreated, digest} from '../frontend/web/local/common.mjs';
import {SNAPSHOT_PULL_LIMITS} from '../frontend/web/offline/sync.mjs';

const identityKey = JSON.stringify(['haoduoyu-offline', 'last-verified-identity']);
const uuid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/;
const hash = /^[a-f0-9]{64}$/;
const DAY_MS = 86400000;

function includesWindowDate(row, date, days) {
  const value = row?.value;
  const coverage = value?.coverage;
  if (value?.partial !== true || !coverage || typeof coverage.from !== 'string' || typeof coverage.to !== 'string') return false;
  const from = Date.parse(coverage.from + 'T00:00:00Z'), to = Date.parse(coverage.to + 'T00:00:00Z');
  return Number.isFinite(from) && Number.isFinite(to) && (to - from) / DAY_MS === days - 1 &&
    new Date(from).toISOString().slice(0, 10) === coverage.from &&
    new Date(to).toISOString().slice(0, 10) === coverage.to && coverage.from <= date && coverage.to >= date;
}

function validTodo(value, id, date) {
  return value?.id === id && uuid.test(id) && value.date === date &&
    typeof value.text === 'string' && [true, false, 0, 1].includes(value.completed) &&
    Number.isSafeInteger(value.version) && value.version >= 0 &&
    Number.isFinite(Date.parse(value.created_at)) && Number.isFinite(Date.parse(value.updated_at));
}

// Project a day from the index committed by the existing v2 snapshot verifier.
// All metadata and entity reads share one transaction with the persisted binding.
export async function readDatedTodoSnapshot({db, workspace, date, now, windowedSnapshot = false}) {
  const day = Date.parse(date + 'T00:00:00Z');
  if (!Number.isFinite(day) || new Date(day).toISOString().slice(0, 10) !== date) return null;
  const scope = workspace.scopeId;
  const snapshot = await db.transaction(['meta', 'entities'], 'readonly', async tx => {
    const binding = await tx.get('meta', workspace.key);
    const cached = await tx.get('meta', identityKey);
    if (binding?.format !== 'haoduoyu-public-workspace-v1' || binding.scopeId !== scope ||
        binding.origin !== workspace.origin || binding.profileId !== workspace.profileId ||
        cached?.scope !== scope || cached.identity?.publicBusiness !== true || cached.identity.id !== 'public-business') return null;
    if (windowedSnapshot) {
      const names = ['snapshot-v2-date:' + date, 'snapshot-v2-window', 'snapshot-v2', 'snapshot-v2-archive',
        'snapshot-v2-progress', 'snapshot-v2-progress-archive'];
      const proofs = await Promise.all(names.map(name => tx.get('meta', entityKey(scope, name))));
      const [single, recent, ...legacy] = proofs;
      const candidates = [includesWindowDate(single, date, 1) ? single : null,
        includesWindowDate(recent, date, 60) ? recent : null,
        ...legacy.filter((row, offset) => row?.value && (offset < 2 || Array.isArray(row.value.covered_dates) &&
          row.value.covered_dates.includes(date) && !row.value.pending_dates?.includes(date)))];
      const candidate = candidates.filter(row => Number.isSafeInteger(row?.value?.verified_at))
        .sort((a, b) => b.value.verified_at - a.value.verified_at)[0];
      if (!candidate) return null;
      const rows = (await tx.getAll('entities')).filter(row => row.scope === scope && row.entity_id?.startsWith('todo:'));
      return {metadata: candidate.value, rows, partial: true};
    }
    const full = (await tx.get('meta', entityKey(scope, 'snapshot-v2')))?.value;
    const progress = full ? null : (await tx.get('meta', entityKey(scope, 'snapshot-v2-progress')))?.value;
    if (!full && (progress?.partial !== true || !Array.isArray(progress.covered_dates) ||
        !progress.covered_dates.includes(date) || !Array.isArray(progress.pending_dates) ||
        progress.pending_dates.includes(date))) return null;
    const rows = (await tx.getAll('entities')).filter(row => row.scope === scope && row.entity_id?.startsWith('todo:'));
    return {metadata: full ?? progress, rows, partial: !full};
  });
  if (!snapshot) return null;
  // Hashing can yield to the browser. Capture all rows in the transaction and
  // verify that captured view after IndexedDB has finished the read.
  return projectVerifiedDay(snapshot, scope, date, now());
}

async function projectVerifiedDay({metadata, rows, partial}, scope, date, time) {
  const {index, verified_at} = metadata;
  if (index?.snapshot_format !== 'haoduoyu-workbench-snapshot-v2' || index.scope_id !== scope ||
      index.projection !== 'current' || index.complete !== true || index.timezone !== 'Asia/Shanghai' ||
      !hash.test(index.manifest_hash) || index.index_hash !== index.manifest_hash ||
      !Array.isArray(index.entities) || index.entities.length > SNAPSHOT_PULL_LIMITS.maxEntities ||
      !Number.isSafeInteger(verified_at) || verified_at < 0 || verified_at > time) return null;
  if (await digest({snapshot_format: index.snapshot_format, scope_id: scope, entities: index.entities}) !== index.manifest_hash) return null;

  const byId = new Map(rows.map(row => [row.entity_id, row]));
  const expectedIds = new Set();
  const items = new Map();
  for (const expected of index.entities) {
    if (expected?.entity_type !== 'todo' || expected.date !== date) continue;
    const entityId = expected.entity_id;
    if (typeof entityId !== 'string' || !entityId.startsWith('todo:')) return null;
    const id = entityId.slice(5), entity = byId.get(entityId), server = entity?.server;
    if (!uuid.test(id) || expectedIds.has(entityId) ||
        !server || entity.key !== entityKey(scope, entityId) || entity.remote_missing ||
        !hash.test(expected.content_hash) || entity.snapshot_hash !== expected.content_hash ||
        server.id !== id || server.date !== date || server.updated_at !== expected.updated_at ||
        server.deleted_at !== expected.deleted_at) return null;
    // The verifier stores the raw snapshot record plus the ID and optional
    // template fields retained from a previous, matching-version API read.
    const {id: storedId, content_hash, template_id, template_version, template_active, ...record} = server;
    if (content_hash !== expected.content_hash || await digest(record) !== content_hash) return null;
    expectedIds.add(entityId);
    if (expected.deleted_at === null) {
      if (!validTodo(server, id, date) || server.version < 1 || server.deleted) return null;
      items.set(entityId, {...server, completed: Boolean(server.completed)});
    }
  }
  for (const entity of rows) {
    const server = entity.server;
    const excluded = entity.window_exclusion;
    const excludedByProof = excluded && excluded.manifest_hash === index.manifest_hash && excluded.date === date &&
      excluded.version === server?.version && excluded.updated_at === server?.updated_at &&
      excluded.snapshot_hash === (entity.snapshot_hash ?? null);
    if (server?.date === date && !entity.remote_missing && !server.deleted_at &&
        !expectedIds.has(entity.entity_id) && !excludedByProof) return null;
    if (!entity.dirty) continue;
    items.delete(entity.entity_id);
    const local = offlineValue(entity);
    if (local?.date !== date || local.deleted || local.deleted_at) continue;
    if (!validTodo(local, entity.entity_id.slice(5), date)) return null;
    items.set(entity.entity_id, local);
  }
  return {date, today: new Date(time + 8 * 3600000).toISOString().slice(0, 10),
    snapshot_complete: true, ...(partial ? {snapshot_partial: true} : {}), items: [...items.values()].sort(byCreated)};
}
