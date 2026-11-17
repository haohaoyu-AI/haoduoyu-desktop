import {assertOfflineData, entityKey, offlineValue} from '../frontend/web/offline/db.mjs';
import {createSnapshotSync} from '../frontend/web/offline/sync.mjs';
import {createConflictStore} from '../frontend/web/offline/conflict.mjs';
import {RETRY_DELAYS} from '../frontend/web/offline/outbox.mjs';

// Development-only extension: same entities/outbox/conflicts/meta stores, same
// snapshot verifier/conflict writer/lease key. The frozen outbox intentionally
// treats protocol 101 / work_reminder as unsupported and cannot dispatch it.
// Supply openPublicWorkspace(...).request; this adapter does not replace its
// persistent public binding, and does not open a database or network transport.
export const WORK_REMINDER_PROTOCOL = 101;
export const WORK_REMINDER_MAX_ATTEMPTS = 3;
const UUID = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/;
const HASH = /^[a-f0-9]{64}$/;
const FIELDS = ['id', 'date', 'source_key', 'summary', 'version', 'change_seq', 'created_at', 'updated_at', 'deleted_at'];
const active = row => !['acked', 'archived'].includes(row.status);
const stable = value => Array.isArray(value) ? value.map(stable) : value && typeof value === 'object' ?
  Object.fromEntries(Object.keys(value).sort().map(key => [key, stable(value[key])])) : value;
