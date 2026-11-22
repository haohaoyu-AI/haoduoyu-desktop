import test from 'node:test';
import assert from 'node:assert/strict';
import {setImmediate as tick} from 'node:timers/promises';
import {createLocalApi} from '../frontend/web/local/api.mjs';
import {LOCAL_SCOPE, digest} from '../frontend/web/local/common.mjs';
import {createMemoryDB, OFFLINE_STORES} from '../frontend/web/offline/db.mjs';
import {desktopWebsiteBootstrapState, importWebsiteWorkbench} from '../desktop-sync/release-workbench-import.mjs';
import {createDesktopImportController} from '../import-planning/desktop-addon.mjs';
import {syntheticRecentWindow, syntheticId} from './fixtures/release-workbench.mjs';

const scope='a'.repeat(64), day='2026-11-18';
const group=syntheticId(3), memo=syntheticId(4), todo=syntheticId(1);
const record=(collection,kind,prefix,id,fields)=>[collection,{entity_type:kind, source:kind, source_id:id,
  entity_id:prefix+':'+id, date:null, ...fields}];
const dayTodo=(text='合成待办')=>record('todos','todo','todo',todo,{date:day,text,completed:0,note:'备注'});
const groupRow=()=>record('memo_groups','memo_group','memo-group',group,{title:'合成组',position:1,change_seq:25});
const allStores=db=>db.transaction(OFFLINE_STORES,'readonly',tx=>Promise.all(OFFLINE_STORES.map(s=>tx.getAll(s))));
const payload=async rows=>({scope,windows:[await syntheticRecentWindow({scope,day,rows})],aiReports:[]});
test('a fresh device can finish its initial download after automatic todos and a local edit', async () => {
  const db=createMemoryDB(), reviewDb=createMemoryDB(), options={db,initializeConnected:true};
  const openWebsiteReviewDatabase=async()=>reviewDb;
  assert.deepEqual(await desktopWebsiteBootstrapState({}, {db,openWebsiteReviewDatabase}),{needed:true});
  const bindingKey=JSON.stringify([LOCAL_SCOPE,'desktop-auto-todos-v1','binding']);
  const input=await payload([dayTodo(),groupRow()]);
  await db.transaction(['meta'],'readwrite',tx=>tx.put('meta',{key:bindingKey,value:{scope}}));
  const api=createLocalApi({db});
  await api('/todos',{method:'POST',body:{id:todo,date:day,text:'本机待办草稿已保存'}});
  await importWebsiteWorkbench(input, options);
  assert.equal((await api('/todos?date='+day)).items[0].text,'本机待办草稿已保存');
  assert.ok((await allStores(db)).flat().some(row=>row.kind==='memo_group' && row.id===group));
  // A crash between the two databases must leave the review download eligible.
  assert.deepEqual(await desktopWebsiteBootstrapState({}, {db,openWebsiteReviewDatabase}),{needed:true});
  await reviewDb.transaction(['meta'],'readwrite',tx=>tx.put('meta',{key:'https://haoduoyu.xyz/review/V字',sourceScope:scope}));
  assert.deepEqual(await desktopWebsiteBootstrapState({}, {db,openWebsiteReviewDatabase}),{needed:false});
  assert.equal((await importWebsiteWorkbench(await payload([dayTodo('新版本')]),options)).repeated,true);
  await db.transaction(['meta'],'readwrite',tx=>tx.put('meta',{key:bindingKey,value:{scope:'b'.repeat(64)}}));
  await assert.rejects(importWebsiteWorkbench(input,options),{code:'OFFLINE_SCOPE_CHANGED'});
});
async function report() {
  const row={id:syntheticId(99),author:'合成',content:'合成 AI 日报',created_at:day+'T01:00:00.000Z'};
  return {...row,content_hash:await digest(row)};
}

