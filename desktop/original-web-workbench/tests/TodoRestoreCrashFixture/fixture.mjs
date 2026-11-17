import {exportDesktopBackup, restoreDesktopBackupToRecoveryProfile} from '../../../../local-ui/import-planning/logical-backup.mjs';
import {canonical} from '../../../../local-ui/frontend/web/local/common.mjs';
import {OFFLINE_STORES, openOfflineDB} from '../../../../local-ui/frontend/web/offline/db.mjs';
import {rows} from './data.mjs';

const database = 'haoduoyu-synthetic-desktop-restore-crash-v1';
const backupJson = __SYNTHETIC_DESKTOP_BACKUP_JSON__;
const backupSha256 = __SYNTHETIC_DESKTOP_BACKUP_SHA256__;
const counts = Object.fromEntries(OFFLINE_STORES.map(store => [store, rows[store].length]));
const emptyCounts = Object.fromEntries(OFFLINE_STORES.map(store => [store, 0]));
const expectedWrites = OFFLINE_STORES.reduce((sum, store) => sum + counts[store], 0);
const phases = ['import-crash-pending', 'import-crash-applied', 'import-reopen-empty', 'import-reopen-committed'];
// The shared crash runner passes a GUID from the previous kill checkpoint.
// This is only a synthetic run identifier, never a restore receipt.
const runId = 'd1000000-0000-4000-8000-000000000001';
const kind = 'desktop-backup-restore';
const status = document.querySelector('#status');
const state = {ready: true, error: null, checkpoint: null};
const flushes = new Set();
let started = false;
let busy = false;
let transactionStart;

window.todoImportCrashProbe = () => ({
  ...state,
  ...(state.checkpoint && transactionStart !== undefined
    ? {checkpoint: {...state.checkpoint, transactionAgeMs: performance.now() - transactionStart}}
    : {})
});
window.haoduoyuLocalLifecycle = Object.freeze({
  requestFlush(id) { if (busy) return false; flushes.add(id); return true; },
  status(id) { return {state: flushes.has(id) ? 'complete' : 'unknown'}; }
});

function check(condition, message) {
  if (!condition) throw new Error(message);
}

function checkpoint(phase, details, message) {
  state.checkpoint = {phase, kind, backupSha256, ...details};
  status.textContent = message;
}

const open = () => openOfflineDB({name: database});
const restore = (verifyOnly, openDatabase = open) =>
  restoreDesktopBackupToRecoveryProfile({openDatabase, backupJson, backupSha256, verifyOnly});

async function useDatabase(work) {
  const db = await open();
  try { return await work(db); }
  finally { db.close(); }
}

async function checkEmpty() {
  await useDatabase(db => db.transaction(OFFLINE_STORES, 'readonly', async tx => {
    for (const store of OFFLINE_STORES) {
      check((await tx.getAll(store)).length === 0, 'Unexpected partial recovery data in ' + store);
    }
  }));
}

function checkResult(result, expected) {
  check(canonical(result) === canonical({status: expected, sha256: backupSha256, ...counts}),
    'Unexpected recovery status, digest or store counts');
}

async function verifyCommitted() {
  const openReadOnly = async () => {
    const db = await open();
    return {
      close: () => db.close(),
      transaction(stores, mode, work) {
        check(mode === 'readonly', 'Verify-only reconciliation must use a read-only transaction');
        return db.transaction(stores, mode, work);
      }
    };
  };
  checkResult(await restore(true, openReadOnly), 'already-restored');
  checkResult(await restore(true, openReadOnly), 'already-restored');
  const exported = await useDatabase(db => exportDesktopBackup(db));
  check(exported.sha256 === backupSha256 && exported.json === backupJson,
    'A fresh export of the recovery database must match the exact bytes in all four stores');
}

function stallAfterWrites(db, phase) {
  return {
    close: () => db.close(),
    transaction(stores, mode, work) {
      check(mode === 'readwrite' && canonical(stores) === canonical(OFFLINE_STORES),
        'Restore did not open one transaction across all four stores');
      const pending = new Map(OFFLINE_STORES.map(store => [store, new Map(rows[store].map(row => [row.key, row]))]));
      const successfulWrites = [];
      transactionStart = performance.now();
      return db.transaction(stores, mode, tx => work({
        ...tx,
        async put(store, row) {
          const expected = pending.get(store)?.get(row.key);
          check(expected && canonical(row) === canonical(expected), 'Unexpected recovery write in ' + store);
          const result = await tx.put(store, row);
          pending.get(store).delete(row.key);
          successfulWrites.push(store);
          if (successfulWrites.length === expectedWrites) {
            check([...pending.values()].every(entries => entries.size === 0), 'Not all backup rows were written');
            // The IndexedDB requests returned success, but this callback is
            // still held open and the adapter has not requested transaction completion.
            checkpoint(phase, {requests: successfulWrites.length, successfulWrites, committed: false, counts},
              'PENDING: five recovery writes finished inside an uncommitted transaction');
            await new Promise(() => {});
          }
          return result;
        }
      }));
    }
  };
}

async function verifyEmptyThenRetry(phase) {
  await checkEmpty();
  try {
    await restore(true);
    throw new Error('Verify-only unexpectedly accepted the interrupted recovery');
  } catch (error) {
    check(error.code === 'BACKUP_TARGET_CONFLICT', 'Verify-only did not reject the empty recovery database');
  }
  await checkEmpty();
  checkResult(await restore(false), 'restored');
  await verifyCommitted();
  checkpoint(phase, {verified: true, beforeRetry: emptyCounts, retryStatus: 'restored', counts, verifyOnlyChecks: 2},
    'PASS: all four stores were empty after forced termination, then a new restore verified');
}

async function run(phase, priorRunId) {
  check(expectedWrites === 5, 'The restore crash fixture must have exactly five writes');
  switch (phase) {
    case 'import-crash-pending':
      await checkEmpty();
      await restore(false, async () => stallAfterWrites(await open(), phase));
      throw new Error('Stalled recovery unexpectedly committed');
    case 'import-crash-applied':
      await checkEmpty();
      checkResult(await restore(false), 'restored');
      await verifyCommitted();
      checkpoint(phase, {committed: true, verified: true, receiptId: runId, counts, verifyOnlyChecks: 2},
        'COMMITTED: full recovery bytes and repeated verify-only checked; waiting for forced termination');
      break;
    case 'import-reopen-empty':
      await verifyEmptyThenRetry(phase);
      break;
    case 'import-reopen-committed':
      check(priorRunId === runId, 'The synthetic run identifier from the earlier kill fence did not match');
      await verifyCommitted();
      checkpoint(phase, {verified: true, receiptId: runId, counts, verifyOnlyChecks: 2},
        'PASS: all four stores and the exact backup digest survived forced termination');
      break;
  }
}

window.todoImportCrashStart = (phase, priorRunId) => {
  if (started || !phases.includes(phase)) return false;
  started = true;
  busy = true;
  run(phase, priorRunId).catch(error => {
    state.checkpoint = null;
    state.error = error?.message || 'Unexpected desktop recovery fixture error';
    status.textContent = 'FAIL: ' + state.error;
  }).finally(() => { busy = false; });
  return true;
};
status.textContent = 'READY: dedicated synthetic desktop recovery database';
