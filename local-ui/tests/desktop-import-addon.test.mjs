import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {setImmediate as nextTurn} from 'node:timers/promises';
import test from 'node:test';
import {createLocalApi} from '../frontend/web/local/api.mjs';
import {LOCAL_DATABASE_NAME, LOCAL_SCOPE} from '../frontend/web/local/common.mjs';
import {createMemoryDB, OFFLINE_STORES} from '../frontend/web/offline/db.mjs';
import {createDesktopImportController} from '../import-planning/desktop-addon.mjs';
import {restoreDesktopBackupToSynthetic} from '../import-planning/logical-backup.mjs';
import {TODO_SOURCE_FORMAT} from '../import-planning/todos.mjs';

const SOURCE_OWNER = '10000000-0000-4000-8000-000000000001';
const SOURCE_NAMESPACE = 'test-business:desktop-export';
const A = '20000000-0000-4000-8000-000000000001';
const B = '20000000-0000-4000-8000-000000000002';
const DATE = '2026-11-09';
const STAMP = DATE + 'T00:00:00.000Z';
const todo = (id = A, changes = {}) => ({
  id, date: DATE, text: '合成待办 🌱', completed: 1, version: 1, created_at: STAMP,
  updated_at: STAMP, deleted_at: null, ...changes,
});
const request = (...todos) => ({
  sourceJson: JSON.stringify({format: TODO_SOURCE_FORMAT, namespace: SOURCE_NAMESPACE, owner_id: SOURCE_OWNER,
    exported_at: STAMP, coverage: 'todos-only-v1', todos}),
  sourceOwnerId: SOURCE_OWNER,
  sourceNamespace: SOURCE_NAMESPACE,
});
const write = (db, store, row) => db.transaction([store], 'readwrite', tx => tx.put(store, row));
const stores = db => db.transaction(OFFLINE_STORES, 'readonly', async tx =>
  Object.fromEntries(await Promise.all(OFFLINE_STORES.map(async store => [store, await tx.getAll(store)]))));

function fixture(db = createMemoryDB(), openDatabase = async () => db, allowSticky = false) {
  let jobs = 0;
  const controller = createDesktopImportController({openDatabase, allowSticky});
  const operation = async (op, args) => {
    const id = 'job-' + ++jobs;
    assert.deepEqual(controller.start(op, id, args), {state: 'pending'});
    return result(controller, id);
  };
  return {db, operation};
}

async function result(controller, id) {
  const end = Date.now() + 10000;
  while (Date.now() < end) {
    const state = controller.poll(id);
    if (state.state !== 'pending') return state;
    await nextTurn();
  }
  assert.fail('Desktop import job did not settle');
}

function ok(state) {
  assert.equal(state.state, 'ok', JSON.stringify(state));
  return state.value;
}
const error = code => ({state: 'error', code});

test('sticky commands are opt-in and share the main todo transaction and version checks', async () => {
  const input = {method: 'POST', path: '/todos', body: {id: A, date: DATE, text: '合成便签待办'}};
  const off = fixture(undefined, async () => assert.fail('Disabled command opened storage'));
  assert.deepEqual(await off.operation('stickyTodo', input), error('IMPORT_BAD_REQUEST'));

  const db = createMemoryDB();
  const main = createLocalApi({db});
  const {operation} = fixture(db, async () => db, true);
  const call = args => operation('stickyTodo', args);
  const dayToken = async () => ok(await operation('stickyDayToken', {date: DATE}));
  const empty = await dayToken();
  assert.match(empty, /^[a-f0-9]{64}$/);
  assert.deepEqual(await call({...input, path: '/memos'}), error('IMPORT_BAD_REQUEST'));
  assert.deepEqual(await call({...input, body: {...input.body, template_id: B}}), error('IMPORT_BAD_REQUEST'));
  assert.equal(ok(await call(input)).version, 1);
  const created = await dayToken();
  assert.notEqual(created, empty);
  const path = '/todos/' + A;
  assert.equal((await main(path)).text, input.body.text);
  await main(path, {method: 'PATCH', body: {completed: true, version: 1}});
  const completed = await dayToken();
  assert.notEqual(completed, created);
  const toggle = {method: 'PATCH', path, body: {completed: false, version: 1}};
  assert.deepEqual(await call(toggle), error('IDEMPOTENCY_CONFLICT'));
  assert.equal(await dayToken(), completed);
  assert.equal((await main(path)).completed, true);
  toggle.body.version = 2;
  assert.equal(ok(await call(toggle)).version, 3);
  const read = ok(await call({method: 'GET', path: '/todos?date=' + DATE, body: null}));
  assert.deepEqual(read.items.map(row => [row.id, row.completed, row.version]), [[A, false, 3]]);
  assert.equal((await main(path)).completed, false);
});

