import test from 'node:test';
import assert from 'node:assert/strict';
import {randomUUID} from 'node:crypto';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {createMemoryDB} from '../frontend/web/offline/db.mjs';
import {createLocalApi} from '../frontend/web/local/api.mjs';
import {beijingDay} from '../frontend/web/local/common.mjs';
import {importWebsiteWorkbench} from '../desktop-sync/release-workbench-import.mjs';
import {desktopTodoDetail,resolveDesktopTodo,runDesktopTodoSync} from '../desktop-sync/desktop-todo-sync.mjs';

// Build the matching website checkout first. Its Miniflare harness creates a fresh local D1.
// Only in-process Request objects reach the actual Worker, including ordinary website writes.
const checkout=process.env.HAODUOYU_DESKTOP_TODO_WORKER;
test('installed API storage and the real public Worker exchange dated todos in both directions',
  {skip:!checkout && 'Set HAODUOYU_DESKTOP_TODO_WORKER to the built website checkout'},async t=>{
    const moduleAt=name=>import(pathToFileURL(resolve(checkout,name)).href);
    const [{fixture},{default:worker}]=await Promise.all([moduleAt('tests/harness.mjs'),moduleAt('dist/server/index.js')]);
    const app=await fixture(t), session=await app.login();
    const owner=(await app.request('/api/v1/auth/me',{session})).data.id;
    const env={DB:app.db,SITE_ORIGIN:app.origin,PUBLIC_BUSINESS_MODE:'1',PUBLIC_BUSINESS_USER_ID:owner,
      PUBLIC_BUSINESS_ACCOUNT_IDS:'["toutiao-haoduoyu"]',DAILY_NOTES_OWNER_ID:owner,MEMOS_OWNER_ID:owner};
    async function send(path,method='GET',body,headers={}) {
      const requestHeaders=new Headers(headers);
      if (body) {
        requestHeaders.set('Content-Type','application/json');
        requestHeaders.set('Origin',app.origin); requestHeaders.set('X-Public-Business','1');
      }
      const res=await worker.fetch(new Request(app.origin+'/api/v1'+path,{method,headers:requestHeaders,
        body:body?JSON.stringify(body):undefined}),env);
      const json=await res.json();
      if (!res.ok) throw Object.assign(new Error(json.error?.code || 'Worker failed'),{status:res.status,code:json.error?.code,current:json.error?.current});
      return json.data;
    }
    let clock=Date.now(), online=true, loseNext=false, selectedDate=null, advertiseText=true;
    let beforeWrite, expectedScopeOverride;
    const day=beijingDay(clock), list=()=>send('/todos?date='+day);
    // Advance time between cycles so distinct revision builds obey the real Worker's public quota.
    t.mock.method(Date,'now',()=>clock);
    const guard='desktop-todo-expected-scope-v1', textGuard='desktop-todo-text-v1', requests=[];
    const transport={read:async()=>{
      if (!online)throw Error('offline');
      const identity=await send('/workbench-snapshot/scope');
      const which=selectedDate?'date&date='+selectedDate:'recent';
      const window=await send('/workbench-snapshot?window='+which+'&version=2');
      assert.equal(identity.scope_id,window.index.scope_id);
      return {scope:identity.scope_id,window,requestedDate:selectedDate,canWrite:identity.write_scope_guard===guard &&
        window.index.write_scope_guard===guard,canWriteText:advertiseText &&
        identity.todo_text_write_guard===textGuard && window.index.todo_text_write_guard===textGuard};
    },write:async(scope,op)=>{
      requests.push([op.method,op.path,op.body]);
      if(beforeWrite){const change=beforeWrite;beforeWrite=null;await change();}
      await send('/desktop-sync/v1'+op.path,op.method,op.body,{'X-Expected-Workspace-Scope':expectedScopeOverride??scope});
      if(loseNext){loseNext=false;throw Error('lost the response after the D1 commit');}
    }};
    const webId=randomUUID(), desktopId=randomUUID();
    await send('/todos','POST',{id:webId,text:'网页合成待办',date:day});
    const db=createMemoryDB();
    let api=createLocalApi({db}), desktopItems=async()=>(await api('/todos?date='+day)).items;
    const cycle=async()=>{clock+=65000;return runDesktopTodoSync({db,transport,now:()=>clock});};
    const initial=await transport.read();
    assert.equal(initial.canWrite,true);
    await importWebsiteWorkbench({scope:initial.scope,windows:[initial.window],aiReports:[]},{db});
    assert.equal((await desktopItems())[0].id,webId);
    await api('/todos',{method:'POST',body:{id:desktopId,text:'离线桌面合成待办',date:day}});
    online=false; await assert.rejects(cycle(),/offline/);
    db.close(); api=createLocalApi({db}); online=true; loseNext=true;
    await cycle(); await cycle();
    assert.deepEqual(requests.map(([method,path])=>[method,path]),[['POST','/todos']]);
    assert.equal((await list()).items.filter(row=>row.id===desktopId).length,1);
    await send('/todos/'+webId,'PATCH',{version:1,completed:true});
    await cycle();
    assert.equal((await desktopItems()).find(row=>row.id===webId).completed,true);
    const localCall=async(path,method,body)=>api('/todos/'+desktopId+path,{method,body});
    await localCall('','PATCH',{version:1,completed:true}); await cycle(); await cycle();
    assert.equal((await list()).items.find(row=>row.id===desktopId).completed,true);
    await localCall('/note','PATCH',{version:2,note:'桌面的合成备注'}); await cycle(); await cycle();
    assert.equal((await list()).items.find(row=>row.id===desktopId).note,'桌面的合成备注');
    await localCall('','DELETE',{version:3,date:day}); await cycle(); await cycle();
    assert.equal((await list()).items.some(row=>row.id===desktopId),false);
    await localCall('/restore','POST',{version:4,date:day}); await cycle(); await cycle();
    const restored=(await list()).items.find(row=>row.id===desktopId);
    assert.equal(restored.note,'桌面的合成备注'); assert.equal(restored.version,5);
    assert.equal(initial.canWriteText,true,'website PR #231 advertises both guards');
    advertiseText=false;
    await localCall('/text','PATCH',{version:restored.version,text:'新的桌面文字'});
    await send('/todos','POST',{id:randomUUID(),text:'守卫缺失时仍可接收另一条网页待办',date:day});
    const requestsBeforeText=requests.length;
    const parked=await cycle();
    assert.equal(parked.textPending,1);
    assert.equal(parked.changed,1);
    assert.equal(requests.length,requestsBeforeText);
    assert.equal((await list()).items.find(row=>row.id===desktopId).text,restored.text);
    db.close(); api=createLocalApi({db});
    assert.equal((await desktopItems()).find(row=>row.id===desktopId).text,'新的桌面文字');
    advertiseText=true; loseNext=true;
    await cycle(); await cycle();
    assert.deepEqual(requests.slice(requestsBeforeText),[['PATCH','/todos/'+desktopId+'/text',
      {version:restored.version,text:'新的桌面文字'}]]);
    const edited=(await list()).items.find(row=>row.id===desktopId);
    assert.deepEqual([edited.text,edited.version,edited.note,edited.completed],['新的桌面文字',restored.version+1,restored.note,true]);
    const finalVersion=edited.version;

    const raceId=randomUUID(),path='/todos/'+raceId+'/text';
    await send('/todos','POST',{id:raceId,text:'共同底稿',date:day});
    await send('/todos/'+raceId+'/note','PATCH',{version:1,note:'保留备注'});
    await cycle();
    await api(path,{method:'PATCH',body:{text:'本机保留',version:2}});
    const start=requests.length;
    expectedScopeOverride='0'.repeat(64);
    await cycle();
    assert.equal((await list()).items.find(x=>x.id===raceId).text,'共同底稿');
    const queue=await db.transaction(['outbox'],'readonly',tx=>tx.getAll('outbox'));
    assert.deepEqual(queue.filter(x=>x.operation.id===raceId).map(x=>[x.status,x.attempted]),[['retry',false]]);
    assert.equal((await desktopTodoDetail(db,raceId)).conflict,undefined);
    expectedScopeOverride=null;
    beforeWrite=()=>send('/desktop-sync/v1'+path,'PATCH',{text:'网站原文',version:2},
      {'X-Expected-Workspace-Scope':initial.scope});
    await cycle();
    db.close();api=createLocalApi({db});
    const {conflict}=await desktopTodoDetail(db,raceId);
    assert.deepEqual(conflict.responseCurrent,{text:'网站原文',version:3});
    assert.equal(conflict.remote,null);
    assert.equal(conflict.local.text,'本机保留');
    await resolveDesktopTodo(db,conflict,'mine');
    await cycle();await cycle();await cycle();
    assert.deepEqual(requests.slice(start),[2,2,3].map(version=>['PATCH',path,{text:'本机保留',version}]));
    const matching=(await list()).items.filter(x=>x.id===raceId);
    assert.deepEqual(matching.map(x=>[x.text,x.version,x.note,x.completed]),[['本机保留',4,'保留备注',false]]);
    assert.equal((await desktopTodoDetail(db,raceId)).status,'已同步');
    const old='2025-01-12', future=beijingDay(clock+90*86400000), oldId=randomUUID(), futureId=randomUUID();
    await api('/todos',{method:'POST',body:{id:oldId,text:'历史日的合成待办',date:old}});
    assert.ok((await cycle()).pendingDates.includes(old));
    selectedDate=old;
    await cycle(); await cycle();
    assert.deepEqual((await send('/todos?date='+old)).items.map(x=>x.id),[oldId]);
    await send('/todos','POST',{id:futureId,text:'未来明确日期的合成待办',date:future});
    selectedDate=future;
    assert.equal((await cycle()).changed,1);
    assert.deepEqual((await api('/todos?date='+future)).items.map(x=>x.id),[futureId]);
    selectedDate=null;
    const unchanged=requests.length;
    await localCall('/note','PATCH',{version:finalVersion,note:'桌面并发修改'});
    await send('/todos/'+desktopId+'/note','PATCH',{version:finalVersion,note:'网页并发修改'});
    assert.equal((await cycle()).conflicts,1);
    db.close(); api=createLocalApi({db});
    assert.equal((await desktopItems()).find(row=>row.id===desktopId).note,'桌面并发修改');
    assert.equal((await list()).items.find(row=>row.id===desktopId).note,'网页并发修改');
    assert.equal((await cycle()).conflicts,1); assert.equal(requests.length,unchanged);
  });

