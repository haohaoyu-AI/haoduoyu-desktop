import {createTodoImportSession} from '../../../../local-ui/import-planning/transaction.mjs';
import {createLocalApi} from '../../../../local-ui/frontend/web/local/api.mjs';
import {digest} from '../../../../local-ui/frontend/web/local/common.mjs';
import {OFFLINE_STORES, openOfflineDB} from '../../../../local-ui/frontend/web/offline/db.mjs';

const marker = 'synthetic-committed-before-restart';
const checkpointKey = 'synthetic-todo-recovery-checkpoint-v1';
const database = 'haoduoyu-synthetic-todo-recovery-v1';
const date = '2026-11-10';
const stamp = date + 'T00:00:00.000Z';
const binding = {
  sourceNamespace: 'synthetic:webview2-todo-recovery',
  sourceOwnerId: 'b1000000-0000-4000-8000-000000000001',
  targetOwnerId: 'b2000000-0000-4000-8000-000000000001',
};
const scope = 'local:v1:' + binding.targetOwnerId;
const editNote = 'Synthetic edit retained 🐟';

function todo(number, deleted_at = null) {
  return {
    id: 'b3000000-0000-4000-8000-' + String(number).padStart(12, '0'),
    text: 'Synthetic recovery ' + number, date, completed: 0, version: 1,
    created_at: stamp, updated_at: stamp, deleted_at,
  };
}
const source = (...todos) => ({
  format: 'haoduoyu-business-todos-v1', namespace: binding.sourceNamespace,
  owner_id: binding.sourceOwnerId, exported_at: stamp, coverage: 'todos-only-v1', todos,
});
const abortedBatch = source(todo(1), todo(2, stamp));
const keptBatch = source(todo(3), todo(4, stamp));
const rolledBatch = source(todo(5), todo(6, stamp));
const editedBatch = source(todo(7), todo(8, stamp));
const sentinel = todo(9);
const key = (...parts) => JSON.stringify([scope, ...parts]);

const state = {ready: false, value: null, error: null};
const status = document.querySelector('#status');
const checks = document.querySelector('#checks');
window.fixture = state;

function check(condition, message) {
  if (!condition) throw new Error(message);
}

function passed(message) {
  const row = document.createElement('li');
  row.textContent = 'PASS: ' + message;
  checks.append(row);
}

function fail(error) {
  state.error = error?.message || 'Synthetic recovery check failed';
  status.textContent = 'FAIL: ' + state.error;
}

async function expectFailure(run, code, stage) {
  try { await run(); }
  catch (error) {
    check(error?.code === code && (!stage || error.stage === stage),
      'Expected ' + code + (stage ? ' at ' + stage : '') + ', received ' + (error?.message || error));
    return;
  }
  throw new Error('Unexpected successful transaction for ' + code);
}

async function snapshotHash(db) {
  const stores = await db.transaction(OFFLINE_STORES, 'readonly', async tx =>
    Promise.all(OFFLINE_STORES.map(store => tx.getAll(store))));
  const meta = OFFLINE_STORES.indexOf('meta');
  stores[meta] = stores[meta].filter(row => row.key !== checkpointKey);
  return digest(stores);
}

function writeStage(method, store, row) {
  if (store === 'entities') return method + ':entity';
  const [, kind] = JSON.parse(method === 'put' ? row.key : row);
  if (kind === 'todo-import-origin-v1') return method + ':origin';
  if (kind === 'todo-import-receipt-v1' && method === 'put') return method + ':' + row.state;
  throw new Error('Unexpected synthetic write to ' + store);
}

function withInterruption(db, expectedStage) {
  return {
    transaction(stores, mode, run) {
      if (mode !== 'readwrite') return db.transaction(stores, mode, run);
      return db.transaction(stores, mode, tx => {
        // Throw after the real IDB request succeeds, while the enclosing
        // production adapter transaction still controls commit or abort.
        const interruptible = method => async (store, row) => {
          const result = await tx[method](store, row);
          const stage = writeStage(method, store, row);
          if (stage === expectedStage) {
            throw Object.assign(new Error('Synthetic interruption after ' + stage),
              {code: 'SYNTHETIC_INTERRUPTION', stage});
          }
          return result;
        };
        return run({...tx, put: interruptible('put'), delete: interruptible('delete')});
      });
    },
  };
}

const importerFor = db => createTodoImportSession({db, binding});
const apply = async (importer, batch) => {
  const result = await importer.commit(await importer.preview(batch));
  check(result.inserted === batch.todos.length && typeof result.receiptId === 'string',
    'Expected the entire batch and receipt to commit');
  return result.receiptId;
};
const apiFor = db => createLocalApi({db, ownerId: binding.targetOwnerId, now: () => Date.parse(stamp)});