test('standalone backup reads four stores without an import review and closes storage on success and error', async () => {
  const db = createMemoryDB();
  const transactions = [];
  let opens = 0, closes = 0;
  const {operation} = fixture(db, async () => {
    opens++;
    return {close: () => { closes++; }, transaction(stores, mode, work) {
      transactions.push({stores, mode});
      return db.transaction(stores, mode, work);
    }};
  });
  for (const store of OFFLINE_STORES) await write(db, store, {key: 'standalone-' + store, text: '合成备份'});
  const before = await stores(db);
  assert.deepEqual(await operation('backupExport', {name: 'another-db'}), error('IMPORT_BAD_REQUEST'));
  assert.equal(opens, 0);
  const backup = ok(await operation('backupExport', {}));
  assert.deepEqual(Object.keys(backup).sort(), ['json', 'sha256']);
  assert.equal(createHash('sha256').update(backup.json, 'utf8').digest('hex'), backup.sha256);
  assert.deepEqual(JSON.parse(backup.json).payload, {format: 'haoduoyu-desktop-logical-backup-v1',
    name: LOCAL_DATABASE_NAME, stores: before});
  assert.deepEqual(await stores(db), before);
  assert.equal(opens, 1);
  assert.equal(closes, 1);
  assert.deepEqual(transactions, [{stores: OFFLINE_STORES, mode: 'readonly'}]);

  await write(db, 'meta', {key: 'standalone-forbidden', secret: 'synthetic-test'});
  const beforeFailure = await stores(db);
  assert.deepEqual(await operation('backupExport', {}), error('BACKUP_INVALID'));
  assert.equal(opens, 2);
  assert.equal(closes, 2);
  assert.deepEqual(await stores(db), beforeFailure);
});

test('standalone export leaves the existing review intact and does not authorize an import', async () => {
  const {db, operation} = fixture();
  const {previewId} = ok(await operation('preview', request(todo())));
  const before = await stores(db);
  const independent = ok(await operation('backupExport', {}));
  const args = {previewId, backupSha256: independent.sha256};
  assert.deepEqual(await operation('commit', args), error('IMPORT_BACKUP_REQUIRED'));
  assert.deepEqual(await stores(db), before);
  const reviewBackup = ok(await operation('backup', {previewId}));
  assert.deepEqual(independent, reviewBackup);
  assert.deepEqual(ok(await operation('backupExport', {})), reviewBackup);
  assert.equal(ok(await operation('commit', args)).inserted, 1);
});

