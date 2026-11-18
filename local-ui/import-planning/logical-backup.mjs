import {OFFLINE_STORES} from '../frontend/web/offline/db.mjs';
import {canonical, digest, LOCAL_DATABASE_NAME, LOCAL_SCOPE} from '../frontend/web/local/common.mjs';

const FORMAT = 'haoduoyu-synthetic-logical-backup-v1';
const DESKTOP_FORMAT = 'haoduoyu-desktop-logical-backup-v1';
const MAX_BYTES = 16 * 1024 * 1024;
const MAX_RECORDS = 10000;
const MAX_NODES = 200000;
const MAX_DEPTH = 32;
const encoder = new TextEncoder();
const digestPattern = /^[a-f0-9]{64}$/;
const forbidden = /^(?:auth|authorization|cookie|cookies|headers|csrf[_-]?token|access[_-]?token|refresh[_-]?token|token(?:[_-]?hash)?|password(?:[_-]?hash)?|credential[s]?|session[_-]?(?:key|token)|secret|__proto__|constructor|prototype)$/i;

function fail(message, code = 'BACKUP_INVALID') {
  throw Object.assign(new Error(message), {code});
}

function syntheticName(name) {
  if (typeof name !== 'string' || !/^haoduoyu-synthetic-[a-z0-9-]{1,64}$/.test(name)) {
    fail('An explicit synthetic database name is required.');
  }
}

function exactObject(value, fields) {
  return value !== null && typeof value === 'object' && Object.getPrototypeOf(value) === Object.prototype &&
    Object.keys(value).length === fields.length && fields.every(field => Object.hasOwn(value, field));
}

function validateString(value, budget) {
  if (!value.isWellFormed() || value.length > MAX_BYTES) fail('A backup string is invalid.');
  budget.bytes += encoder.encode(value).length;
  if (budget.bytes > MAX_BYTES) fail('Backup content exceeds the byte limit.');
}

function validateValue(value, depth, budget) {
  if (++budget.nodes > MAX_NODES || depth > MAX_DEPTH) fail('Backup content exceeds structure limits.');
  if (value === null || typeof value === 'boolean') return;
  if (typeof value === 'number' && Number.isFinite(value) && !Object.is(value, -0)) return;
  if (typeof value === 'string') { validateString(value, budget); return; }
  if (!value || typeof value !== 'object') fail('Backup content must be lossless JSON data.');
  const descriptors = Object.getOwnPropertyDescriptors(value);
  const keys = Reflect.ownKeys(descriptors);
  if (Array.isArray(value) && Object.getPrototypeOf(value) === Array.prototype) {
    if (keys.length !== value.length + 1) fail('Backup arrays must contain only dense elements.');
    for (let i = 0; i < value.length; i++) {
      const descriptor = descriptors[i];
      if (!descriptor?.enumerable || !Object.hasOwn(descriptor, 'value')) fail('Backup array element is invalid.');
      validateValue(descriptor.value, depth + 1, budget);
    }
    return;
  }
  if (Object.getPrototypeOf(value) !== Object.prototype) fail('Backup objects must contain only plain data.');
  for (const key of keys) {
    const descriptor = descriptors[key];
    if (typeof key !== 'string' || forbidden.test(key) || !descriptor.enumerable ||
        !Object.hasOwn(descriptor, 'value')) fail('Backup contains a prohibited or invalid field.');
    validateString(key, budget);
    validateValue(descriptor.value, depth + 1, budget);
  }
}

function validateStores(stores) {
  if (!exactObject(stores, OFFLINE_STORES)) fail('Backup must contain exactly the four logical stores.');
  const counts = {}, budget = {bytes: 0, nodes: 0};
  let total = 0;
  for (const name of OFFLINE_STORES) {
    const rows = stores[name];
    if (!Array.isArray(rows) || (total += rows.length) > MAX_RECORDS) fail('Backup exceeds the record limit.');
    validateValue(rows, 0, budget);
    let previous;
    for (const row of rows) {
      if (!row || Object.getPrototypeOf(row) !== Object.prototype || typeof row.key !== 'string' ||
          !row.key || row.key.length > 4096 || (previous !== undefined && row.key <= previous)) {
        fail('Backup record keys must be unique, bounded and ordered.');
      }
      previous = row.key;
    }
    counts[name] = rows.length;
  }
  return counts;
}

