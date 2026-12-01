import test from 'node:test';
import {createDesktopImportController} from '../import-planning/desktop-addon.mjs';
import {setImmediate as yieldJob} from 'node:timers/promises';
import assert from 'node:assert/strict';
import {createMemoryDB} from '../frontend/web/offline/db.mjs';
import {createLocalApi} from '../frontend/web/local/api.mjs';
import {importWebsiteWorkbench} from '../desktop-sync/release-workbench-import.mjs';
import {desktopTodoDetail,resolveDesktopTodo,prepareDesktopTodoSync, finishDesktopTodoSync, runDesktopTodoSync} from '../desktop-sync/desktop-todo-sync.mjs';
import {syntheticRecentWindow, syntheticId} from './fixtures/release-workbench.mjs';

const scope = 'f'.repeat(64), day = '2026-11-18', id = syntheticId(1), added = syntheticId(2);
const todo = (id, fields = {}) => ['todos', {source:'todo',entity_type:'todo',source_id:id,entity_id:'todo:'+id,
  date:day,text:'合成待办 ' + id.slice(-1),completed:0,...fields}];
const snapshot = (rows, owner=scope) => syntheticRecentWindow({scope:owner,day,rows});
const make = (api, id) => api('/todos',{method:'POST',body:{id,text:'合成待办 '+id.slice(-1),date:day}});
const toggle = (api,id,version,completed) => api('/todos/'+id,{method:'PATCH',body:{completed,version}});
const items = async api => (await api('/todos?date='+day)).items;
const all = (db,store) => db.transaction([store],'readonly',tx=>tx.getAll(store));
const options = (db, time=1000) => ({db, now:()=>time});
const prepare = async (db, rows, canWrite=true, time=1000) => prepareDesktopTodoSync(
  {scope,window:await snapshot(rows),canWrite}, options(db,time));
const finish = (db,op,outcome) => finishDesktopTodoSync({scope,operationId:op.operationId,outcome},options(db));

test('upgrade discovers only standalone create receipts and projects website changes into the original API',async()=>{
  const db=createMemoryDB(), api=createLocalApi({db});
  await importWebsiteWorkbench({scope,windows:[await snapshot([todo(id)])],aiReports:[]},{db});
  await make(api,added);
  let result=await prepare(db,[todo(id,{version:2,completed:1}),todo(syntheticId(3))]);
  assert.equal(result.changed,2);
  assert.deepEqual(result.operations.map(x=>[x.id,x.method]),[[added,'POST']]);
  assert.equal((await items(api)).find(t=>t.id===id).completed,true);
  await finish(db,result.operations[0],'accepted');
  result=await prepare(db,[todo(id,{version:2,completed:1}),todo(syntheticId(3)),todo(added)]);
  assert.deepEqual([result.operations.length,result.pending,result.conflicts],[0,0,0]);
  assert.equal((await all(db,'outbox')).length,0);
});

// The main window and the desktop widget create through the same local API and receipt queue.
const createdOffline=[
  ['main window',async(db,api)=>{await make(api,added);}],
  ['desktop widget',async(db,api)=>{
    const widget=createDesktopImportController({allowSticky:true,openDatabase:async()=>db});
    widget.start('stickyTodo','offline-widget',{path:'/todos',method:'POST',body:{id:added,date:day,text:'合成待办 '+added.slice(-1)}});
    let receipt;
    do {await yieldJob();receipt=widget.poll('offline-widget');} while(receipt.state==='pending');
    assert.equal(receipt.state,'ok');
    assert.equal((await api('/todos/'+added)).id,added);
  }],
];
for(const [source,create] of createdOffline)
test('no network starts with a durable local receipt from the '+source+'; reopening retries an unchanged version but never duplicates a committed create',async()=>{
  const db=createMemoryDB(), api=createLocalApi({db});
  await create(db,api);
  const offline={read:async()=>{throw Error('offline');}};
  await assert.rejects(runDesktopTodoSync({db,transport:offline}),/offline/);
  db.close();
  let writes=0, rows=[];
  const transport={read:async()=>({scope,window:await snapshot(rows),canWrite:true}),
    write:async(bound,op)=>{
      assert.equal(bound,scope); assert.equal(op.body.id,added); writes++;
      if(writes===1)throw Error('disconnected before commit');
      rows=[todo(added)]; throw Error('response lost after commit');
    }};
  await runDesktopTodoSync({...options(db),transport});
  assert.equal((await all(db,'outbox'))[0].status,'unknown');
  await runDesktopTodoSync({...options(db,17000),transport});
  db.close();
  const result=await runDesktopTodoSync({...options(db,34000),transport});
  assert.deepEqual([result.pending,result.conflicts,writes],[0,0,2]);
  assert.equal((await items(createLocalApi({db}))).length,1);
});