test('desktop preview is read-only and requires an exact backup before committing to the normal todo API', async () => {
  const {db, operation} = fixture();
  for (const store of OFFLINE_STORES) await write(db, store, {key: 'preserve-' + store, marker: '合成'});
  const initial = await stores(db);
  const source = request(todo(), todo(B, {deleted_at: STAMP}));
  const {previewId, newCount, duplicateCount, conflictCount, sourceOwnerId, sourceNamespace} =
    ok(await operation('preview', source));
  assert.deepEqual([newCount, duplicateCount, conflictCount], [2, 0, 0]);
  assert.equal(sourceOwnerId, SOURCE_OWNER);
  assert.equal(sourceNamespace, SOURCE_NAMESPACE);
  assert.deepEqual(await stores(db), initial);

  assert.deepEqual(await operation('commit', {previewId, backupSha256: '0'.repeat(64)}), error('IMPORT_BACKUP_REQUIRED'));
  const backup = ok(await operation('backup', {previewId}));
  assert.equal(createHash('sha256').update(backup.json, 'utf8').digest('hex'), backup.sha256);
  const envelope = JSON.parse(backup.json);
  assert.equal(envelope.payload.format, 'haoduoyu-desktop-logical-backup-v1');
  assert.equal(envelope.payload.name, LOCAL_DATABASE_NAME);
  assert.deepEqual(envelope.payload.stores, initial);
  const fresh = createMemoryDB();
  const recovery = await restoreDesktopBackupToSynthetic({db: fresh, name: 'haoduoyu-synthetic-desktop-recovery',
    bytes: new TextEncoder().encode(backup.json)});
  assert.equal(recovery.status, 'restored');
  assert.deepEqual(await stores(fresh), initial);

  const committed = ok(await operation('commit', {previewId, backupSha256: backup.sha256}));
  assert.equal(committed.inserted, 2);
  assert.equal(committed.exactDuplicates, 0);
  assert.equal(typeof committed.receiptId, 'string');
  const api = createLocalApi({db, now: () => Date.parse(STAMP)});
  const {items} = await api('/todos?date=' + DATE);
  assert.deepEqual(items.map(({id, text, completed}) => ({id, text, completed})), [{id: A, text: '合成待办 🌱', completed: true}]);
  assert.deepEqual(await operation('backup', {previewId}), error('IMPORT_REVIEW_REQUIRED'));

  const beforeReplay = await stores(db);
  const duplicate = ok(await operation('preview', source));
  assert.deepEqual([duplicate.newCount, duplicate.duplicateCount, duplicate.conflictCount], [0, 2, 0]);
  const replayBackup = ok(await operation('backup', {previewId: duplicate.previewId}));
  assert.deepEqual(ok(await operation('commit', {previewId: duplicate.previewId, backupSha256: replayBackup.sha256})),
    {receiptId: null, inserted: 0, exactDuplicates: 2});
  assert.deepEqual(await stores(db), beforeReplay);
});

test('the atomic commit compares every backed-up store and refuses any later unrelated change', async () => {
  for (const store of OFFLINE_STORES) {
    const {db, operation} = fixture();
    const {previewId} = ok(await operation('preview', request(todo())));
    const backup = ok(await operation('backup', {previewId}));
    await write(db, store, {key: 'synthetic-later-' + store, content: 'newer'});
    const beforeCommit = await stores(db);
    assert.deepEqual(await operation('commit', {previewId, backupSha256: backup.sha256}), error('IMPORT_BACKUP_STALE'), store);
    assert.deepEqual(await stores(db), beforeCommit, store);
  }
});

test('a current backup cannot be used to apply an outdated todo review', async () => {
  const {db, operation} = fixture();
  const {previewId} = ok(await operation('preview', request(todo())));
  const id = B;
  await write(db, 'entities', {key: JSON.stringify([LOCAL_SCOPE, 'todo', id]), scope: LOCAL_SCOPE,
    kind: 'todo', id, value: todo(id, {completed: false})});
  const backup = ok(await operation('backup', {previewId}));
  const beforeCommit = await stores(db);
  assert.deepEqual(await operation('commit', {previewId, backupSha256: backup.sha256}), error('IMPORT_STALE'));
  assert.deepEqual(await stores(db), beforeCommit);
});

