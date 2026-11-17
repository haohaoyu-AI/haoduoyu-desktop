import {createTodoImportSession} from '../../../../local-ui/import-planning/transaction.mjs';
import {createLocalApi} from '../../../../local-ui/frontend/web/local/api.mjs';
import {canonical} from '../../../../local-ui/frontend/web/local/common.mjs';
import {OFFLINE_STORES, openOfflineDB} from '../../../../local-ui/frontend/web/offline/db.mjs';

const database = 'haoduoyu-synthetic-todo-crash-v1';
const date = '2026-11-10';
const stamp = date + 'T00:00:00.000Z';
const binding = {
  sourceNamespace: 'synthetic:webview2-todo-crash',
  sourceOwnerId: 'c1000000-0000-4000-8000-000000000001',
  targetOwnerId: 'c2000000-0000-4000-8000-000000000001',
};
const scope = 'local:v1:' + binding.targetOwnerId;
const shared = {date, version: 2, created_at: stamp, updated_at: stamp};
const active = {...shared, id: 'c3000000-0000-4000-8000-000000000001', text: 'Synthetic crash 待办 🌱', completed: 1, deleted_at: null};
const deleted = {...shared, id: 'c3000000-0000-4000-8000-000000000002', text: 'Synthetic crash tombstone', completed: 0, deleted_at: stamp};
const source = {
  format: 'haoduoyu-business-todos-v1', namespace: binding.sourceNamespace, owner_id: binding.sourceOwnerId,
  exported_at: stamp, coverage: 'todos-only-v1', todos: [active, deleted],
};

const status = document.querySelector('#status');
const state = {ready: false, error: null, checkpoint: null};
let transactionStart = null;
let started = false;
let busy = false;
const requests = new Set();

window.todoImportCrashProbe = () => ({
  ...state,
  ...(state.checkpoint && transactionStart !== null
    ? {checkpoint: {...state.checkpoint, transactionAgeMs: performance.now() - transactionStart}}
    : {}),
});
window.haoduoyuLocalLifecycle = Object.freeze({
  requestFlush(id) { if (busy) return false; requests.add(id); return true; },
  status(id) { return {state: requests.has(id) ? 'complete' : 'unknown'}; },
});

function check(condition, message) {
  if (!condition) throw new Error(message);
}

function fail(error) {
  state.checkpoint = null;
  state.error = error?.message || 'Unexpected synthetic fixture failure';
  status.textContent = 'FAIL: ' + state.error;
}

const sessionFor = db => createTodoImportSession({db, binding});
const readStores = db => db.transaction(OFFLINE_STORES, 'readonly', async tx =>
  Object.fromEntries(await Promise.all(OFFLINE_STORES.map(async store => [store, await tx.getAll(store)]))));

async function checkEmpty(db) {
  const stored = await readStores(db);
  check(OFFLINE_STORES.every(store => stored[store].length === 0),
    'Expected all four stores to be empty; an interrupted import may have leaked data');
  const {counts} = await sessionFor(db).preview(source);
  check(counts.new === 2 && counts.exactDuplicates === 0 && counts.conflicts === 0,
    'Both synthetic IDs must still be available for import');
}

async function checkCommitted(db, receiptId) {
  const session = sessionFor(db);
  const verified = await session.verify(receiptId);
  check(verified.verified && verified.inserted === 2, 'Committed receipt or either row did not verify');

  const stored = await readStores(db);
  check(stored.entities.length === 2 && stored.meta.length === 3 && !stored.outbox.length && !stored.conflicts.length,
    'Committed store counts must be two todos, two mappings and one receipt');
  for (const item of source.todos) {
    const row = stored.entities.find(row => row.id === item.id);
    const expected = {key: JSON.stringify([scope, 'todo', item.id]), scope, kind: 'todo', id: item.id,
      value: {...item, completed: Boolean(item.completed)}};
    check(canonical(row) === canonical(expected), 'A committed todo has unexpected content');
  }
  const api = createLocalApi({db, ownerId: binding.targetOwnerId, now: () => Date.parse(stamp)});
  const visible = (await api('/todos?date=' + date)).items;
  check(visible.length === 1 && visible[0].id === active.id && visible[0].text === active.text,
    'The committed active row must be visible and the tombstone hidden');

  const review = await session.preview(source);
  check(review.counts.exactDuplicates === 2 && review.counts.conflicts === 0,
    'Committed origin mappings did not survive');
}

function stallAfterLastPut(db, phase) {
  const expected = ['todo-import-receipt-v1', 'todo', 'todo-import-origin-v1', 'todo', 'todo-import-origin-v1'];
  return {
    transaction(stores, mode, run) {
      if (mode !== 'readwrite') return db.transaction(stores, mode, run);
      const successes = [];
      transactionStart = performance.now();
      return db.transaction(stores, mode, tx => run({
        ...tx,
        async put(store, row) {
          const result = await tx.put(store, row);
          successes.push(JSON.parse(row.key)[1]);
          check(successes.at(-1) === expected[successes.length - 1], 'Unexpected import request order');
          if (successes.length === expected.length) {
            // Actual IDB requests succeeded, but the production transaction
            // callback still waits here and therefore cannot complete.
            state.checkpoint = {phase, requests: successes.length, successfulKinds: [...successes], committed: false};
            status.textContent = 'PENDING: receipt, todos and origins written inside an uncommitted transaction';
            await new Promise(() => {});
          }
          return result;
        },
      }));
    },
  };
}

async function runPhase(db, phase, receipt) {
  if (phase === 'import-reopen-empty') {
    await checkEmpty(db);
    state.checkpoint = {phase, verified: true, counts: {entities: 0, meta: 0, outbox: 0, conflicts: 0}};
    status.textContent = 'PASS: no partial rows, origins or receipt after forced termination';
    return;
  }
  if (phase === 'import-reopen-committed') {
    await checkCommitted(db, receipt);
    state.checkpoint = {phase, verified: true, receiptId: receipt, todos: 2, origins: 2};
    status.textContent = 'PASS: two rows, both origins and the confirmed receipt survived forced termination';
    return;
  }

  await checkEmpty(db);
  const pending = phase === 'import-crash-pending';
  const session = sessionFor(pending ? stallAfterLastPut(db, phase) : db);
  const result = await session.commit(await session.preview(source));
  check(!pending, 'Stalled transaction unexpectedly committed');
  check(result.inserted === 2 && typeof result.receiptId === 'string', 'Import did not commit both records');
  await checkCommitted(db, result.receiptId);
  state.checkpoint = {phase, committed: true, verified: true, receiptId: result.receiptId, todos: 2, origins: 2};
  status.textContent = 'COMMITTED: verified receipt, both todos and origins; waiting for forced termination';
}

openOfflineDB({name: database}).then(db => {
  window.todoImportCrashStart = (phase, receipt) => {
    if (started || !['import-crash-pending', 'import-crash-applied', 'import-reopen-empty', 'import-reopen-committed'].includes(phase)) {
      return false;
    }
    started = true;
    busy = true;
    runPhase(db, phase, receipt).catch(fail).finally(() => { busy = false; });
    return true;
  };
  state.ready = true;
  status.textContent = 'READY: dedicated synthetic test database';
}).catch(fail);