test('an upgraded workbench refreshes AI Daily data without changing owned or historical rows', async () => {
  const db=createMemoryDB(), options={db,initializeConnected:true};
  const reminder=(id,date,summary)=>record('work_reminders','work_reminder','work-reminder',syntheticId(id),
    {date,source_key:'retained-'+id,summary,change_seq:id});
  const first=await payload([dayTodo(),groupRow(),reminder(8,day,'原提醒')]);
  first.aiReports=[await report()];
  await importWebsiteWorkbench(first,{db}); // 3.0.3 bootstrap receipt, no read-mirror state.
  const earlier='2026-08-01', retained={id:syntheticId(7),date:earlier,summary:'历史提醒'};
  await db.transaction(['entities'],'readwrite',tx=>tx.put('entities',
    {key:JSON.stringify([LOCAL_SCOPE,'work-reminder',retained.id]),scope:LOCAL_SCOPE,kind:'work-reminder',id:retained.id,value:retained}));
  const api=createLocalApi({db});
  await api('/todos/'+todo,{method:'PATCH',body:{version:1,completed:true}});
  const second=await payload([dayTodo('外部待办由独立同步器处理'),reminder(9,day,'新待拍板')]);
  second.windows[0].index.workbench_revision=23;
  const {content_hash,...old} = await report();
  const updated={...old,content:'改版后日报正文'};
  second.aiReports=[{...updated,content_hash:await digest(updated)}];
  assert.equal((await importWebsiteWorkbench(second,options)).repeated,false);
  assert.equal((await importWebsiteWorkbench(second,options)).repeated,true);
  const reopened=createLocalApi({db});
  assert.equal((await reopened('/todos?date='+day)).items[0].completed,true);
  assert.equal((await reopened('/todos?date='+day)).items[0].text,'合成待办');
  assert.deepEqual((await reopened('/work-reminders?date='+day)).items.map(x=>x.summary),['新待拍板']);
  assert.equal((await reopened('/work-reminders?date='+earlier)).items[0].summary,'历史提醒');
  assert.equal((await reopened('/ai-reports')).items[0].content,'改版后日报正文');
  const before=await allStores(db);
  first.windows[0].index.workbench_revision=22;
  await assert.rejects(importWebsiteWorkbench(first,options),{code:'REVIEW_CHANGED'});
  first.windows[0].index.workbench_revision=23;
  await assert.rejects(importWebsiteWorkbench(first,options),{code:'REVIEW_CHANGED'});
  assert.deepEqual(await allStores(db),before);
});

test('verified website projections are visible through the ordinary API after reopening',async()=>{
  const db=createMemoryDB(), input=await payload([
    dayTodo(),groupRow(),record('memos','memo_note','memo-note',memo,{group_id:group,title:'合成笔记',body:'正文',position:2}),
    record('life_notes','life_note','legacy-life',day,{date:day,category:'life',source:'legacy_daily_note',text:'旧版合成笔记'}),
    record('work_reminders','work_reminder','work-reminder',syntheticId(9),{date:day,source_key:'s',summary:'合成提醒',change_seq:26}),
    record('work_notes','work_note','note-entry',syntheticId(2),{date:day,category:'work',source:'note_entry',text:'未知完整标签'}),
    record('unscheduled_todos','unscheduled_todo','unscheduled_todo',syntheticId(8),{text:'未知完整日期',completed:0}),
    record('note_labels','note_label','note-label','x',{name:'x'}),
    record('todos','todo','todo',syntheticId(7),{date:day,deleted_at:day+'T03:00:00Z'}),
  ]);
  input.aiReports=[await report()];
  const stats=await importWebsiteWorkbench(input,{db});
  assert.equal(stats.rows,6);
  assert.deepEqual([stats.skippedFutureTodos,stats.skippedLabels,stats.skippedNoteEntries,stats.unmapped,stats.deleted],[1,1,1,3,1]);
  assert.deepEqual([stats.coverageFrom,stats.coverageTo,stats.historyDays],['2026-09-20',day,0]);
  db.close();
  const api=createLocalApi({db});
  const todos=await api('/todos?date='+day);
  assert.deepEqual(todos.items.map(x=>[x.text,x.completed,x.note]),[['合成待办',false,'备注']]);
  assert.equal((await api('/daily-notes?category=life&date='+day)).text,'旧版合成笔记');
  assert.deepEqual((await api('/note-entries?date='+day+'&category=work')).entries,[]);
  assert.deepEqual((await api('/unscheduled-todos')).items,[]);
  assert.deepEqual((await api('/memos')).groups.map(x=>x.active_note_count),[1]);
  assert.equal((await api('/memos/notes/'+memo)).body,'正文');
  assert.equal((await api('/work-reminders?date='+day)).items[0].summary,'合成提醒');
  assert.equal((await api('/ai-reports')).items[0].content,'合成 AI 日报');
  await api('/todos/'+todo,{method:'PATCH',body:{version:1,completed:true}});
  const before=await allStores(db);
  input.windows[0].index.generated_at=day+'T02:00:00.000Z';
  assert.equal((await importWebsiteWorkbench(input,{db})).repeated,true);
  assert.deepEqual(await allStores(db),before);
  const next=await payload([dayTodo('再次更改')]);
  await assert.rejects(importWebsiteWorkbench(next,{db}),{code:'IMPORT_CONFLICT'});
  assert.deepEqual(await allStores(db),before);
});