test('invalid, oversized and duplicate-property sources never open the database', async () => {
  let opens = 0;
  const controller = createDesktopImportController({openDatabase: async () => { opens++; return createMemoryDB(); }});
  const valid = request(todo());
  const cases = [
    [{...valid, sourceJson: '{"format":"haoduoyu-matrix-d1-v9"}'}, 'IMPORT_SOURCE_INVALID'],
    [{...valid, sourceJson: valid.sourceJson.replace('"text":', String.raw`"t\u0065xt":"duplicate","text":`)}, 'IMPORT_SOURCE_INVALID'],
    [{...valid, sourceNamespace: 'wrong:source'}, 'IMPORT_SOURCE_INVALID'],
    [{...valid, sourceJson: ' '.repeat(1024 * 1024 + 1)}, 'IMPORT_SOURCE_LIMIT'],
  ];
  for (const [index, [args, code]] of cases.entries()) {
    const id = 'invalid-' + index;
    assert.deepEqual(controller.start('preview', id, args), {state: 'pending'});
    assert.deepEqual(await result(controller, id), error(code));
  }
  assert.equal(opens, 0);
});

test('the bridge serializes requests, consumes terminal results, and clears an empty staged review on cancel', async () => {
  let release;
  const opening = new Promise(resolve => { release = resolve; });
  const controller = createDesktopImportController({openDatabase: () => opening});
  assert.deepEqual(controller.start('preview', 'first', request()), {state: 'pending'});
  assert.deepEqual(controller.start('cancel', 'second'), error('IMPORT_BUSY'));
  assert.deepEqual(controller.poll('wrong'), error('IMPORT_NO_JOB'));
  release(createMemoryDB());
  const preview = ok(await result(controller, 'first'));
  assert.equal(preview.newCount, 0);
  assert.deepEqual(controller.poll('first'), error('IMPORT_NO_JOB'));
  assert.deepEqual(controller.start('cancel', 'second'), {state: 'pending'});
  assert.deepEqual(ok(await result(controller, 'second')), {cancelled: true});
  assert.deepEqual(controller.start('backup', 'third', {previewId: preview.previewId}), {state: 'pending'});
  assert.deepEqual(await result(controller, 'third'), error('IMPORT_REVIEW_REQUIRED'));
});

test('conflicts and invalid backup data never expose a backup or apply a write', async () => {
  const {db, operation} = fixture();
  await write(db, 'entities', {key: JSON.stringify([LOCAL_SCOPE, 'todo', A]), scope: LOCAL_SCOPE,
    kind: 'todo', id: A, value: todo(A, {completed: true})});
  const conflicting = ok(await operation('preview', request(todo())));
  assert.equal(conflicting.conflictCount, 1);
  assert.deepEqual(await operation('backup', {previewId: conflicting.previewId}), error('IMPORT_CONFLICT'));
  await write(db, 'meta', {key: 'synthetic-forbidden-field', secret: 'synthetic-test'});
  const before = await stores(db);
  const nonconflicting = ok(await operation('preview', request(todo(B))));
  assert.deepEqual(await operation('backup', {previewId: nonconflicting.previewId}), error('BACKUP_INVALID'));
  assert.deepEqual(await operation('commit', {previewId: nonconflicting.previewId, backupSha256: '0'.repeat(64)}), error('IMPORT_BACKUP_REQUIRED'));
  assert.deepEqual(await stores(db), before);
});