const canonical = value => JSON.stringify(stable(value));
const equal = (a, b) => canonical(a) === canonical(b);
const fail = (code, message) => Object.assign(new Error(message), {code});
const invalid = () => fail('DESKTOP_REMINDER_INVALID', '工作提醒字段或保存状态无效，原资料保留。');
function date(value) {
  if (typeof value !== 'string' || !/^(?!0000)\d{4}-\d{2}-\d{2}$/.test(value) ||
    !Number.isFinite(Date.parse(value + 'T00:00:00Z')) || new Date(value + 'T00:00:00Z').toISOString().slice(0, 10) !== value) throw invalid();
  return value;
}
function source(value) {
  if (typeof value !== 'string' || !/^[A-Za-z0-9_.:-]{1,100}$/.test(value)) throw invalid();
  return value;
}
function summary(value) {
  if (typeof value !== 'string' || !value.isWellFormed() || /[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]/.test(value)) throw invalid();
  const clean = value.replace(/\r\n?/g, '\n');
  if (new TextEncoder().encode(clean).byteLength > 16384) throw invalid();
  return clean;
}
function mutation(path, input) {
  if (!input || Object.keys(input).sort().join(',') !== 'body,method') throw invalid();
  const match = /^\/work-reminders\/([a-f0-9-]{36})(\/restore)?$/.exec(path);
  const method = input.method, body = input.body;
  if (!match || !UUID.test(match[1]) || !['PUT', 'DELETE', 'POST'].includes(method) ||
    Boolean(match[2]) !== (method === 'POST') || !body || typeof body !== 'object' || Array.isArray(body)) throw invalid();
  const keys = method === 'PUT' ? ['date', 'source_key', 'summary', 'version', 'save_id'] : ['version', 'save_id'];
  if (Object.keys(body).sort().join(',') !== keys.sort().join(',') || !UUID.test(body.save_id) ||
    !Number.isSafeInteger(body.version) || body.version < (method === 'PUT' ? 0 : 1) || body.version >= Number.MAX_SAFE_INTEGER) throw invalid();
  return {id: match[1], method, path, body: {...body, ...(method === 'PUT' ?
    {date: date(body.date), source_key: source(body.source_key), summary: summary(body.summary)} : {})}};
}
function checkedRow(value, tombstone = false) {
  if (!value || !UUID.test(value.id) || !Number.isSafeInteger(value.version) || value.version < 1 ||
    !Number.isSafeInteger(value.change_seq) || value.change_seq < 0 ||
    !['created_at', 'updated_at'].every(key => typeof value[key] === 'string' && Number.isFinite(Date.parse(value[key]))) ||
    value.deleted_at !== null && !(typeof value.deleted_at === 'string' && Number.isFinite(Date.parse(value.deleted_at)))) throw invalid();
  date(value.date);
  if (!tombstone || !value.deleted_at || Object.hasOwn(value, 'source_key')) source(value.source_key);
  if (!tombstone || !value.deleted_at || Object.hasOwn(value, 'summary')) if (summary(value.summary) !== value.summary) throw invalid();
  return Object.fromEntries(FIELDS.filter(key => value[key] !== undefined).map(key => [key, value[key]]));
}
const baseRow = value => checkedRow(value, true);
function visibleReminder(entity) {
  const value = offlineValue(entity), confirmed = entity?.reminder_api_confirmed;
  // Snapshot tombstones intentionally omit source_key/summary. Keep only a
  // same-version API receipt as evidence, never older deleted content.
  return !entity?.dirty && value?.deleted_at && confirmed &&
    ['id', 'date', 'version', 'change_seq', 'created_at', 'updated_at', 'deleted_at'].every(key => value[key] === confirmed[key]) ?
    {...confirmed, ...value} : value;
}
async function hash(value) {
  const result = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(canonical(value)));
  return [...new Uint8Array(result)].map(byte => byte.toString(16).padStart(2, '0')).join('');
}
async function apiRow(value) {
  const row = checkedRow(value);
  if (value.can_edit !== true || value.deleted !== (row.deleted_at !== null) ||
    value.content_hash !== await hash(row)) throw invalid();
  return {...row, can_edit: true, deleted: row.deleted_at !== null, content_hash: value.content_hash};
}
function fingerprint(value) {return canonical({method: value.method, path: value.path, body: value.body});}
function noChange(operation) {
  const base = operation.base;
  return Boolean(base && (operation.method === 'PUT' ? !base.deleted_at && base.summary === operation.body.summary :
    operation.method === 'DELETE' ? base.deleted_at !== null : base.deleted_at === null));
}
function desired(operation, row) {
  const base = operation.base, body = operation.body;
  if (row.id !== operation.source_id || row.version !== operation.expected_version + (noChange(operation) ? 0 : 1)) return false;
  if (base && ['id', 'date', 'source_key', 'created_at'].some(key => Object.hasOwn(base, key) && row[key] !== base[key])) return false;
  if (operation.method === 'PUT') return row.deleted_at === null && ['date', 'source_key', 'summary'].every(key => row[key] === body[key]);
  return (!Object.hasOwn(base || {}, 'summary') || row.summary === base.summary) &&
    (operation.method === 'DELETE' ? row.deleted_at !== null : row.deleted_at === null);
}
export function createWorkReminderAdapter({db, workspace, request, online = () => true, now = Date.now,
  uuid = () => crypto.randomUUID(), timeout = 20000}) {
  if (!db?.transaction || typeof request !== 'function' || workspace?.origin !== 'https://haoduoyu.xyz' ||
    !HASH.test(workspace.scopeId) || !UUID.test(workspace.profileId) || !Number.isSafeInteger(timeout) || timeout < 1 || timeout > 30000)
    throw new TypeError('Use the existing four-store DB and openPublicWorkspace session');
  const scope = workspace.scopeId, owner = uuid(), leaseKey = entityKey(scope, 'outbox-lease');
  const binding = Object.freeze({origin: workspace.origin, profileId: workspace.profileId, scopeId: scope});
  const capKey = entityKey(scope, 'work-reminder-capability'), receiptKey = id => entityKey(scope, 'work-reminder-ack:' + id);
  const state = {phase: 'idle', pending: 0, conflicts: 0, error: null};
  let flight = null;
  function canDispatch(operation) {
    try {
      const parsed = mutation(operation.path, {method: operation.method, body: operation.body});
      return operation.protocol === WORK_REMINDER_PROTOCOL && operation.entity_type === 'work_reminder' &&
        operation.scope === scope && UUID.test(operation.id) && operation.key === entityKey(scope, 'operation:' + operation.id) &&
        operation.source_id === parsed.id && operation.entity_id === 'work-reminder:' + parsed.id &&
        operation.save_id === parsed.body.save_id && operation.expected_version === parsed.body.version && equal(parsed.body, operation.body) &&
        Number.isSafeInteger(operation.attempts) && operation.attempts >= 0 &&
        Number.isSafeInteger(operation.seq) && operation.seq >= 1 &&
        Number.isSafeInteger(operation.created_at) && operation.created_at >= 0 &&
        Number.isSafeInteger(operation.next_attempt_at) && operation.next_attempt_at >= 0 &&
        (operation.claim_owner === null || UUID.test(operation.claim_owner)) &&
        (operation.expected_version === 0 ? operation.base === null :
          baseRow(operation.base).version === operation.expected_version && operation.base.id === operation.source_id);
    } catch {return false;}
  }
  const conflicts = createConflictStore({db, now, canDispatch});
  const snapshot = createSnapshotSync({db, request: (path, input) => network(path, input), getScope: () => scope, now, version: 2});
  async function network(path, input = {}) {
    if (!online()) throw fail('NETWORK_UNAVAILABLE', '当前离线，工作提醒仍保存在本机。');
    const reading = (input.method || 'GET') === 'GET';
    if (reading ? !(path === '/workbench-snapshot/index?version=2' ||
      /^\/workbench-snapshot\?date=\d{4}-\d{2}-\d{2}&version=2$/.test(path) ||
      /^\/work-reminders\?date=\d{4}-\d{2}-\d{2}$/.test(path)) : !mutation(path, {method: input.method, body: input.body})) throw invalid();
    const controller = new AbortController(); let timer;
    try {
      return await Promise.race([request(path, {...input, method: input.method || 'GET', signal: controller.signal}),
        new Promise((_, reject) => {timer = setTimeout(() => {controller.abort();
          reject(fail('OFFLINE_TIMEOUT', '保存结果尚未核实，原操作已保留。'));}, timeout);})]);
    } finally {clearTimeout(timer);}
  }
  async function queue() {
    return db.transaction(['outbox', 'conflicts'], 'readonly', async tx => ({
      operations: (await tx.getAll('outbox')).filter(row => row.scope === scope && row.entity_type === 'work_reminder' && active(row)),
      conflicts: (await tx.getAll('conflicts')).filter(row => row.scope === scope && row.operation?.entity_type === 'work_reminder' && row.resolved_at === null),
    }));
  }
  async function refresh() {
    const value = await queue(); state.pending = value.operations.length; state.conflicts = value.conflicts.length; return {...state};
  }
  async function enqueue(path, input) {
    const parsed = mutation(path, input), key = entityKey(scope, 'work-reminder:' + parsed.id);
    const result = await db.transaction(['entities', 'outbox', 'conflicts', 'meta'], 'readwrite', async tx => {
      if ((await tx.get('meta', capKey))?.can_edit !== true)
        throw fail('OFFLINE_SCOPE_REQUIRED', '请先联网核对工作提醒编辑能力。');
      const acknowledged = await tx.get('meta', receiptKey(parsed.body.save_id));
      if (acknowledged) {
        if (acknowledged.request !== fingerprint(parsed)) throw fail('IDEMPOTENCY_CONFLICT', '保存标识已用于其他内容。');
        return {replayed: true, confirmed: acknowledged.response};
      }
      const all = (await tx.getAll('outbox')).filter(row => row.scope === scope && active(row));
      const replay = all.find(row => row.save_id === parsed.body.save_id);
      if (replay) {
        if (!canDispatch(replay) || fingerprint(replay) !== fingerprint(parsed)) throw fail('IDEMPOTENCY_CONFLICT', '保存标识已用于其他内容。');
        return {operation: replay, document: replay.local};
      }
      if (all.length >= 1000) throw fail('OFFLINE_CACHE_LIMIT', '本机待同步队列已满，此输入尚未保存。');
      const entity = await tx.get('entities', key), visible = visibleReminder(entity);
      if (all.some(row => row.entity_id === 'work-reminder:' + parsed.id) || entity?.dirty || entity?.conflict)
        throw fail('DESKTOP_REMINDER_PENDING', '此工作提醒仍有待核对的保存或冲突，请先处理；新输入尚未写入。');
      if (visible?.version !== parsed.body.version && !(parsed.method === 'PUT' && parsed.body.version === 0 && !visible))
        throw fail('OFFLINE_CACHE_CHANGED', '工作提醒已有新版本，请重新读取。');
      if (parsed.method !== 'PUT' && !visible || parsed.method === 'PUT' && visible?.deleted_at)
        throw fail('DESKTOP_REMINDER_DELETED', '请先核对工作提醒的删除状态。');
      if (visible && parsed.method === 'PUT' && (visible.date !== parsed.body.date || visible.source_key !== parsed.body.source_key)) throw invalid();
      const base = visible ? baseRow(visible) : null, stamp = new Date(now()).toISOString();
      const operation = {id: uuid(), scope, entity_type: 'work_reminder', entity_id: 'work-reminder:' + parsed.id,
        source_id: parsed.id, protocol: WORK_REMINDER_PROTOCOL, method: parsed.method, path: parsed.path, body: parsed.body,
        expected_version: parsed.body.version, save_id: parsed.body.save_id, base, created_at: now(),
        attempts: 0, next_attempt_at: 0, status: 'queued', claim_owner: null, error: null};
      operation.key = entityKey(scope, 'operation:' + operation.id);
      const sequenceKey = entityKey(scope, 'outbox-sequence'), sequence = (await tx.get('meta', sequenceKey))?.value ?? 0;
      if (!Number.isSafeInteger(sequence) || sequence < 0 || sequence >= Number.MAX_SAFE_INTEGER) throw invalid();
      operation.seq = sequence + 1;
      operation.local = {...base, ...(parsed.method === 'PUT' ? {date: parsed.body.date, source_key: parsed.body.source_key, summary: parsed.body.summary} : {}),
        id: parsed.id, version: parsed.body.version + (noChange(operation) ? 0 : 1), change_seq: base?.change_seq || 0,
        created_at: base?.created_at || stamp, updated_at: noChange(operation) ? base.updated_at : stamp,
        deleted_at: parsed.method === 'DELETE' ? base.deleted_at || stamp : null};
      assertOfflineData(operation);
      await tx.put('outbox', operation);
      await tx.put('meta', {key: sequenceKey, value: operation.seq});
      await tx.put('entities', {...entity, key, scope, entity_id: operation.entity_id,
        server: entity?.server || null, local: operation.local, dirty: true});
      return {operation, document: operation.local};
    });
    await refresh(); return result;
  }
  async function read(day, {includeDeleted = false} = {}) {
    date(day);
    if (online()) {
      const value = await network('/work-reminders?date=' + day);
      if (value?.date !== day || value.can_edit !== true || !Array.isArray(value.items) || value.items.length > 100) throw invalid();
      const ids = new Set();
      for (const raw of value.items) {
        const row = await apiRow(raw);
        if (row.date !== day || row.deleted_at || ids.has(row.id)) throw invalid(); ids.add(row.id);
      }
      await snapshot.pull({date: day});
      await db.transaction(['meta'], 'readwrite', tx => tx.put('meta', {key: capKey, can_edit: true}));
    }
    return db.transaction(['entities', 'meta'], 'readonly', async tx => {
      const cap = await tx.get('meta', capKey);
      const items = (await tx.getAll('entities')).filter(row => row.scope === scope && row.entity_id.startsWith('work-reminder:') &&
        (!row.remote_missing || row.dirty)).map(visibleReminder).filter(row => row?.date === day && (includeDeleted || !row.deleted_at));
      return {date: day, can_edit: cap?.can_edit === true, items, offline: !online()};
    });
  }
  async function lease(release = false) {
    return db.transaction(['meta'], 'readwrite', async tx => {
      const current = await tx.get('meta', leaseKey);
      if (release) {if (current?.owner === owner) await tx.delete('meta', leaseKey); return;}
      if (current && current.owner !== owner && current.expires_at > now()) return false;
      await tx.put('meta', {key: leaseKey, owner, expires_at: now() + 90000}); return true;
    });
  }
  async function claim(operation) {
    return db.transaction(['outbox', 'meta'], 'readwrite', async tx => {
      const held = await tx.get('meta', leaseKey), current = await tx.get('outbox', operation.key);
      if (held?.owner !== owner || held.expires_at <= now() || !canDispatch(current) ||
        !['queued', 'unknown', 'sending'].includes(current.status) || current.next_attempt_at > now() ||
        current.attempts >= WORK_REMINDER_MAX_ATTEMPTS) return null;
      const next = {...current, status: 'sending', claim_owner: owner, attempts: current.attempts + 1};
      await tx.put('outbox', next); return next;
    });
  }
  async function acknowledge(operation, response) {
    const row = await apiRow(response);
    if (!desired(operation, row)) throw invalid();
    await db.transaction(['entities', 'outbox', 'meta'], 'readwrite', async tx => {
      const current = await tx.get('outbox', operation.key), key = entityKey(scope, operation.entity_id), entity = await tx.get('entities', key);
      if (!current || current.claim_owner !== owner || current.status !== 'sending') throw fail('DESKTOP_REMINDER_CLAIM_CHANGED', '保存核对已由其他窗口接管。');
      if (entity?.server?.version > row.version) throw fail('OFFLINE_CACHE_CHANGED', '本机已有较新版本，原保存等待核对。');
      await tx.put('meta', {key: receiptKey(operation.save_id), request: fingerprint(operation), response: row});
      await tx.put('entities', {...entity, key, scope, entity_id: operation.entity_id, server: row, local: null,
        reminder_api_confirmed: row, dirty: false, conflict: null, snapshot_hash: null, remote_missing: false, synced_at: now()});
      await tx.delete('outbox', operation.key);
    });
  }
  async function pending(operation, error) {
    const delay = Number.isFinite(error.retryAfterMs) && error.retryAfterMs >= 0 ? Math.min(error.retryAfterMs, 86400000) :
      RETRY_DELAYS[Math.min(operation.attempts - 1, RETRY_DELAYS.length - 1)];
    await db.transaction(['outbox'], 'readwrite', async tx => {
      const current = await tx.get('outbox', operation.key);
      if (current?.claim_owner === owner && current.status === 'sending') await tx.put('outbox', {...current,
        status: error.status === 400 || error.status === 413 ? 'blocked' : 'unknown', claim_owner: null,
        next_attempt_at: now() + delay, error: error.code || 'REMINDER_RESULT_UNKNOWN'});
    });
  }
  async function run() {
    state.error = null;
    if (!online()) {state.phase = 'offline'; return refresh();}
    if (!await lease()) {state.phase = 'busy'; return refresh();}
    state.phase = 'syncing'; let unknownUnproven = false;
    try {
      // Reuse the complete verified snapshot, including tombstones. A live-list
      // omission alone never proves deletion or a successful unknown write.
      await snapshot.pull();
      for (const item of (await queue()).operations.sort((a, b) => a.created_at - b.created_at || a.key.localeCompare(b.key))) {
        if (!canDispatch(item)) continue;
        if (['unknown', 'sending'].includes(item.status)) {
          const entity = await db.transaction(['entities'], 'readonly', tx => tx.get('entities', entityKey(scope, item.entity_id)));
          const remote = entity?.server;
          // A missing receipt must never turn an uncertain old request into a
          // fresh business write. A newer entity version makes the server's
          // expected-version guard reject that case. Unchanged no-op replay is
          // also safe. Missing/old remote state is explicitly left for review.
          const unchanged = remote && noChange(item) && Object.entries(baseRow(remote)).every(([key, value]) => item.base?.[key] === value);
          if (!remote || !(remote.version > item.expected_version || unchanged)) {
            unknownUnproven = true; continue;
          }
        }
        if (!await lease()) throw fail('DESKTOP_REMINDER_CLAIM_CHANGED', '同步已由其他窗口接管。');
        const operation = await claim(item); if (!operation) continue;
        try {
          // No receipt GET exists. Re-send the exact save_id/body: the actual
          // Worker replays its receipt or reports VERSION_CONFLICT, never a new
          // operation. Do not infer success from matching text or absence.
          await acknowledge(operation, await network(operation.path, {method: operation.method, body: operation.body}));
        } catch (error) {
          if (error.status === 409) {
            await snapshot.pull();
            const entity = await db.transaction(['entities'], 'readonly', tx => tx.get('entities', entityKey(scope, operation.entity_id)));
            await conflicts.record({operation, remote: entity?.server || null, reason: error.code || 'version'});
          } else {await pending(operation, error); throw error;}
        }
      }
      await snapshot.pull(); state.phase = unknownUnproven ? 'needs-review' : 'synced';
      if (unknownUnproven) state.error = {code: 'DESKTOP_REMINDER_UNKNOWN_UNPROVEN', message: '尚无足够证据安全重发，此提醒的原保存结果仍待核实。'};
    } catch (error) {state.phase = error.code === 'OFFLINE_SCOPE_CHANGED' ? 'paused' : 'pending';
      state.error = {code: error.code || 'REMINDER_SYNC_FAILED', message: error.message,
        ...(Number.isInteger(error.status) ? {status: error.status} : {}),
        ...(Number.isFinite(error.retryAfterMs) ? {retryAfterMs: error.retryAfterMs} : {})};}
    finally {await lease(true);}
    await refresh();
    if (state.error && state.phase !== 'needs-review') return {...state};
    if (state.conflicts) state.phase = 'conflict';
    else if ((await queue()).operations.some(row => !canDispatch(row))) {
      state.phase = 'upgrade-required'; state.error = {code: 'DESKTOP_REMINDER_UNSUPPORTED', message: '有尚不支持的工作提醒保存格式，原操作已保留且未发送。'};
    } else if ((await queue()).operations.some(row => row.attempts >= WORK_REMINDER_MAX_ATTEMPTS)) {
      state.phase = 'needs-review'; state.error = {code: 'DESKTOP_REMINDER_RETRY_EXHAUSTED', message: '自动核对已达上限，保存结果仍待人工核实，原操作未删除。'};
    } else if (state.pending && state.phase === 'synced') state.phase = 'pending';
    return {...state};
  }
  function sync() {if (!flight) flight = run().finally(() => {flight = null;}); return flight;}
  return {workspace: binding, scope, enqueue, read, sync, queue, state, refresh, canDispatch};
}
