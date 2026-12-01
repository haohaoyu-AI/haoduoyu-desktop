import test from 'node:test';
import assert from 'node:assert/strict';
import {createMemoryDB} from '../frontend/web/offline/db.mjs';
import {createLocalApi} from '../frontend/web/local/api.mjs';
import {recordWebsiteMove,futureAliases,movedFutureRecords} from '../frontend/web/local/future-transfer.mjs';

test('separately generated recurring successor IDs preserve a later local edit across reopen',async()=>{
  const db=createMemoryDB(),api=createLocalApi({db}),id=crypto.randomUUID();
  await api('/unscheduled-todos',{method:'POST',body:{id,text:'排期',period:'2026-12',recurrence:'month'}});
  const result=await api('/unscheduled-todos/'+id+'/move',{method:'POST',body:{date:'2026-12-02',version:1}});
  const original=(await movedFutureRecords(db)).get(id);
  assert.equal(original.action,'move');
  await api('/todos/'+result.next.id+'/text',{method:'PATCH',body:{text:'保留后续编辑',version:1}});
  const webNext=crypto.randomUUID(),scope='b'.repeat(64);
  await recordWebsiteMove(db,id,result.source,{...result,next:{...result.next,id:webNext}},original,scope);
  db.close();
  assert.equal((await movedFutureRecords(db)).size,0);
  const state=await db.transaction(['meta'],'readonly',tx=>tx.getAll('meta'));
  assert.ok(state.some(row=>row.value?.server?.id===id && row.value.through===result.todo.version));
  assert.equal((await futureAliases(db,scope)).get(result.next.id),webNext);
  assert.equal((await futureAliases(db,'a'.repeat(64))).size,0);
  assert.equal((await api('/unscheduled-todos')).items[0].text,'保留后续编辑');
});