test('ordinary foreground public routes support journal and recurring writes while text requires credentials',
  {skip:!checkout},async t=>{
    const moduleAt=name=>import(pathToFileURL(resolve(checkout,name)).href);
    const [{fixture},{default:worker}]=await Promise.all([moduleAt('tests/harness.mjs'),moduleAt('dist/server/index.js')]);
    const app=await fixture(t), session=await app.login();
    const owner=(await app.request('/api/v1/auth/me',{session})).data.id;
    const env={DB:app.db,SITE_ORIGIN:app.origin,PUBLIC_BUSINESS_MODE:'1',PUBLIC_BUSINESS_USER_ID:owner,
      PUBLIC_BUSINESS_ACCOUNT_IDS:'[]',DAILY_NOTES_OWNER_ID:owner,MEMOS_OWNER_ID:owner};
    async function call(method,path,body,want=200){
      const headers={'Origin':app.origin,'Content-Type':'application/json','X-Public-Business':'1',
        'X-Note-Labels-Version':'3','X-Note-Labels-Archive':'1'};
      const res=await worker.fetch(new Request(app.origin+'/api/v1'+path,{method,headers,body:JSON.stringify(body)}),env);
      const json=await res.json();assert.equal(res.status,want,JSON.stringify(json));return json.data;
    }
    const id=randomUUID(),date=beijingDay(Date.now()),period=date.slice(0,7);
    const reviewId=randomUUID(),reviewPath='/review/notes/'+reviewId;
    const review=await call('PUT',reviewPath,{account:'V字',note_date:date,kind:'insight',title:'合成观察',body_md:'初稿'},201);
    await call('PATCH',reviewPath,{expected_hash:review.content_hash,body_md:'复读后修改'});
    await call('PATCH',reviewPath,{expected_hash:review.content_hash,body_md:'过期修改'},409);
    assert.equal((await call('GET',reviewPath)).body_md,'复读后修改');
    assert.equal((await call('GET','/ideas')).readOnly,true);
    await call('POST','/ideas/'+id+'/todos',{todo_id:id},401);
    assert.ok(Array.isArray((await call('GET','/work-reminders?date='+date)).items));
    await call('POST','/unscheduled-todos',{id,text:'合成月度计划'},201);
    await call('PATCH','/todos/'+id+'/text',{text:'修改',version:1},401);
    const future='/unscheduled-todos/'+id;
    await call('PATCH',future+'/period',{period,recurrence:'month',version:1});
    await call('PATCH',future+'/period',{period:null,version:1},409);
    const moved=await call('POST',future+'/complete-today',{date,version:2});
    assert.ok(moved.next.id);assert.equal(moved.todo.id,id);
    await call('PATCH','/todos/'+id+'/text',{text:'修改',version:1},401);
    const authenticated=await app.request('/api/v1/todos/'+id+'/text',{method:'PATCH',session,
      body:{text:'已登录用户修改合成记录',version:moved.todo.version}});
    assert.equal(authenticated.status,200);
    assert.equal(authenticated.data.id,id);assert.equal(authenticated.data.completed,true);
    const note='/note-entries/'+randomUUID();
    await call('POST','/note-entries/labels',{name:'合成标签',save_id:randomUUID()});
    const body={date,category:'life',text:'本机草稿',labels:['生活','合成标签'],version:0,save_id:randomUUID()};
    await call('PUT',note,body);
    assert.ok((await call('GET',note)).labels.includes('合成标签'));
    await call('PUT',note,{...body,save_id:randomUUID(),text:'过期稿'},409);
    const diary='/diary-titles/'+date;
    await call('PUT',diary,{title:'月度记录',version:0,save_id:randomUUID()});
    await call('PUT',diary,{title:'旧版本',version:0,save_id:randomUUID()},409);
    assert.equal((await call('GET',diary)).title,'月度记录');
  });
