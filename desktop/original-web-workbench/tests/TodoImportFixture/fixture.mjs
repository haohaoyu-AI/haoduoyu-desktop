import {createTodoImportSession} from '../../../../local-ui/import-planning/transaction.mjs';
import {openOfflineDB} from '../../../../local-ui/frontend/web/offline/db.mjs';
import {createLocalApi} from '../../../../local-ui/frontend/web/local/api.mjs';

const database = 'haoduoyu-synthetic-todo-import-fixture-v1';
const marker = 'synthetic-committed-before-restart';
const receiptKey = 'synthetic-todo-import-fixture-receipt';
const binding = {
  sourceNamespace: 'synthetic:windows-webview2-fixture',
  sourceOwnerId: 'a1000000-0000-4000-8000-000000000001',
  targetOwnerId: 'a2000000-0000-4000-8000-000000000001',
};
const date = '2026-11-10';
const stamp = date + 'T00:00:00.000Z';
const shared = {date, version: 2, created_at: stamp, updated_at: stamp};
const active = {...shared, id: 'a3000000-0000-4000-8000-000000000001', text: 'Synthetic 待办 🐟', completed: 1, deleted_at: null};
const deleted = {...shared, id: 'a3000000-0000-4000-8000-000000000002', text: 'Synthetic tombstone', completed: 0, deleted_at: stamp};
const source = {
  format: 'haoduoyu-business-todos-v1',
  namespace: binding.sourceNamespace,
  owner_id: binding.sourceOwnerId,
  exported_at: stamp,
  coverage: 'todos-only-v1',
  todos: [active, deleted],
};
const scope = 'local:v1:' + binding.targetOwnerId;
const keyFor = row => JSON.stringify([scope, 'todo', row.id]);
const state = {ready: false, value: null, error: null};
const status = document.querySelector('#status');
window.fixture = state;

function check(condition, message) {
  if (!condition) throw new Error(message);
}

function fail(error) {
  state.error = error?.message || 'Synthetic importer check failed';
  status.textContent = 'FAIL: ' + state.error;
}

async function checkPersisted(db, importer, receiptId) {
  const verified = await importer.verify(receiptId);
  check(verified.verified === true && verified.inserted === 2, 'Committed receipt or row count did not verify');
  const stored = await db.transaction(['entities'], 'readonly', tx => tx.getAll('entities'));
  check(stored.length === 2, 'Expected exactly two persisted todo records');
  for (const expected of source.todos) {
    const row = stored.find(item => item.key === keyFor(expected))?.value;
    check(row && Object.keys(row).length === Object.keys(expected).length &&
      Object.entries(expected).every(([key, value]) => row[key] === (key === 'completed' ? value === 1 : value)),
    'Persisted todo content did not match the synthetic source');
  }
  const api = createLocalApi({db, ownerId: binding.targetOwnerId, now: () => Date.parse(stamp)});
  const visible = await api('/todos?date=' + date);
  check(visible.items.length === 1 && visible.items[0].id === active.id && visible.items[0].text === active.text,
    'Local todo API did not expose exactly the active imported record');
  const preview = await importer.preview(source);
  check(preview.counts.exactDuplicates === 2 && preview.counts.conflicts === 0, 'Replay preview did not detect exact duplicates');
  const replay = await importer.commit(preview);
  check(replay.inserted === 0 && replay.exactDuplicates === 2 && replay.receiptId === null, 'Replay was not a no-op');
}

async function initialize() {
  const db = await openOfflineDB({name: database});
  const importer = createTodoImportSession({db, binding});
  const previous = await db.transaction(['meta'], 'readonly', tx => tx.get('meta', receiptKey));
  if (previous) {
    await checkPersisted(db, importer, previous.receiptId);
    state.value = marker;
    status.textContent = 'PASS: receipt and both rows verified after process restart';
  } else {
    status.textContent = 'READY: empty synthetic import fixture';
  }
  let busy = false;
  window.fixtureSet = value => {
    if (value !== marker || previous || busy) return false;
    busy = true;
    (async () => {
      const review = await importer.preview(source);
      check(review.counts.new === 2 && review.counts.conflicts === 0, 'Expected two new records in the reviewed plan');
      const result = await importer.commit(review);
      check(result.inserted === 2 && typeof result.receiptId === 'string', 'Import did not commit both records');
      await checkPersisted(db, importer, result.receiptId);
      await db.transaction(['meta'], 'readwrite', tx => tx.put('meta', {key: receiptKey, receiptId: result.receiptId}));
      state.value = marker;
      status.textContent = 'PASS: committed, verified, and replayed as a no-op';
    })().catch(fail).finally(() => { busy = false; });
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