test('conflicting desktop completion and website edit retain both alternatives through restart',async()=>{
  const db=createMemoryDB(), api=createLocalApi({db});
  await importWebsiteWorkbench({scope,windows:[await snapshot([todo(id)])],aiReports:[]},{db});
  await toggle(api,id,1,true);
  const server=todo(id,{version:2,note:'网页合成修改'});
  const check=await prepare(db,[server]);
  assert.deepEqual([check.conflicts,check.operations.length],[1,0]);
  db.close();
  assert.equal((await items(createLocalApi({db})))[0].completed,true);
  assert.equal((await all(db,'conflicts'))[0].remote.note,'网页合成修改');
  assert.equal((await prepare(db,[server])).conflicts,1);
});

test('two queued local revisions use the independently verified server base and replay only one at a time',async()=>{
  const db=createMemoryDB(), api=createLocalApi({db});
  await make(api,added); await toggle(api,added,1,true);
  const first=await prepare(db,[]);
  assert.equal(first.operations.length,1);
  assert.deepEqual((await prepare(db,[])).operations,[]);
  await finish(db,first.operations[0],'accepted');
  const second=await prepare(db,[todo(added)]);
  assert.equal(second.operations.length,1);
  assert.deepEqual(second.operations[0].body,{completed:true,version:1});
  await finish(db,second.operations[0],'accepted');
  assert.equal((await prepare(db,[todo(added,{version:2,completed:1})])).pending,0);
  assert.equal((await items(api))[0].completed,true);
});

test('text edits wait for their own server capability without interfering with other records',async()=>{
  const db=createMemoryDB(), api=createLocalApi({db});
  const before=[todo(id,{version:3,completed:1,note:'保留备注'}),todo(added)];
  await prepare(db,before);
  const edit=text=>api('/todos/'+id+'/text',{method:'PATCH',body:{text,version:3}});
  const saved=await edit('  修改合成事项  ');
  assert.equal((await edit('修改合成事项')).version,saved.version);
  await assert.rejects(edit('旧版本不覆盖'),{status:409});
  assert.deepEqual([saved.id,saved.text,saved.version,saved.completed,saved.note,saved.date],
    [id,'修改合成事项',4,true,'保留备注',day]);
  await toggle(api,added,1,true);
  const parked=await prepare(db,before);
  assert.deepEqual([parked.pending,parked.textPending,parked.conflicts],[2,1,0]);
  assert.deepEqual(parked.operations.map(op=>op.id),[added]);
  await finish(db,parked.operations[0],'accepted');
  db.close();
  const confirmedCompletion=[before[0],todo(added,{version:2,completed:1})];
  const ready=await prepareDesktopTodoSync({scope,window:await snapshot(confirmedCompletion),
    canWrite:true,canWriteText:true},options(db));
  assert.deepEqual([ready.pending,ready.textPending,ready.conflicts],[1,0,0]);
  const [operation]=ready.operations;
  assert.deepEqual([operation.method,operation.path,operation.body],
    ['PATCH','/todos/'+id+'/text',{text:'修改合成事项',version:3}]);
  await finish(db,operation,'unknown');
  const done=await prepare(db,[todo(id,{version:4,completed:1,note:'保留备注',text:'修改合成事项'}),confirmedCompletion[1]]);
  assert.deepEqual([done.pending,done.textPending,done.conflicts],[0,0,0]);
  assert.equal((await all(db,'outbox')).length,0);
  const afterRemoteEdit=await prepare(db,[todo(id,{version:5,completed:1,note:'保留备注',text:'网站上改的新文字'}),confirmedCompletion[1]]);
  assert.equal(afterRemoteEdit.changed,1);
  assert.equal((await items(api)).find(row=>row.id===id).text,'网站上改的新文字');
});

