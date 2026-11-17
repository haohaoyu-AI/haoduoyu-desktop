import {digest, idOf, LOCAL_OWNER_ID} from '../frontend/web/local/common.mjs';
import {OFFLINE_STORES} from '../frontend/web/offline/db.mjs';
import {desktopBackupInTransaction} from './logical-backup.mjs';
import {planTodoImport, TODO_TARGET_FORMAT, validateTodoImportBinding} from './todos.mjs';
import {recheckTodoTarget} from './recheck.mjs';

const ORIGIN = 'todo-import-origin-v1';
const RECEIPT = 'todo-import-receipt-v1';
const BATCH_LIMIT = 500;
const stores = ['entities', 'meta'];

function fail(code, message) {
  throw Object.assign(new Error(message), {code});
}

/**
 * Add-only import for a dedicated synthetic database. The caller supplies the
 * database, never a path; this module is not loaded by the normal desktop page.
 */
export function createTodoImportSession(options) {
  return createSession(options, false);
}

/** Desktop use only. The host pins the origin, storage and local owner. */
export function createDesktopTodoImportSession(options) {
  return createSession(options, true);
}

function createSession({db, binding} = {}, requireBackup) {
  validateTodoImportBinding(binding);
  const pinned = Object.freeze({...binding});
  const {sourceNamespace, sourceOwnerId, targetOwnerId} = pinned;
  if (!db || typeof db.transaction !== 'function') fail('IMPORT_BAD_REQUEST', 'An import database is required.');
  if (requireBackup && targetOwnerId !== LOCAL_OWNER_ID) {
    fail('IMPORT_BAD_REQUEST', 'The fixed desktop target owner is required.');
  }
  if (!requireBackup && (!sourceNamespace.startsWith('synthetic:') || targetOwnerId === LOCAL_OWNER_ID)) {
    fail('IMPORT_SYNTHETIC_ONLY', 'This stage requires a synthetic source and a separate test owner.');
  }

  const scope = 'local:v1:' + targetOwnerId;
  const key = (...parts) => JSON.stringify([scope, ...parts]);
  const originKey = origin => key(ORIGIN, origin.sourceNamespace, origin.sourceOwnerId, origin.sourceId);
  const originPrefix = key(ORIGIN).slice(0, -1) + ',';
  const reviews = new WeakMap();
  const emptyTarget = {format: TODO_TARGET_FORMAT, owner_id: targetOwnerId, entities: [], origins: []};

  function mapping(id) {
    return {sourceNamespace, sourceOwnerId, sourceId: id, targetId: id};
  }

  async function readProof(receipt, receiptId) {
    if (idOf(receiptId) !== receiptId) fail('IMPORT_RECEIPT', 'The receipt identifier is invalid.');
    const payload = receipt?.payload;
    if (receipt?.key !== key(RECEIPT, receiptId) || receipt?.state !== 'applied' ||
        payload?.receiptId !== receiptId || payload.targetOwnerId !== targetOwnerId ||
        payload.before !== 'absent' || !Array.isArray(payload.ids) || !payload.ids.length ||
        payload.ids.length > BATCH_LIMIT || new Set(payload.ids).size !== payload.ids.length ||
        receipt.proof !== await digest(payload)) {
      fail('IMPORT_RECEIPT', 'The active import receipt could not be verified.');
    }
    return payload;
  }

  async function snapshot(tx) {
    const entities = (await tx.getAll('entities')).filter(row => row.scope === scope && row.kind === 'todo');
    const metadata = new Map((await tx.getAll('meta')).map(row => [row.key, row]));
    const origins = [];
    const checked = new Map();
    for (const row of metadata.values()) {
      if (!row.key.startsWith(originPrefix)) continue;
      const origin = row.origin;
      if (!checked.has(row.receiptId)) {
        const receipt = metadata.get(key(RECEIPT, row.receiptId));
        checked.set(row.receiptId, await readProof(receipt, row.receiptId));
      }
      const payload = checked.get(row.receiptId);
      if (!origin || row.key !== originKey(origin) || origin.sourceId !== origin.targetId ||
          payload.sourceNamespace !== origin.sourceNamespace || payload.sourceOwnerId !== origin.sourceOwnerId ||
          !payload.ids.includes(origin.targetId)) {
        fail('IMPORT_METADATA', 'An existing origin has no matching import receipt.');
      }
      origins.push(origin);
    }
    return {...emptyTarget, entities, origins};
  }

  async function preview(source) {
    // Validate before cloning or awaiting, so an invalid envelope never reaches storage.
    planTodoImport(source, emptyTarget, pinned);
    if (source.todos.length > BATCH_LIMIT) fail('IMPORT_BATCH_LIMIT', 'At most 500 todos can be staged at a time.');
    const staged = structuredClone(source);
    const target = await db.transaction(stores, 'readonly', snapshot);
    const plan = planTodoImport(staged, target, pinned);
    const items = plan.entries.map(entry => Object.freeze({
      id: entry.proposal.id, status: entry.status, reason: entry.reason
    }));
    const review = Object.freeze({counts: plan.counts, items: Object.freeze(items)});
    reviews.set(review, {staged, target});
    return review;
  }

  async function commit(review, backupSha256) {
    const saved = reviews.get(review);
    if (!saved) fail('IMPORT_REVIEW_REQUIRED', 'A review from this session is required.');
    const {staged, target} = saved;
    if (review.counts.conflicts) fail('IMPORT_CONFLICT', 'Resolve all conflicts before applying the batch.');
    if (requireBackup && (typeof backupSha256 !== 'string' || !/^[a-f0-9]{64}$/.test(backupSha256))) {
      fail('IMPORT_BACKUP_REQUIRED', 'A verified saved backup is required before applying.');
    }
    const sourceSha256 = await digest(staged);
    return db.transaction(requireBackup ? OFFLINE_STORES : stores, 'readwrite', async tx => {
      const current = await snapshot(tx);
      if (!recheckTodoTarget(staged, target, current, pinned).targetSnapshotUnchanged) {
        fail('IMPORT_STALE', 'The target changed since review. Review it again.');
      }
      if (requireBackup && (await desktopBackupInTransaction(tx)).sha256 !== backupSha256) {
        fail('IMPORT_BACKUP_STALE', 'The desktop database changed after the backup was prepared.');
      }
      const plan = planTodoImport(staged, current, pinned);
      const rows = plan.entries.filter(entry => entry.status === 'new').map(entry => entry.proposal);
      const exactDuplicates = plan.counts.exactDuplicates;
      if (!rows.length) return {receiptId: null, inserted: 0, exactDuplicates};
      const origins = rows.map(row => mapping(row.id));
      // Ensure the resulting snapshot still fits the supported contract on replay.
      planTodoImport(staged, {...current, entities: [...current.entities, ...rows],
        origins: [...current.origins, ...origins]}, pinned);

      const receiptId = globalThis.crypto.randomUUID();
      const receiptKey = key(RECEIPT, receiptId);
      if (await tx.get('meta', receiptKey)) fail('IMPORT_METADATA', 'The receipt identifier is already occupied.');
      for (const [index, row] of rows.entries()) {
        if (await tx.get('entities', row.key) || await tx.get('meta', originKey(origins[index]))) {
          fail('IMPORT_CONFLICT', 'An import key is already occupied.');
        }
      }
      // All affected keys were absent. The undo journal is this verified empty
      // before-image plus the exact inserted IDs and the digest of their values.
      const payload = {receiptId, sourceNamespace, sourceOwnerId, targetOwnerId, sourceSha256,
        exportedAt: staged.exported_at, ids: rows.map(row => row.id), before: 'absent',
        ...(requireBackup ? {backupSha256} : {}),
        rowsSha256: await digest(rows)};
      await tx.put('meta', {key: receiptKey, state: 'applied', payload, proof: await digest(payload)});
      for (const [index, row] of rows.entries()) {
        const origin = origins[index];
        await tx.put('entities', row);
        await tx.put('meta', {key: originKey(origin), origin, receiptId});
      }
      return {receiptId, inserted: rows.length, exactDuplicates};
    });
  }

  async function verifyIn(tx, receiptId) {
    const receiptKey = key(RECEIPT, receiptId);
    const payload = await readProof(await tx.get('meta', receiptKey), receiptId);
    if (payload.sourceNamespace !== sourceNamespace || payload.sourceOwnerId !== sourceOwnerId) {
      fail('IMPORT_RECEIPT', 'The active import receipt could not be verified.');
    }
    const rows = [];
    for (const id of payload.ids) {
      if (idOf(id) !== id) fail('IMPORT_RECEIPT', 'An imported identifier is invalid.');
      const origin = mapping(id);
      const meta = await tx.get('meta', originKey(origin));
      const row = await tx.get('entities', key('todo', id));
      if (!row || !meta || meta.receiptId !== receiptId || meta.key !== originKey(origin) ||
          meta.origin?.targetId !== id || originKey(meta.origin) !== meta.key) {
        fail('IMPORT_CHANGED', 'An imported todo or its origin has changed or is missing.');
      }
      rows.push(row);
    }
    if (payload.rowsSha256 !== await digest(rows)) fail('IMPORT_CHANGED', 'Imported todo contents have changed.');
    return {receiptKey, rows};
  }

  function verify(receiptId) {
    return db.transaction(stores, 'readonly', async tx => {
      const {rows} = await verifyIn(tx, receiptId);
      return {verified: true, inserted: rows.length};
    });
  }

  function rollback(receiptId) {
    return db.transaction(stores, 'readwrite', async tx => {
      const {receiptKey, rows} = await verifyIn(tx, receiptId);
      const ids = new Set(rows.map(row => row.id));
      const hasHistory = (await tx.getAll('entities')).some(row =>
        row.scope === scope && row.kind === 'history' && row.value?.kind === 'todo' && ids.has(row.value.id));
      if (hasHistory) fail('IMPORT_CHANGED', 'An imported todo has local edit history.');
      for (const row of rows) {
        await tx.delete('entities', row.key);
        await tx.delete('meta', originKey(mapping(row.id)));
      }
      await tx.put('meta', {key: receiptKey, state: 'rolled-back'});
      return {removed: rows.length};
    });
  }

  return Object.freeze({preview, commit, verify, rollback});
}