async function readStores(tx) {
  const stores = {};
  for (const name of OFFLINE_STORES) {
    const rows = await tx.getAll(name);
    stores[name] = rows.sort((a, b) => a?.key < b?.key ? -1 : a?.key > b?.key ? 1 : 0);
  }
  return stores;
}

async function decodeBackup(bytes, format = FORMAT) {
  if (!(bytes instanceof Uint8Array) || bytes.byteLength === 0 || bytes.byteLength > MAX_BYTES) {
    fail('Backup bytes are missing or exceed the limit.');
  }
  let text, envelope;
  try {
    text = new TextDecoder('utf-8', {fatal: true, ignoreBOM: true}).decode(bytes);
    envelope = JSON.parse(text);
  } catch {
    fail('Backup must contain valid UTF-8 JSON.');
  }
  if (!exactObject(envelope, ['payload', 'sha256']) ||
      !exactObject(envelope.payload, ['format', 'name', 'stores']) ||
      envelope.payload.format !== format || typeof envelope.sha256 !== 'string' ||
      !digestPattern.test(envelope.sha256)) fail('Backup format or checksum field is invalid.');
  const {payload, sha256} = envelope;
  if (format === FORMAT) syntheticName(payload.name);
  else if (payload.name !== LOCAL_DATABASE_NAME) fail('Backup has the wrong desktop database identity.');
  const counts = validateStores(payload.stores);
  if (canonical(envelope) !== text || sha256 !== await digest(payload)) {
    fail('Backup content does not match its canonical encoding or checksum.');
  }
  return {payload, sha256, counts};
}

async function encodeBackup(stores, format, name) {
  validateStores(stores);
  const payload = {format, name, stores};
  const json = canonical({payload, sha256: await digest(payload)});
  const bytes = encoder.encode(json);
  if (bytes.byteLength > MAX_BYTES) fail('Encoded backup exceeds the byte limit.');
  return {json, bytes};
}

/** Export a consistent synthetic logical snapshot as bytes independent of IndexedDB. */
export async function exportSyntheticBackup({db, name}) {
  syntheticName(name);
  const stores = await db.transaction(OFFLINE_STORES, 'readonly', readStores);
  return (await encodeBackup(stores, FORMAT, name)).bytes;
}

/** Exact saved bytes and full-file digest of all stores in the caller's transaction. */
export async function desktopBackupInTransaction(tx) {
  const {json, bytes} = await encodeBackup(await readStores(tx), DESKTOP_FORMAT, LOCAL_DATABASE_NAME);
  return {json, sha256: await digestBytes(bytes)};
}

async function digestBytes(bytes) {
  const result = await globalThis.crypto.subtle.digest('SHA-256', bytes);
  return [...new Uint8Array(result)].map(byte => byte.toString(16).padStart(2, '0')).join('');
}

export function exportDesktopBackup(db) {
  return db.transaction(OFFLINE_STORES, 'readonly', desktopBackupInTransaction);
}

export async function inspectSyntheticBackup(bytes) {
  const {payload, sha256, counts} = await decodeBackup(bytes);
  return {name: payload.name, sha256, counts};
}

/** Validate bytes before any write, then compare or restore all stores in one transaction. */
export async function restoreSyntheticBackup({db, name, bytes}) {
  syntheticName(name);
  const backup = await decodeBackup(bytes);
  if (name === backup.payload.name) fail('Restore requires a separate synthetic database.');
  return restoreBackup(db, backup);
}

/** Recovery check for a desktop backup. The restore destination must be separate. */
export async function restoreDesktopBackupToSynthetic({db, name, bytes}) {
  syntheticName(name);
  return restoreBackup(db, await decodeBackup(bytes, DESKTOP_FORMAT));
}

