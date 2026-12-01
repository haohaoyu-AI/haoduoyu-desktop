import test from 'node:test';
import assert from 'node:assert/strict';
import {systemSnapshot,setSystemTodo} from '../frontend/web/local/desktop-system.mjs';
import {reconcileLink,ideaTodoId} from '../frontend/web/local/idea-transfer.mjs';
import {saveReviewEdit} from '../frontend/web/local/review-edit.mjs';

const day='2026-12-01';
test('tray uses the first five of the Beijing day and rejects stale completion',async()=>{
  const todos=Array.from({length:7},(_,n)=>({id:String(n),version:1,date:day,completed:n===2,text:'合成 '+n}));
  const writes=[];
  const read=async(path,options)=>{
    if(options){writes.push(options.body);return;}
    if(path==='/work-reminders?date='+day)return {items:[{id:'w',version:1,summary:'合成提醒'}]};
    if(path==='/todos?date='+day)return {items:todos};
    return todos[Number(path.split('/').at(-1))];
  };
  const snapshot=await systemSnapshot(read,day);
  assert.equal(snapshot.total,7);assert.equal(snapshot.rows.length,5);
  assert.deepEqual(snapshot.alerts.map(r=>r.id),['w','0','1','3','4','5','6']);
  assert.equal(await setSystemTodo(read,snapshot.rows[0],true),true);
  todos[0].version++;assert.equal(await setSystemTodo(read,snapshot.rows[0],true),false);
  assert.deepEqual(writes,[{completed:true,version:1}]);
});
test('idea conversions converge after a lost create or link acknowledgement; public read-only never creates an orphan',async()=>{
  const idea={id:crypto.randomUUID(),text:'想法'},todo={id:await ideaTodoId(idea.id,'摘录',day),text:'摘录',date:day,kind:'dated'};
  assert.equal(todo.id,await ideaTodoId(idea.id,'摘录',day));assert.notEqual(todo.id,await ideaTodoId(idea.id,'摘录','future'));
  const remote={...idea,todos:[]},listing={items:[remote]},rows=[],writes=[];
  async function send(method,path,body){
    if(method==='GET')return path==='/ideas'?listing:{items:rows};
    writes.push(path);
    if(path==='/todos'){rows.push(body);throw Error('lost response');}
    remote.todos.push(todo);throw Error('lost link response');
  }
  assert.match(await reconcileLink(idea,todo,{...listing,readOnly:true},send),/只能查看/);
  assert.deepEqual(writes,[]);
  await assert.rejects(reconcileLink(idea,todo,listing,send),/lost response/);
  await assert.rejects(reconcileLink(idea,todo,listing,send),/lost link/);
  assert.equal(await reconcileLink(idea,todo,listing,send),'已核对关联');
  assert.deepEqual(writes,['/todos','/ideas/'+idea.id+'/todos']);
});
test('review uses the exact original hash and retains conflicting server contents',async()=>{
  const id=crypto.randomUUID(),seen={id,content_hash:'before',summary_md:'原文'};
  let web=seen;
  const send=async(method,path,body)=>{
    assert.equal(path,'/review/reports/'+id);
    if(method==='GET')return web;
    assert.deepEqual(body,{expected_hash:'before',summary_md:'本机'});web={...seen,content_hash:'after',summary_md:'本机'};
  };
  const input={kind:'reports',seen,id,values:{summary_md:'本机'}};
  assert.equal((await saveReviewEdit(send,input)).summary_md,'本机');
  web={...web,summary_md:'跨端改写'};await assert.rejects(saveReviewEdit(send,input),{status:409});
});
test('article daily writeback distinguishes zero, missing and lost replies',async()=>{
  const article={id:'a',account_id:'b'},input={kind:'daily',article,date:day,values:{reads:0},seen:null};
  let writes=0,rows=[];
  const send=async(method,path,body)=>{
    if(method==='GET')return rows;
    assert.match(body.operation_id,/^[a-f0-9]{64}$/);assert.deepEqual(body.metrics,{reads:0});
    writes++;rows=[{...structuredClone(body),updated_at:'new'}];throw Error('lost receipt');
  };
  await assert.rejects(saveReviewEdit(send,input),/lost receipt/);
  await saveReviewEdit(send,input);assert.equal(writes,1);
  rows[0].metrics.likes=1;await assert.rejects(saveReviewEdit(send,input),{status:409});
});
