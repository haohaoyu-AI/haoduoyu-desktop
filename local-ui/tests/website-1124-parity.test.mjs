import assert from 'node:assert/strict';
import test from 'node:test';
import {createMemoryDB} from '../frontend/web/offline/db.mjs';
import {createLocalApi} from '../frontend/web/local/api.mjs';
import {createStandaloneRuntime} from '../frontend/web/local/runtime.mjs';
import {readTimes, repeatGroups, timesLabel} from '../frontend/shared/todo-times.mjs';
import {renderIdeas} from '../frontend/web/pages/ideas.mjs';

const today = '2026-11-25';
const now = () => Date.parse(today + 'T04:00:00Z');
const id = n => '33000000-0000-4000-8000-' + String(n).padStart(12, '0');
const post = body => ({method:'POST', body});

test('a note converts into one linked dated todo and becomes landed after completion', async () => {
  const db = createMemoryDB();
  const api = createLocalApi({db, now});
  const note = '/note-entries/' + id(1);
  await api(note,{method:'PUT',body:{version:0,save_id:id(2),category:'life',date:today,
    text:'合成想法\n优先级：⭐⭐',labels:['生活','想法池']}});
  assert.match(renderIdeas({...(await api('/ideas')),loaded:true,filter:'all',open:new Set()}), /合成想法/);
  const path = '/ideas/' + id(1) + '/convert', request = post({todo_id:id(3),date:today,text:'执行合成想法'});
  const linked = await api(path,request);
  assert.deepEqual([linked.status,linked.priority,linked.todos[0].id],['todo',2,id(3)]);
  assert.deepEqual(await api(path,request),linked);
  const day = '/todos?date=' + today;
  assert.equal((await api(day)).items.length,1);
  await assert.rejects(api('/ideas/' + id(50) + '/convert',post({todo_id:id(4),date:today,text:'不应保存'})),{status:404});
  assert.equal((await api(day)).items.length,1);
  await api('/todos/'+id(3),{method:'PATCH',body:{completed:true,version:1}});
  const reopened = createLocalApi({db,now});
  assert.equal((await reopened('/ideas')).items[0].status,'landed');
  assert.equal((await reopened(note)).text,'合成想法\n优先级：⭐⭐');
});

test('recurring copies and their draft receipt commit together, and extra work stays visible', async () => {
  const db = createMemoryDB();
  let next = 100;
  const options = {db,now,uuid:() => id(next++)};
  const runtime = createStandaloneRuntime(options);
  await runtime.composerReady;
  const scope = await runtime.call('/workbench-snapshot/scope');
  assert.deepEqual([scope.complete,scope.projection,scope.scope_id],[true,'current',runtime.captureRateLimitContext().scope]);
  const input = '每周两次整理合成数据';
  const parsed = readTimes(input);
  assert.equal(parsed.times,2);
  await runtime.composerDrafts.set('future','',input);
  const request = post({id:id(5),text:parsed.text,recurrence:'week',period:'2026-W48',repeat_ids:[id(6)]});
  const snapshot = runtime.composerDrafts.requestSnapshot({...request.body,text:input},'future');
  await runtime.call('/unscheduled-todos',{...request,localDraftSnapshot:snapshot,localDraftInput:input});
  const api = createLocalApi(options);
  const items = async () => (await api('/unscheduled-todos')).items;
  assert.equal((await items()).length,2);
  assert.equal((await api('/unscheduled-todos',request)).repeat_items[0].id,id(6));
  await assert.rejects(api('/unscheduled-todos',post({id:id(7),text:'合成冲突',recurrence:'week',period:'2026-W48',repeat_ids:[id(6)]})),{status:409});
  assert.equal((await items()).length,2);
  for (const n of [5,6]) await api('/unscheduled-todos/'+id(n)+'/complete-today',post({date:today,version:1}));
  const [done] = repeatGroups(await items(),today);
  const path = '/unscheduled-todos/'+done.copies[0].id+'/extra';
  const extra = post({date:today,extra_id:id(8),todo_id:id(9)});
  assert.equal((await api(path,extra)).todo.completed,true);
  await api(path,extra);
  const [group] = repeatGroups(await items(),today);
  assert.equal(timesLabel(group),'本周 3/2，多做了 1 次');
  assert.equal(group.extras.length,1);
  assert.equal((await api('/todos?date='+today)).items.length,3);
});
