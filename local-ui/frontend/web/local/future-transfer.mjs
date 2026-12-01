import {LOCAL_SCOPE,canonical,idOf,dateOf} from './common.mjs';

const key=(kind,id)=>JSON.stringify([LOCAL_SCOPE,kind,id]);
const kind='unscheduled_todo';
function check(value) {
  if(!value)throw Object.assign(new Error('本机内容或网站回执已变化，请重新核对。'),{status:409});
}
export async function movedFutureRecords(db) {
  return db.transaction(['meta'],'readonly',async tx=>{
    const result=new Map(),rows=await tx.getAll('meta');
    for(const row of rows){
      if(!row.key.startsWith(JSON.stringify([LOCAL_SCOPE,'receipt:todo']).slice(0,-1)+','))continue;
      const source=row.response?.source;
      if(!source?.moved_to_date)continue;
      const input=JSON.parse(row.fingerprint);
      if(input.method==='POST'&&['move','complete-today'].some(a=>input.path==='/unscheduled-todos/'+source.id+'/'+a))
        result.set(source.id,{action:input.path.split('/').pop(),date:source.moved_to_date,next:row.response.next,todo:row.response.todo,source});
    }
    for(const row of rows)if(row.key.startsWith(JSON.stringify([LOCAL_SCOPE,'website-move']).slice(0,-1)+','))result.delete(row.value.id);
    return result;
  });
}
// Use the next UUID assigned in the server's atomic move. If a previous local
// move generated its own UUID, keep any subsequent edits under that local ID.
export async function recordWebsiteMove(db,id,before,receipt,previous,scope,websiteId=id) {
  idOf(id);check(receipt?.todo?.id===websiteId && receipt?.source?.id===websiteId && receipt.source.deleted_at);
  const date=dateOf(receipt.todo.date);
  if(receipt.next){idOf(receipt.next.id);check(receipt.next.id!==id && receipt.next.version===1);}
  await db.transaction(['entities','meta','conflicts'],'readwrite',async tx=>{
    const source=await tx.get('entities',key(kind,id));
    check((source?.value.version??null)===(before?.version??null));
    if(source && !source.value.deleted_at){
      const history={...source.value,kind};
      const historyId=kind+':'+id+':'+source.value.version;
      await tx.put('entities',{key:key('history',historyId),scope:LOCAL_SCOPE,id:historyId,kind:'history',value:history});
      await tx.put('entities',{...source,value:{...source.value,completed:receipt.todo.completed,deleted_at:receipt.source.deleted_at,
        moved_to_date:date,version:source.value.version+1,updated_at:receipt.source.updated_at}});
    }
    if(receipt.next){
      if(previous?.next){
        await tx.put('meta',{key:key('future-website-id',previous.next.id),value:{scope,local:previous.next.id,remote:receipt.next.id}});
      }else{
        const nextId=receipt.next.id,existing=await tx.get('entities',key(kind,nextId));
        check(!existing || canonical(existing.value)===canonical(receipt.next));
        await tx.put('entities',{key:key(kind,nextId),scope:LOCAL_SCOPE,kind,id:nextId,value:receipt.next});
      }
    }
    // The ordinary local move receipt touches both source and dated item. Its
    // dated portion is now confirmed; later local edits keep their own receipts.
    const original=previous?.todo,confirmed=receipt.todo,protocol='desktop-auto-todos-v1';
    if(original && id===websiteId && original.id===confirmed.id && original.date===confirmed.date &&
      original.text===confirmed.text && original.completed===confirmed.completed &&
      (original.note??'')===(confirmed.note??'')){
      const protocolKey=(...parts)=>JSON.stringify([LOCAL_SCOPE,protocol,...parts]);
      const binding=await tx.get('meta',protocolKey('binding'));
      check(!binding||binding.value.scope===scope);
      const state=await tx.get('meta',protocolKey('row',id));
      if((state?.value.through??0)<=original.version && (state?.value.server?.version??0)<=confirmed.version){
        await tx.put('meta',{key:protocolKey('row',id),value:{through:original.version,server:confirmed}});
        const conflict=await tx.get('conflicts',protocolKey('conflict',id));
        if(conflict?.reason==='unsupported-local-edit' && conflict.scope===scope)await tx.delete('conflicts',conflict.key);
      }
    }
    await tx.put('meta',{key:key('website-move',id),value:{id,scope,date}});
  });
}
export async function futureAliases(db,scope){
  return db.transaction(['meta'],'readonly',async tx=>new Map((await tx.getAll('meta'))
    .filter(r=>r.key.startsWith(JSON.stringify([LOCAL_SCOPE,'future-website-id']).slice(0,-1)+',')&&r.value.scope===scope)
    .map(r=>[r.value.local,r.value.remote])));
}