async function verifyOutcomes(db, receipts) {
  const importer = importerFor(db);
  const active = await importer.verify(receipts.kept);
  check(active.verified === true && active.inserted === 2, 'Interrupted rollback lost rows or active receipt');
  await expectFailure(() => importer.verify(receipts.rolled), 'IMPORT_RECEIPT');
  const rolled = await db.transaction(['meta'], 'readonly', tx =>
    tx.get('meta', key('todo-import-receipt-v1', receipts.rolled)));
  check(rolled?.state === 'rolled-back', 'Successful rollback left no terminal receipt');
  await expectFailure(() => importer.verify(receipts.edited), 'IMPORT_CHANGED');
  await expectFailure(() => importer.rollback(receipts.edited), 'IMPORT_CHANGED');

  for (const batch of [abortedBatch, rolledBatch]) {
    const {counts} = await importer.preview(batch);
    check(counts.new === 2 && counts.exactDuplicates === 0 && counts.conflicts === 0,
      'An aborted or rolled-back batch still has records or origin mappings');
  }
  const visible = (await apiFor(db)('/todos?date=' + date)).items;
  check(visible.length === 3 && visible.some(row => row.id === sentinel.id && row.text === sentinel.text) &&
    visible.some(row => row.id === keptBatch.todos[0].id) &&
    visible.some(row => row.id === editedBatch.todos[0].id && row.note === editNote),
  'Todo list lost the preserved original, surviving import, or edited todo');
}

async function seed(db) {
  check((await db.transaction(['entities', 'meta'], 'readonly', async tx =>
    (await tx.getAll('entities')).length + (await tx.getAll('meta')).length)) === 0,
  'Recovery seed requires a fresh isolated database');
  await apiFor(db)('/todos', {method: 'POST', body: {id: sentinel.id, date, text: sentinel.text}});
  const beforeImport = await snapshotHash(db);
  for (const stage of ['put:applied', 'put:entity', 'put:origin']) {
    const interrupted = importerFor(withInterruption(db, stage));
    const review = await interrupted.preview(abortedBatch);
    await expectFailure(() => interrupted.commit(review), 'SYNTHETIC_INTERRUPTION', stage);
    check(await snapshotHash(db) === beforeImport, 'Interrupted import leaked data at ' + stage);
  }
  passed('Import aborts after receipt, todo and origin writes');

  const importer = importerFor(db);
  const kept = await apply(importer, keptBatch);
  const beforeRollback = await snapshotHash(db);
  for (const stage of ['delete:entity', 'delete:origin', 'put:rolled-back']) {
    const interrupted = importerFor(withInterruption(db, stage));
    await expectFailure(() => interrupted.rollback(kept), 'SYNTHETIC_INTERRUPTION', stage);
    check(await snapshotHash(db) === beforeRollback, 'Interrupted rollback leaked data at ' + stage);
  }
  passed('Rollback aborts after todo delete, origin delete and terminal receipt write');

  const rolled = await apply(importer, rolledBatch);
  check((await importer.rollback(rolled)).removed === 2, 'Rollback did not remove the complete batch');
  const edited = await apply(importer, editedBatch);
  await apiFor(db)('/todos/' + editedBatch.todos[0].id + '/note',
    {method: 'PATCH', body: {note: editNote, version: 1}});
  const beforeRejection = await snapshotHash(db);
  const receipts = {kept, rolled, edited};
  await verifyOutcomes(db, receipts);
  check(await snapshotHash(db) === beforeRejection, 'Verification or refused rollback changed the database');
  await db.transaction(['meta'], 'readwrite', tx =>
    tx.put('meta', {key: checkpointKey, receipts, snapshot: beforeRejection}));
  passed('Successful rollback and safe refusal after edit');
}

async function initialize() {
  const db = await openOfflineDB({name: database});
  const checkpoint = await db.transaction(['meta'], 'readonly', tx => tx.get('meta', checkpointKey));
  if (checkpoint) {
    check(await snapshotHash(db) === checkpoint.snapshot, 'Restart data differs from completed seed state');
    await verifyOutcomes(db, checkpoint.receipts);
    check(await snapshotHash(db) === checkpoint.snapshot, 'Restart verification changed stored data');
    passed('Four stores match the prior process digest');
    passed('Active and terminal receipts, zero-leak aborts, and edited todo verified');
    state.value = marker;
    status.textContent = 'PASS: separate process reopened recovery evidence';
  } else {
    status.textContent = 'READY: empty synthetic recovery fixture';
  }

  let busy = false;
  let started = Boolean(checkpoint);
  window.fixtureSet = value => {
    if (value !== marker || started) return false;
    started = true;
    busy = true;
    seed(db).then(() => {
      state.value = marker;
      status.textContent = 'PASS: all six injected aborts and rollback checks completed';
    }).catch(fail).finally(() => { busy = false; });
    return true;
  };

  const requests = new Set();
  window.haoduoyuLocalLifecycle = Object.freeze({
    requestFlush(id) { if (busy) return false; requests.add(id); return true; },
    status(id) { return {state: requests.has(id) ? 'complete' : 'unknown'}; },
  });
  state.ready = true;
}

initialize().catch(fail);