test('widget counts preserve note text and stale versions, notes share local storage and manual review', async () => {
  const {olderWidgetNotes,acknowledgeWidgetNote}=await import('../frontend/web/local/widget-note-review.mjs');
  const db=createMemoryDB(),main=createLocalApi({db});
  const {operation}=fixture(db,async()=>db,true);
  const call=(path,method,body)=>operation('stickyTodo',{method,path,body});
  const {today}=await main('/todos?date='+DATE);
  await main('/todos',{method:'POST',body:{id:A,date:today,text:'阅读'}});
  await main('/todos/'+A+'/note',{method:'PATCH',body:{note:'2/∞ 次 · 读书笔记',version:1}});
  const path='/todos/'+A+'/count';
  assert.equal(ok(await call(path,'POST',{version:2})).note,'3/∞ 次 · 读书笔记');
  assert.equal((await main('/todos/'+A)).version,3);
  assert.deepEqual(await call(path,'POST',{version:2}),error('VERSION_CONFLICT'));
  const note={version:0,save_id:B,date:today,text:'合成碎碎念',category:'work',labels:['工作']};
  assert.equal(ok(await call('/note-entries/'+B,'PUT',note)).text,note.text);
  assert.equal((await main('/note-entries/'+B)).category,'work');
  // Definite local refusals keep their code, so the widget can say what happened and keep writing.
  const C='20000000-0000-4000-8000-000000000003';
  assert.deepEqual(await call('/note-entries/'+C,'PUT',{...note,save_id:C,date:'2000-01-01'}),error('NOTES_TODAY_ONLY'));
  assert.deepEqual(await call('/todos/'+C+'/count','POST',{version:1}),error('NOT_FOUND'));
  // The review list is one index row, not a scan of every receipt in meta.
  assert.equal((await db.transaction(['meta'],'readonly',tx=>tx.getAll('meta'))).filter(row=>/widget-note-review/.test(row.key)).length,1);
  assert.equal((await olderWidgetNotes(db,today)).length,0);
  assert.deepEqual((await olderWidgetNotes(db,'9999-12-31')).map(row=>row.id),[B]);
  await acknowledgeWidgetNote(db,B);
  assert.equal((await olderWidgetNotes(db,'9999-12-31')).length,0);
  assert.equal((await main('/note-entries/'+B)).text,note.text);
});

test('the widget lists today\'s notes by category through the shared local API, and note writes wake the widget', async () => {
  const db=createMemoryDB(),main=createLocalApi({db});
  const {operation}=fixture(db,async()=>db,true);
  const call=(path,method='GET',body=null)=>operation('stickyTodo',{method,path,body});
  const {today}=await main('/todos?date='+DATE);
  const C='20000000-0000-4000-8000-000000000003';
  const posted=[],previous={chrome:globalThis.chrome,sync:globalThis.__haoduoyuDesktopTodoSync};
  globalThis.chrome={webview:{postMessage:message=>posted.push(message)}};
  globalThis.__haoduoyuDesktopTodoSync=true;
  try {
    await main('/note-entries/'+A,{method:'PUT',body:{version:0,save_id:A,date:today,text:'主窗口记的生活碎碎念',category:'life',labels:['生活']}});
    await main('/note-entries/'+B,{method:'PUT',body:{version:0,save_id:B,date:today,text:'主窗口记的工作碎碎念',category:'work',labels:['工作']}});
  } finally {
    globalThis.chrome=previous.chrome;globalThis.__haoduoyuDesktopTodoSync=previous.sync;
  }
  // A note written in the main window refreshes the widget the same way a todo does.
  assert.deepEqual(posted,['haoduoyu:todo-local-change','haoduoyu:todo-local-change']);
  const life=ok(await call('/note-entries?date='+today+'&category=life'));
  const work=ok(await call('/note-entries?date='+today+'&category=work'));
  assert.deepEqual(life.entries.map(row=>[row.id,row.text,row.category]),[[A,'主窗口记的生活碎碎念','life']]);
  assert.deepEqual(work.entries.map(row=>[row.id,row.text,row.category]),[[B,'主窗口记的工作碎碎念','work']]);
  assert.ok(life.entries[0].created_at,'the widget shows each note\'s time');
  // Only this read shape is open to the widget: no other query, method or body.
  for (const path of ['/note-entries?date='+today,'/note-entries?date='+today+'&category=life&x=1','/note-entries/'+A,'/note-entries/month?month='+today.slice(0,7)])
    assert.deepEqual(await call(path),error('IMPORT_BAD_REQUEST'),path);
  assert.deepEqual(await call('/note-entries?date='+today+'&category=life','GET',{}),error('IMPORT_BAD_REQUEST'));
  assert.deepEqual(await call('/note-entries/'+C,'DELETE',{version:1,save_id:C}),error('IMPORT_BAD_REQUEST'));
});
