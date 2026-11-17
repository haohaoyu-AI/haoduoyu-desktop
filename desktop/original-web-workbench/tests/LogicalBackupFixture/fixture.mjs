import {exportSyntheticBackup, inspectSyntheticBackup, restoreSyntheticBackup} from '../../../../local-ui/import-planning/logical-backup.mjs';
import {openOfflineDB, OFFLINE_STORES} from '../../../../local-ui/frontend/web/offline/db.mjs';
import {createLocalApi} from '../../../../local-ui/frontend/web/local/api.mjs';
import {canonical} from '../../../../local-ui/frontend/web/local/common.mjs';
import {activeId, activeText, date, occupied, ownerId, populate, rows, sourceName, targetName} from './data.mjs';

const marker = 'synthetic-committed-before-restart';
const controlName = 'haoduoyu-synthetic-native-backup-control-v1';
const corruptName = 'haoduoyu-synthetic-native-backup-corrupt-v1';
const conflictName = 'haoduoyu-synthetic-native-backup-conflict-v1';
const abortName = 'haoduoyu-synthetic-native-backup-abort-v1';
const controlKey = 'synthetic-logical-backup-seed';
const encoder = new TextEncoder();
const bytes = encoder.encode(__SYNTHETIC_BACKUP_JSON__);
const status = document.querySelector('#status');
const state = {ready: false, value: null, error: null};
window.fixture = state;

function check(condition, message) {
  if (!condition) throw new Error(message);
}

function fail(error) {
  state.error = error?.message || 'Synthetic logical backup check failed';
  status.textContent = 'FAIL: ' + state.error;
}

async function rejects(work, label) {
  try {
    await work();
  } catch {
    return;
  }
  throw new Error('Expected rejection: ' + label);
}

const open = name => openOfflineDB({name});
const empty = Object.fromEntries(OFFLINE_STORES.map(store => [store, []]));
const occupiedSnapshot = {...empty, meta: [occupied]};
const sorted = list => [...list].sort((a, b) => a.key === b.key ? 0 : a.key < b.key ? -1 : 1);
const expectedCounts = Object.fromEntries(OFFLINE_STORES.map(store => [store, rows[store].length]));

async function verifyRows(db, expected, label) {
  await db.transaction(OFFLINE_STORES, 'readonly', async tx => {
    for (const store of OFFLINE_STORES) {
      const actual = await tx.getAll(store);
      check(canonical(sorted(actual)) === canonical(sorted(expected[store])), label + ': mismatched ' + store);
    }
  });
}

async function verifyBackup(db) {
  const exported = await exportSyntheticBackup({db, name: sourceName});
  check(exported.length === bytes.length && exported.every((byte, index) => byte === bytes[index]),
    'Actual IndexedDB export differs from the separately saved backup file');
  const info = await inspectSyntheticBackup(bytes);
  check(info.name === sourceName && /^[a-f0-9]{64}$/.test(info.sha256) &&
    canonical(info.counts) === canonical(expectedCounts), 'Unexpected backup identity or store counts');
  return info.sha256;
}

async function checkRestored(db, sha256) {
  await verifyRows(db, rows, 'restored rows');
  const api = createLocalApi({db, ownerId, now: () => Date.parse(date + 'T00:00:00.000Z')});
  const {items} = await api('/todos?date=' + date);
  check(items.length === 1 && items[0].id === activeId && items[0].text === activeText && items[0].completed,
    'Restored local API did not expose exactly the active todo');
  let wrote = false;
  const replayDB = {
    transaction(stores, mode, callback) {
      return db.transaction(stores, mode, tx => callback({
        ...tx,
        put() { wrote = true; throw new Error('Restore replay attempted to write'); },
        delete() { wrote = true; throw new Error('Restore replay attempted to delete'); }
      }));
    }
  };
  const replay = await restoreSyntheticBackup({db: replayDB, name: targetName, bytes});
  check(!wrote && replay.status === 'already-restored' && replay.sha256 === sha256, 'Exact replay must be a no-op');
}

