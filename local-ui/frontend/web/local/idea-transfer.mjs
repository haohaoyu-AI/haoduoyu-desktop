import {digest,LOCAL_SCOPE} from './common.mjs';

export async function ideaTodoId(idea,text,date) {
  const hash=await digest(['desktop-idea-todo-v1',idea,text,date]);
  return hash.slice(0,8)+'-'+hash.slice(8,12)+'-8'+hash.slice(13,16)+'-a'+hash.slice(17,20)+'-'+hash.slice(20,32);
}

// Local links and the todo are already committed together by ideasRoute.
// Use their durable IDs (including pre-preview UUIDs) for both write steps.
export async function reconcileLink(idea,todo,listing,send,write=true){
  const remote=listing.items.find(r=>r.id===idea.id);
  if(listing.readOnly)return '网站公开身份只能查看关联，待办编号已保留';
  if(!remote)return '请先写回「想法池」碎碎念';
  if(remote.todos.some(r=>r.id===todo.id&&!r.deleted))return '已核对关联';
  if(!write)return '待核对并写回关联';
  if(remote.text!==idea.text||todo.deleted)return '内容已变化，请先核对';
  const dated=todo.kind==='dated', path=dated?'/todos':'/unscheduled-todos';
  async function read(){
    if(dated)return (await send('GET','/todos?date='+todo.date)).items.find(r=>r.id===todo.id);
    try{return await send('GET',path+'/'+todo.id);}catch(e){if(e.status!==404)throw e;}
  }
  let found=await read();
  if(!found){
    await send('POST',path,{id:todo.id,text:todo.text,...(dated?{date:todo.date}:{})});
    found=await read();
  }
  if(!found||found.text!==todo.text||found.deleted_at||dated&&found.date!==todo.date)return '网站待办不同，请先核对';
  await send('POST','/ideas/'+idea.id+'/todos',{todo_id:todo.id});
  const checked=(await send('GET','/ideas')).items.find(r=>r.id===idea.id);
  if(!checked?.todos.some(r=>r.id===todo.id&&!r.deleted))return '关联已提交，等待回读';
  return '已核对关联';
}
export function ideaTransfers(api,request,boundScope,db,onChange){
  let busy=false,message='';
  async function check(write=false,selection=null){
    if(busy)return;
    busy=true;
    try{
      const local=(await api('/ideas')).items.filter(i=>i.todos.some(t=>!t.deleted));
      if(!local.length){message='';return;}
      const scope=await boundScope();
      if(!scope){message='等待工作区绑定';return;}
      const send=(method,path,body)=>request(scope,method,path,body);
      const listing=await send('GET','/ideas'),store=await db();
      const statuses=new Set();
      for(const idea of local)for(const todo of idea.todos.filter(t=>!t.deleted)){
        const key=JSON.stringify([LOCAL_SCOPE,'idea-link-scope',idea.id,todo.id]);
        const same=await store.transaction(['meta'],'readwrite',async tx=>{
          const prior=await tx.get('meta',key);
          if(prior)return prior.value===scope;
          await tx.put('meta',{key,value:scope});return true;
        });
        const requested=write===true && (!selection||selection.ideaId===idea.id&&selection.todoId===todo.id);
        statuses.add(same?await reconcileLink(idea,todo,listing,send,requested):'工作区已变化，已保留原关联');
      }
      message=[...statuses].join(' · ');
    }catch(e){message=[401,403].includes(e.status)?'桌面身份暂无关联权限，待办编号已保留':'尚未确认网站关联，原编号保留供重试';}
    finally{busy=false;onChange(message);}
  }
  return {check,status:()=>message};
}