test('mismatched scope, corrupt source rows, AI hashes, missing parent or wrong collection fail closed',async()=>{
  const db=createMemoryDB();
  for (const [change,code] of [
    [i=>{i.scope='b'.repeat(64)},'OFFLINE_SCOPE_CHANGED'],
    [i=>{i.windows[0].data.todos[0].text='合成变更'},'IMPORT_SOURCE_INVALID'],
    [i=>{i.aiReports[0].content+='!'},'IMPORT_SOURCE_INVALID'],
    [i=>{i.aiReports.push(i.aiReports[0])},'IMPORT_SOURCE_INVALID'],
  ]) {
    const input=await payload([dayTodo()]); input.aiReports=[await report()]; change(input);
    await assert.rejects(importWebsiteWorkbench(input,{db}),{code});
  }
  for(const rows of [[record('memos','memo_note','memo-note',memo,{group_id:group,title:'memo',body:'hi',position:1})],
    [['work_notes',dayTodo()[1]]]]) await assert.rejects(importWebsiteWorkbench(await payload(rows),{db}),{code:'IMPORT_SOURCE_INVALID'});
  assert.deepEqual(await allStores(db),[[],[],[],[]]);
});

test('a nonempty workspace, draft or interrupted write retains all prior data',async()=>{
  const input=await payload([dayTodo(),groupRow()]);
  for(const store of OFFLINE_STORES) {
    const db=createMemoryDB();
    await db.transaction([store],'readwrite',tx=>tx.put(store,{key:'saved',value:'合成资料'}));
    const initial=await allStores(db);
    await assert.rejects(importWebsiteWorkbench(input,{db}),{code:'IMPORT_CONFLICT'});
    assert.deepEqual(await allStores(db),initial);
  }
  const db=createMemoryDB();
  const failing={transaction:(names,mode,callback)=>db.transaction(names,mode,tx=>callback({...tx,
    put:async(name,row)=>{ if(row.kind==='memo_group') throw new Error('simulated interruption'); return tx.put(name,row); }}))};
  await assert.rejects(importWebsiteWorkbench(input,{db:failing}),/simulated interruption/);
  assert.deepEqual(await allStores(db),[[],[],[],[]]);
  const both=await Promise.all([importWebsiteWorkbench(input,{db}),importWebsiteWorkbench(input,{db})]);
  assert.deepEqual(both.map(r=>r.repeated).sort(),[false,true]);
});

test('explicit historical dates are verified and globals are not duplicated',async()=>{
  const db=createMemoryDB(), input=await payload([dayTodo(),groupRow()]);
  const historical='2026-08-01', row=groupRow();
  Object.assign(row[1],{created_at:day+'T01:00:00.000Z',updated_at:day+'T01:00:00.000Z'});
  input.windows.push(await syntheticRecentWindow({scope,day:historical,history:true,rows:[row,
    record('todos','todo','todo',syntheticId(8),{date:historical,text:'历史待办',completed:1})]}));
  assert.equal((await importWebsiteWorkbench(input,{db})).rows,3);
  assert.equal((await createLocalApi({db})('/todos?date='+historical)).items[0].text,'历史待办');
  input.windows.push(input.windows.at(-1));
  await assert.rejects(importWebsiteWorkbench(input,{db}),{code:'IMPORT_SOURCE_INVALID'});
});

test('the first empty composer from an earlier open is preserved, while edited or cleared drafts block import',async()=>{
  const format='haoduoyu-local-composer-v1', kind='todo', identity=day, input=await payload([dayTodo()]);
  const empty={key:JSON.stringify([LOCAL_SCOPE,format,kind,identity]),scope:LOCAL_SCOPE,format,kind,identity,
    text:'',revision:1,writeId:syntheticId(101)+':1'};
  for (const changes of [{},{text:'已有真实输入'},{revision:2,writeId:syntheticId(101)+':2'}]) {
    const db=createMemoryDB(), row={...empty,...changes};
    await db.transaction(['meta'],'readwrite',tx=>tx.put('meta',row));
    if (Object.keys(changes).length) await assert.rejects(importWebsiteWorkbench(input,{db}),{code:'IMPORT_CONFLICT'});
    else assert.equal((await importWebsiteWorkbench(input,{db})).rows,1);
    assert.deepEqual(await db.transaction(['meta'],'readonly',tx=>tx.get('meta',row.key)),row);
  }
});

test('native operation is gated and returns counts only',async()=>{
  const args=await payload([dayTodo()]), db=createMemoryDB();
  async function run(flags) {
    const controller=createDesktopImportController({openDatabase:async()=>db,...flags});
    assert.equal(controller.start('importWebsiteWorkbench','fixture',args).state,'pending');
    for (let result; ;) {
      result=controller.poll('fixture');
      if (result.state!=='pending') return result;
      await tick();
    }
  }
  assert.deepEqual(await run({allowSticky:true}),{state:'error',code:'IMPORT_BAD_REQUEST'});
  assert.deepEqual(await run({allowSticky:true,allowWebsiteReview:true,allowRestore:true}),{state:'error',code:'IMPORT_BAD_REQUEST'});
  const result=await run({allowSticky:true,allowWebsiteReview:true});
  assert.equal(result.state,'ok');
  assert.equal(result.value.rows,1);
  assert.ok(!JSON.stringify(result).includes('合成待办'));
});