test('409 text alternatives and an offline website choice survive old snapshots; a newer website version needs a new choice',async()=>{
  const db=createMemoryDB(),api=createLocalApi({db}),original=todo(id,{version:3,text:'共同底稿'});
  const read=async row=>prepareDesktopTodoSync({scope,window:await snapshot([row]),canWrite:true,canWriteText:true},options(db));
  await read(original);
  await api('/todos/'+id+'/text',{method:'PATCH',body:{version:3,text:'本机草稿'}});
  const [op]=(await read(original)).operations;
  const current={text:'网站原文',version:4};
  await finishDesktopTodoSync({scope,operationId:op.operationId,outcome:'conflict',current},options(db));
  db.close();
  const detail=()=>desktopTodoDetail(db,id);
  await resolveDesktopTodo(db,(await detail()).conflict,'website');
  assert.equal((await read(original)).conflicts,1);
  let {conflict}=await detail();
  assert.deepEqual(conflict.responseCurrent,current);
  assert.equal(conflict.local.text,'本机草稿');
  assert.equal(conflict.remote,null);
  assert.equal(conflict.decision,'website');
  const newer=todo(id,{version:5,text:'网站后续版本',note:'保留网站备注',completed:1});
  assert.equal((await read(newer)).conflicts,1);
  conflict=(await detail()).conflict;
  assert.equal(conflict.decision,null);
  assert.equal(conflict.remote.text,'网站后续版本');
  assert.deepEqual(conflict.responseCurrent,current);
  await resolveDesktopTodo(db,conflict,'website');
  const {item,status}=await detail();
  assert.deepEqual([item.text,item.note,item.completed,status],['网站后续版本','保留网站备注',true,'已同步']);
  assert.deepEqual((await read(newer)).operations,[]);
  assert.equal((await all(db,'outbox')).length,0);
});

test('an unresolved 409 can be hydrated before a user opens the inspector, preserving subsequent local edits',async()=>{
  const db=createMemoryDB(),api=createLocalApi({db});
  const original=todo(id,{version:1,text:'底稿'}),updated=todo(id,{version:2,text:'网站',completed:1});
  const read=async row=>prepareDesktopTodoSync({scope,window:await snapshot([row]),canWrite:true,canWriteText:true},options(db));
  await read(original);
  const edit=(text,version)=>api('/todos/'+id+'/text',{method:'PATCH',body:{text,version}});
  await edit('发出的原文',1);
  const [operation]=(await read(original)).operations;
  await finishDesktopTodoSync({scope,operationId:operation.operationId,outcome:'conflict',current:{text:'网站',version:2}},options(db));
  await edit('后续本机编辑',2);
  assert.equal((await read(original)).conflicts,1);
  let {conflict}=await desktopTodoDetail(db,id);
  assert.equal(conflict.sentText,'发出的原文');
  assert.equal(conflict.local.text,'后续本机编辑');
  assert.equal((await read(updated)).conflicts,1);
  conflict=(await desktopTodoDetail(db,id)).conflict;
  assert.equal(conflict.remote.completed,true);
  assert.equal(conflict.decision,null);
  await resolveDesktopTodo(db,conflict,'mine');
  assert.deepEqual((await read(updated)).operations[0].body,{text:'后续本机编辑',version:2});
});

test('a fresh install can bind read only; unavailable guard, mismatched scope and corrupted window never upload',async()=>{
  const db=createMemoryDB(), api=createLocalApi({db});
  await make(api,added);
  const parked=await prepare(db,[todo(id)],false);
  assert.deepEqual([parked.operations.length,parked.pending,parked.changed],[0,1,1]);
  assert.equal((await all(db,'outbox'))[0].attempted,false);
  const other='b'.repeat(64);
  await assert.rejects(prepareDesktopTodoSync({scope:other,window:await snapshot([],other),canWrite:true},{db}),
    {code:'OFFLINE_SCOPE_CHANGED'});
  const damaged=await snapshot([todo(id)]); damaged.data.todos[0].text='篡改的合成数据';
  await assert.rejects(prepareDesktopTodoSync({scope,window:damaged,canWrite:true},{db}),
    {code:'OFFLINE_SNAPSHOT_INVALID'});
  assert.equal((await all(db,'outbox'))[0].attempted,false);
  assert.equal((await prepare(db,[todo(id),todo(added)])).conflicts,1);
});

test('a local create discarded before its first send stays absent on the website',async()=>{
  const db=createMemoryDB(), api=createLocalApi({db});
  await make(api,added);
  await prepare(db,[],false);
  await api('/todos/'+added,{method:'DELETE',body:{date:day,version:1}});
  assert.deepEqual((await prepare(db,[])).operations,[]);
  assert.equal((await all(db,'outbox')).length,0);
  assert.equal((await items(api)).length,0);
});