async function readDesktopBackup(backupJson) {
  if (typeof backupJson !== 'string' || backupJson.length > MAX_BYTES || !backupJson.isWellFormed()) {
    fail('Backup text is invalid or exceeds the byte limit.');
  }
  const bytes = encoder.encode(backupJson);
  const backup = await decodeBackup(bytes, DESKTOP_FORMAT);
  return {backup, fileSha256: await digestBytes(bytes)};
}

/** Inspect a canonical desktop backup without opening a storage adapter. */
export async function inspectDesktopBackupText(backupJson) {
  const {backup, fileSha256} = await readDesktopBackup(backupJson);
  return {format: backup.payload.format, name: backup.payload.name, sha256: fileSha256, ...backup.counts};
}

/** Only a native-authorized, physically separate profile may call this path. */
export async function restoreDesktopBackupToRecoveryProfile({openDatabase, backupJson, backupSha256, verifyOnly}) {
  if (typeof verifyOnly !== 'boolean') fail('The recovery mode must be explicit.', 'IMPORT_BAD_REQUEST');
  if (typeof backupSha256 !== 'string' || !digestPattern.test(backupSha256)) {
    fail('The reviewed backup file hash is required.', 'BACKUP_DIGEST_MISMATCH');
  }
  const {backup, fileSha256} = await readDesktopBackup(backupJson);
  if (fileSha256 !== backupSha256) fail('The backup file differs from review.', 'BACKUP_DIGEST_MISMATCH');
  const db = await openDatabase();
  try {
    const {status, counts} = await restoreBackup(db, backup, verifyOnly);
    return {status, sha256: fileSha256, ...counts};
  } finally {
    db.close();
  }
}

export function isInitialEmptyComposer(row) {
  const format = 'haoduoyu-local-composer-v1';
  if (!exactObject(row, ['key', 'format', 'scope', 'kind', 'identity', 'text', 'revision', 'writeId']) ||
      row.format !== format || row.scope !== LOCAL_SCOPE || row.text !== '' || row.revision !== 1 ||
      typeof row.writeId !== 'string' ||
      !/^[a-f0-9]{8}-[a-f0-9]{4}-[1-8][a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}:1$/.test(row.writeId) ||
      row.key !== JSON.stringify([LOCAL_SCOPE, format, row.kind, row.identity])) return false;
  if (row.kind === 'future') return row.identity === '';
  if (row.kind !== 'todo' || typeof row.identity !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(row.identity)) return false;
  const date = new Date(row.identity + 'T00:00:00.000Z');
  return Number.isFinite(date.getTime()) && date.toISOString().slice(0, 10) === row.identity;
}

function restoredContents(current, backedUp, verifyOnly) {
  if (!verifyOnly) return current;
  // Closing the frozen workbench can journal previously absent empty slots.
  // An extra first-write placeholder has no user input. Preserve it in place
  // and continue comparing every backed-up key and all other current values.
  const backupKeys = new Set(backedUp.meta.map(row => row.key));
  return {...current, meta: current.meta.filter(row => backupKeys.has(row.key) || !isInitialEmptyComposer(row))};
}

function restoreBackup(db, {payload, sha256, counts}, verifyOnly = false) {
  return db.transaction(OFFLINE_STORES, verifyOnly ? 'readonly' : 'readwrite', async tx => {
    const current = await readStores(tx);
    if (verifyOnly || OFFLINE_STORES.some(store => current[store].length > 0)) {
      validateStores(current);
      if (canonical(restoredContents(current, payload.stores, verifyOnly)) !== canonical(payload.stores)) {
        fail('The restore target already contains different data.', 'BACKUP_TARGET_CONFLICT');
      }
      return {status: 'already-restored', counts, sha256};
    }
    if (!OFFLINE_STORES.some(store => counts[store] > 0)) return {status: 'already-restored', counts, sha256};
    for (const store of OFFLINE_STORES) {
      for (const row of payload.stores[store]) await tx.put(store, row);
    }
    return {status: 'restored', counts, sha256};
  });
}