async function seed(control) {
  const source = await open(sourceName);
  let sha256;
  try {
    await populate(source);
    sha256 = await verifyBackup(source);
    await rejects(() => restoreSyntheticBackup({db: source, name: sourceName, bytes}), 'same database name');
    await verifyRows(source, rows, 'unchanged source');
  } finally { source.close(); }

  const target = await open(targetName);
  const corrupt = await open(corruptName);
  const conflict = await open(conflictName);
  const interrupted = await open(abortName);
  try {
    await verifyRows(target, empty, 'new target before restore');
    const restored = await restoreSyntheticBackup({db: target, name: targetName, bytes});
    check(restored.status === 'restored' && restored.sha256 === sha256 &&
      canonical(restored.counts) === canonical(expectedCounts), 'New target did not restore all four stores');
    await checkRestored(target, sha256);

    const changedJson = __SYNTHETIC_BACKUP_JSON__.replace('checksum-guard source', 'checksum-guard other');
    check(changedJson !== __SYNTHETIC_BACKUP_JSON__, 'Corruption fixture did not change the backup payload');
    const damaged = encoder.encode(changedJson);
    await rejects(() => inspectSyntheticBackup(damaged), 'corrupted checksum at inspection');
    await rejects(() => restoreSyntheticBackup({db: corrupt, name: corruptName, bytes: damaged}), 'corrupted backup restore');
    await verifyRows(corrupt, empty, 'corrupted input left target empty');

    await populate(conflict, occupiedSnapshot);
    await rejects(() => restoreSyntheticBackup({db: conflict, name: conflictName, bytes}), 'occupied target');
    await verifyRows(conflict, occupiedSnapshot, 'occupied target preserved');

    const writtenStores = new Set();
    const faultDB = {
      transaction(stores, mode, callback) {
        return interrupted.transaction(stores, mode, tx => callback({
          ...tx,
          async put(store, row) {
            await tx.put(store, row);
            writtenStores.add(store);
            if (writtenStores.size === 2) throw new Error('Injected failure after writes in two IndexedDB stores');
          }
        }));
      }
    };
    await rejects(() => restoreSyntheticBackup({db: faultDB, name: abortName, bytes}), 'injected restore failure');
    check(writtenStores.size === 2, 'The injected failure did not reach its planned write boundary');
    await verifyRows(interrupted, empty, 'atomic rollback after interrupted restore');
  } finally {
    for (const db of [target, corrupt, conflict, interrupted]) db.close();
  }
  await control.transaction(['meta'], 'readwrite', tx => tx.put('meta', {key: controlKey, sha256}));
  status.textContent = 'PASS: exact backup bytes, four stores, restore and replay, corrupted and occupied rejection, atomic abort';
}

async function verifyRestart(previous) {
  const source = await open(sourceName);
  const target = await open(targetName);
  const corrupt = await open(corruptName);
  const conflict = await open(conflictName);
  const interrupted = await open(abortName);
  try {
    check(await verifyBackup(source) === previous.sha256, 'Backup hash changed after a fresh process');
    await checkRestored(target, previous.sha256);
    await verifyRows(corrupt, empty, 'corrupted target empty after restart');
    await verifyRows(conflict, occupiedSnapshot, 'occupied target unchanged after restart');
    await verifyRows(interrupted, empty, 'aborted target empty after restart');
  } finally {
    for (const db of [source, target, corrupt, conflict, interrupted]) db.close();
  }
  status.textContent = 'PASS: backup bytes and all target outcomes reverified after process restart';
}

async function initialize() {
  const control = await open(controlName);
  const previous = await control.transaction(['meta'], 'readonly', tx => tx.get('meta', controlKey));
  let busy = false;
  const requests = new Set();
  window.haoduoyuLocalLifecycle = Object.freeze({
    requestFlush(id) { if (busy) return false; requests.add(id); return true; },
    status(id) { return {state: requests.has(id) ? 'complete' : 'unknown'}; }
  });
  window.fixtureSet = value => {
    if (value !== marker || previous || busy || state.value) return false;
    busy = true;
    seed(control).then(() => { state.value = marker; }).catch(fail).finally(() => {
      control.close();
      busy = false;
    });
    return true;
  };
  if (previous) {
    await verifyRestart(previous);
    control.close();
    state.value = marker;
  } else {
    status.textContent = 'READY: dedicated synthetic backup and restore fixture';
  }
  state.ready = true;
}

initialize().catch(fail);