test('notes, deletion and restoration keep content and use exact website revisions including after restart',async()=>{
  const db=createMemoryDB(), api=createLocalApi({db});
  await prepare(db,[todo(id,{version:5})]);
  const note='给合成待办的备注';
  await api('/todos/'+id+'/note',{method:'PATCH',body:{note,version:5}});
  const edit=(await prepare(db,[todo(id,{version:5})])).operations[0];
  assert.deepEqual([edit.method,edit.path,edit.body],['PATCH','/todos/'+id+'/note',{note,version:5}]);
  await finish(db,edit,'unknown'); db.close();
  assert.equal((await prepare(db,[todo(id,{version:6,note})])).operations.length,0);
  await api('/todos/'+id,{method:'DELETE',body:{date:day,version:6}});
  const remove=(await prepare(db,[todo(id,{version:6,note})])).operations[0];
  assert.deepEqual([remove.method,remove.body],['DELETE',{date:day,version:6}]);
  await finish(db,remove,'accepted');
  const tombstone=['todos',{source:'todo',entity_type:'todo',source_id:id,entity_id:'todo:'+id,
    date:day,version:7,deleted_at:day+'T03:00:00Z'}];
  assert.equal((await prepare(db,[tombstone])).pending,0);
  assert.equal((await prepare(db,[tombstone])).changed,0);
  db.close();
  await api('/todos/'+id+'/restore',{method:'POST',body:{date:day,version:7}});
  const restore=(await prepare(db,[tombstone])).operations[0];
  assert.deepEqual([restore.method,restore.path,restore.body],['POST','/todos/'+id+'/restore',{date:day,version:7}]);
  await finish(db,restore,'accepted');
  assert.equal((await prepare(db,[todo(id,{version:8,note})])).pending,0);
  assert.equal((await items(api))[0].note,note);
});

test('replayed local save does not create two outbox entries, and a stale completion cannot finish a later attempt',async()=>{
  const db=createMemoryDB(), api=createLocalApi({db});
  await make(api,id); await make(api,id);
  const first=(await prepare(db,[])).operations[0];
  const second=(await prepare(db,[],true,200000)).operations[0];
  assert.notEqual(first.operationId,second.operationId);
  await finish(db,first,'conflict');
  assert.equal((await all(db,'outbox'))[0].status,'sending');
  await finish(db,second,'accepted');
  assert.equal((await prepare(db,[todo(id)])).conflicts,0);
  assert.equal((await all(db,'outbox')).length,0);
});

test('a definite scope rejection cannot turn an independent matching create into a confirmed local write',async()=>{
  const db=createMemoryDB(), api=createLocalApi({db});
  await make(api,id);
  const op=(await prepare(db,[])).operations[0];
  await finish(db,op,'retry');
  assert.equal((await all(db,'outbox'))[0].attempted,false);
  assert.equal((await prepare(db,[todo(id)])).conflicts,1);
});

test('a failed send releases the other reserved operations without treating them as sent',async()=>{
  const db=createMemoryDB(), api=createLocalApi({db});
  await make(api,id); await make(api,added);
  const transport={read:async()=>({scope,window:await snapshot([]),canWrite:true}),
    write:async()=>{throw Object.assign(Error('busy'),{status:429});}};
  await runDesktopTodoSync({...options(db),transport});
  const parked=await all(db,'outbox');
  assert.equal(parked.length,2);
  assert.ok(parked.every(row=>!row.attempted && row.status==='retry'));
});

test('outside-window todo edits request their own day and only a matching day proof unlocks them',async()=>{
  const db=createMemoryDB(), api=createLocalApi({db});
  const old='2025-05-12',future='2026-11-19';
  const create=(date,id)=>api('/todos',{method:'POST',body:{id,date,text:'跨日期合成待办'}});
  await create(old,id); await create(future,added);
  const recent=await prepare(db,[]);
  assert.deepEqual(recent.pendingDates,[old,future]); assert.deepEqual(recent.operations,[]);
  const oneDay=(date,rows=[])=>syntheticRecentWindow({scope,day:date,history:true,rows});
  const pull=(date,window)=>prepareDesktopTodoSync({scope,requestedDate:date,window,canWrite:true},options(db));
  await assert.rejects(pull(old,await oneDay(future)),{code:'OFFLINE_SNAPSHOT_INVALID'});
  const oldBatch=await pull(old,await oneDay(old));
  assert.deepEqual(oldBatch.operations.map(op=>op.id),[id]); assert.deepEqual(oldBatch.pendingDates,[future]);
  await finish(db,oldBatch.operations[0],'accepted');
  const oldRow=todo(id,{date:old,text:'跨日期合成待办'});
  const confirmed=await pull(old,await oneDay(old,[oldRow]));
  assert.equal(confirmed.conflicts,0); assert.deepEqual(confirmed.operations,[]);
  const futureBatch=await pull(future,await oneDay(future));
  assert.deepEqual(futureBatch.operations.map(op=>op.id),[added]);
  // A selected historical day can bring a new website-only record into the ordinary list.
  const siteId=syntheticId(3), siteDay='2024-05-31';
  const selected=await pull(siteDay,await oneDay(siteDay,[todo(siteId,{date:siteDay})]));
  assert.equal(selected.changed,1);
  assert.deepEqual((await api('/todos?date='+siteDay)).items.map(x=>x.id),[siteId]);
  assert.equal((await api('/todos?date='+old)).items.length,1);
});

test('choosing both alternatives archives the conflict and uploads only the new local copy',async()=>{
  const {desktopTodoDetail,resolveDesktopTodo}=await import('../desktop-sync/desktop-todo-sync.mjs');
  const db=createMemoryDB(),api=createLocalApi({db});
  await importWebsiteWorkbench({scope,windows:[await snapshot([todo(id)])],aiReports:[]},{db});
  await api('/todos/'+id+'/text',{method:'PATCH',body:{version:1,text:'保留这个本机版本'}});
  const server=todo(id,{version:2,text:'网站上的修改'});
  await prepare(db,[server]);
  const {conflict,status}=await desktopTodoDetail(db,id);
  assert.equal(status,'冲突');
  await resolveDesktopTodo(db,conflict,true);
  assert.equal((await desktopTodoDetail(db,id)).item.text,'网站上的修改');
  await assert.rejects(resolveDesktopTodo(db,conflict,true),/CONFLICT_CHANGED/);
  const next=await prepare(db,[server]);
  assert.equal(next.conflicts,0);
  assert.equal(next.operations.length,1);
  assert.equal(next.operations[0].path,'/todos');
  assert.equal(next.operations[0].body.text,'保留这个本机版本');
  assert.notEqual(next.operations[0].id,id);
});

test('rescheduling atomically preserves counted notes and completion, and a stale source leaves no copy',async()=>{
  const {rescheduleDesktopTodo}=await import('../desktop-sync/desktop-todo-sync.mjs');
  const db=createMemoryDB(),api=createLocalApi({db}),date='2026-11-19';
  const first=await make(api,added);
  await api('/todos/'+added+'/note',{method:'PATCH',body:{note:'1/3 次 · 合成备注',version:first.version}});
  const completed=await toggle(api,added,2,true);
  await assert.rejects(rescheduleDesktopTodo(db,first,date),{status:409});
  assert.equal((await api('/todos?date='+date)).items.length,0);
  const id=await rescheduleDesktopTodo(db,completed,date), row=await api('/todos/'+id);
  assert.deepEqual([row.note,row.completed,row.date,row.text],['1/3 次 · 合成备注',true,date,first.text]);
  assert.equal((await items(api)).length,0);
  assert.equal(await rescheduleDesktopTodo(db,completed,date),id);
  await assert.rejects(rescheduleDesktopTodo(db,completed,'2026-11-20'),{status:409});
  assert.equal((await api('/todos?date='+date)).items.length,1);
});

test('date move keeps the old website row until the replacement is verified',async()=>{
  const {rescheduleDesktopTodo}=await import('../desktop-sync/desktop-todo-sync.mjs');
  const db=createMemoryDB(),api=createLocalApi({db}),date='2026-11-17';
  await prepare(db,[todo(id)]);
  const target=await rescheduleDesktopTodo(db,await api('/todos/'+id),date);
  const initial=await prepare(db,[todo(id)]);
  assert.deepEqual(initial.operations.map(op=>[op.id,op.method]),[[target,'POST']]);
  await finish(db,initial.operations[0],'accepted');
  const wire=[todo(id),todo(target,{date,text:(await api('/todos/'+target)).text})];
  await prepare(db,wire);
  assert.deepEqual((await prepare(db,wire)).operations.map(op=>[op.id,op.method]),[[id,'DELETE']]);
});
