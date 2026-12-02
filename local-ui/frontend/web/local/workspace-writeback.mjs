// Foreground transfers use the ordinary website routes. Dated todo background
// sync still relies on its server-side expected-workspace precondition.
import {acknowledgeWidgetNote} from './widget-note-review.mjs';
import {movedFutureRecords,recordWebsiteMove,futureAliases} from './future-transfer.mjs';
import {api} from './client.mjs';
import {beijingDay,canonical,LOCAL_SCOPE} from './common.mjs';

export function websiteRequest(bridge,{timeout=35000}={}) {
  return (scope,method,path,body={})=>new Promise((resolve,reject)=>{
    if(!bridge){reject(new Error('网站写回需要 Windows 工作台。'));return;}
    const id=crypto.randomUUID();
    const done=()=>{clearTimeout(timer);bridge.removeEventListener('message',receive);};
    function receive(e) {
      if(e.data?.kind!=='workspace-result'||e.data.id!==id)return;
      done();const r=e.data.result;
      if(Object.hasOwn(r,'data'))resolve(r.data);
      else reject(Object.assign(new Error(r.code),{status:r.status}));
    }
    const timer=setTimeout(()=>{done();reject(Object.assign(new Error('连接超时，请重新读取网站版本。'),{code:'DESKTOP_REQUEST_TIMEOUT'}));},timeout);
    bridge.addEventListener('message',receive);
    bridge.postMessage(['workspace-edit',id,scope,method,path,body]);
  });
}
export async function verifiedWrite({read,write,path,method,body,seen}) {
  const current=await read();
  if(canonical(current)!==canonical(seen))
    throw Object.assign(new Error('网站已有新版本，请比较两份内容后再选。'),{status:409,current});
  return write(method,path,body);
}
const node=(tag,text)=>Object.assign(document.createElement(tag),{textContent:text??''});
function control(text,fn) {
  const btn=node('button',text);btn.type='button';btn.className='btn secondary';btn.addEventListener('click',fn);return btn;
}
function field(label,element) {const l=node('label',label);l.append(element);return l;}
function select(options) {
  const s=node('select');for(const [value,label] of options){const o=node('option',label);o.value=value;s.append(o);}return s;
}
const headers={'X-Note-Labels-Version':'3','X-Note-Labels-Archive':'1'};
const display=row=>row?.text??row?.title??row?.name??'';
const today=()=>beijingDay(Date.now());
function equivalentContent(a,b) {
  if(!a||!b)return a===b;
  const fields=row=>[display(row),row.labels??[],row.period??null,row.recurrence??null,row.due_date??null,
    Boolean(row.archived_at),Boolean(row.deleted_at),Boolean(row.completed)];
  return canonical(fields(a))===canonical(fields(b));
}
export function installWriteback(boundScope,db) {
  const dialog=node('dialog');dialog.className='desktop-transfer';dialog.setAttribute('aria-label','与网站核对');
  const kind=select([['future','未来与重复待办'],['life','生活碎碎念'],['work','工作碎碎念'],['diary','日记小标题'],['labels','碎碎念标签']]);
  const date=node('input');date.type='date';date.value=today();
  const items=node('div'),detail=node('section'),status=node('p');status.setAttribute('role','status');
  const reload=control('读取两个版本',()=>run(load)),close=control('关闭',()=>dialog.close());
  const filters=node('div');filters.append(field('记录类型',kind),field('北京时间日期',date),reload,close);
  dialog.append(node('h2','与网站核对'),filters,status,items,detail);document.body.append(dialog);
  let scope='',busy=false,source,local,remote,id;
  let moves=new Map(),aliases=new Map();
  const request=websiteRequest(globalThis.chrome?.webview);
  const send=(method,path,body)=>request(scope,method,path,body);
  function onError(error){
    status.textContent=error.status===409?'版本冲突：本机原文已保留，请重新读取再选择。':
      error.status===412?'工作区已切换，请关闭并重新核对。':
      error.status===401||error.status===403?'当前桌面身份没有这项权限。':
      error.message==='WORKSPACE_HTTP'?'网站拒绝此操作（'+error.status+'），本机内容保留。':error.message;
  }
  async function run(fn){
    if(busy)return;
    busy=true;filters.inert=items.inert=detail.inert=true;
    try {await fn();}catch(e){onError(e);}
    finally {busy=false;filters.inert=items.inert=detail.inert=false;}
  }
  function collection() {
    if(kind.value==='future')return '/unscheduled-todos';
    if(kind.value==='diary')return '/diary-titles/'+date.value;
    if(kind.value==='labels')return '/note-entries/labels';
    return '/note-entries?category='+kind.value+'&date='+date.value;
  }
  function rows(data){
    if(kind.value==='diary')return [{...data,id:date.value}];
    if(kind.value==='labels'){
      const result=new Map((data.labels||[]).map(row=>[row.name,{...row,id:row.name}]));
      for(const row of data.archived_labels||[])result.set(row.name,{...result.get(row.name),...row,id:row.name});
      return [...result.values()];
    }
    return data.items??data.entries??[];
  }
  function resource(web=false) {
    if(kind.value==='future')return '/unscheduled-todos/'+(web?(aliases.get(id)??id):id);
    if(kind.value==='labels'||kind.value==='diary')return collection();
    return '/note-entries/'+id;
  }
  async function readOne(reader,web=false) {
    if(kind.value==='labels')return rows(await reader(collection())).find(row=>row.id===id)??null;
    try{return await reader(resource(web));}catch(e){if(e.status===404)return null;throw e;}
  }
  async function load(){
    detail.replaceChildren();items.replaceChildren();status.textContent='正在读取…';
    const checkpoint=await request('','GET','/workbench-snapshot/scope');
    if(!checkpoint.scope_id || scope && scope!==checkpoint.scope_id)throw Object.assign(new Error(),{status:412});
    const bound=await boundScope();
    if(bound && bound!==checkpoint.scope_id)throw Object.assign(new Error(),{status:412});
    scope=checkpoint.scope_id;
    const path=collection();
    // Compare the desktop's own records: the read-only website rows shown in lists are not local copies.
    const [a,b]=await Promise.all([api(path,{headers,websiteMirror:false}),send('GET',path)]);
    const store=await db();
    moves=kind.value==='future'?await movedFutureRecords(store):new Map();
    aliases=kind.value==='future'?await futureAliases(store,scope):new Map();
    const inverse=new Map([...aliases].map(([k,v])=>[v,k]));
    const keyFor=r=>inverse.get(r.id)??r.id;
    const all=new Map(rows(b).map(r=>[keyFor(r),{...r,id:keyFor(r)}]));for(const r of rows(a))all.set(r.id,r);
    if(['future','life','work'].includes(kind.value)){
      const deleted=await store.transaction(['entities'],'readonly',tx=>tx.getAll('entities'));
      for(const row of deleted)if(row.scope===LOCAL_SCOPE && row.value.deleted_at &&
        (kind.value==='future'?row.kind==='unscheduled_todo'&&!row.value.moved_to_date:
          row.kind==='note_entry'&&row.value.category===kind.value&&row.value.date===date.value))all.set(row.id,row.value);
    }
    for(const [key,move] of moves)all.set(key,move.source);
    const onWeb=new Map(rows(b).map(r=>[keyFor(r),r])),onDevice=new Map(rows(a).map(r=>[r.id,r]));
    for(const r of all.values()){
      const label=moves.has(r.id)?'待确认转换':!onWeb.has(r.id)?'仅本机':!onDevice.has(r.id)?'仅网站':
        equivalentContent(onDevice.get(r.id),onWeb.get(r.id))?'内容一致':'内容不同';
      items.append(control((display(r)||date.value)+' · '+label,()=>run(()=>inspect(r.id))));
    }
    if(!all.size)items.append(node('p','这一天还没有记录。可先在工作台本机保存，再来核对。'));
    status.textContent='选择一条记录，比较后写回。';
  }
  async function inspect(key){
    id=key;source=resource(true);
    [local,remote]=await Promise.all([readOne(p=>api(p,{headers})),readOne(p=>send('GET',p),true)]);
    render();
  }
  function summary(row){
    if(!row)return '此端暂无记录';
    return [display(row),row.labels?.join('、'),row.period,row.recurrence,row.due_date,
      row.archived_at?'已归档':'',row.deleted_at?'已删除':'',row.completed?'已完成':''].filter(Boolean).join(' · ')||'空标题';
  }
  function render(){
    detail.replaceChildren(node('h3','本机'),node('p',summary(local)),node('h3','网站'),node('p',summary(remote)));
    if(remote?.version!=null)detail.append(node('small','网站版本 '+remote.version));
    if(moves.has(id))detail.append(node('p','本机已转到 '+moves.get(id).date+'，待网站确认。'),
      control('写回本机的转换',()=>run(()=>move(moves.get(id).action==='complete-today',moves.get(id)))));
    if(!moves.has(id)&&local&&remote&&['future','life','work'].includes(kind.value)&&!remote.moved_to_date){
      if(local.deleted_at && !remote.deleted_at)detail.append(control('将网站记录移入回收站',()=>run(()=>trash(false))));
      if(remote.deleted_at)detail.append(control('恢复网站记录',()=>run(()=>trash(true))));
    }
    if(local&&!local.deleted_at)detail.append(control('采用本机内容，写回网站',()=>run(upload)));
    if(remote&&!moves.has(id))detail.append(control(remote.deleted_at?'采用网站删除状态':'采用网站内容，保存到本机',()=>run(download)));
    if(kind.value==='future'&&remote&&!remote.deleted_at&&!moves.has(id)){
      detail.append(control('网站：移到所选日期',()=>run(()=>move(false))),control('网站：完成到今天',()=>run(()=>move(true))));
    }
  }
  const webRead=()=>readOne(p=>send('GET',p),true);
  const localRead=()=>readOne(p=>api(p,{headers}));
  async function checked(method,path,body){
    return verifiedWrite({read:webRead,write:send,seen:remote,method,path,body});
  }
  async function trash(restore){
    const body={version:remote.version};
    if(kind.value!=='future')body.save_id=crypto.randomUUID();
    await checked(restore?'POST':'DELETE',source+(restore?'/restore':''),body);
    await inspect(id);status.textContent=restore?'已恢复网站记录。':'已移入网站回收站，可在此恢复。';
  }
  async function move(complete,previous=null){
    if(!remote && previous){
      const created=await checked('POST','/unscheduled-todos',{id:aliases.get(id)??id,text:local.text});
      remote=await webRead();
      if(remote?.version!==created.version||remote.text!==local.text)throw Object.assign(new Error(),{status:409});
      if(local.period||local.due_date)
        remote=await checked('PATCH',source+'/period',{period:local.period??null,recurrence:local.recurrence??null,due_date:local.due_date??null,version:remote.version});
    }
    if(!remote)throw new Error('请先写回此来源项。');
    if(!previous && local && !equivalentContent(local,remote))
      throw new Error('两端内容不同，请先选择要保留的内容。');
    if(canonical(await localRead())!==canonical(local))throw Object.assign(new Error(),{status:409});
    const result=await checked('POST',source+(complete?'/complete-today':'/move'),{date:previous?.date??(complete?today():date.value),version:remote.version});
    if(previous?.next&&!result.next)throw new Error('网站已转换，但回执缺少下一期标识。请在网站核对下一期，已保留本机记录。');
    await recordWebsiteMove(await db(),id,local,result,previous,scope,aliases.get(id)??id);
    await load();status.textContent=result.next?'已转入日期待办，网站已生成下一期。':'网站已确认转入日期待办。';
  }
  async function upload(){
    if(canonical(await localRead())!==canonical(local))throw Object.assign(new Error(),{status:409});
    if(remote && equivalentContent(local,remote)){
      if(canonical(await webRead())!==canonical(remote))throw Object.assign(new Error(),{status:409});
      if (['life','work'].includes(kind.value)) await acknowledgeWidgetNote(await db(),id);
      status.textContent='内容已一致。';return;
    }
    if(kind.value==='future'){
      if(!remote){
        const created=await checked('POST','/unscheduled-todos',{id,text:local.text});
        remote=await webRead();
        if(remote?.version!==created.version||remote.text!==local.text)throw Object.assign(new Error(),{status:409});
      }
      if(remote.text!==local.text)throw new Error('改已有文字需要网站授权；桌面公开身份不能调用 /todos/{id}/text。');
      if(remote.deleted_at||local.deleted_at)throw new Error('删除状态不同，请先核对回收站。');
      const timing=row=>({period:row.period??null,recurrence:row.recurrence??null,due_date:row.due_date??null});
      if(canonical(timing(local))!==canonical(timing(remote))){
        remote=await checked('PATCH',source+'/period',{...timing(local),version:remote.version});

      }
      if(local.completed!==remote.completed)await checked('PATCH',source,{completed:local.completed,version:remote.version});
    } else if(kind.value==='labels'){
      if(!remote)await checked('POST',source,{name:id,save_id:crypto.randomUUID()});
      else if(Boolean(local.archived_at)!==Boolean(remote.archived_at))
        await checked('POST',source,{name:id,action:local.archived_at?'archive':'restore',save_id:crypto.randomUUID()});
    } else {
      if(local.deleted_at||remote?.deleted_at)throw new Error('该记录已删除，请先核对回收站。');
      const fields=kind.value==='diary'?{title:local.title}:{category:local.category,date:local.date,text:local.text,labels:local.labels};
      await checked('PUT',source,{...fields,version:remote?.version??0,save_id:crypto.randomUUID()});
    }
    if (['life','work'].includes(kind.value)) await acknowledgeWidgetNote(await db(),id);
    await inspect(id);status.textContent='已重新读取网站版本。';
  }
  async function download(){
    if(canonical(await webRead())!==canonical(remote)||canonical(await localRead())!==canonical(local))
      throw Object.assign(new Error(),{status:409});
    const save=(method,path,body)=>api(path,{method,body,headers});
    if(remote.deleted_at){
      if(!local||local.deleted_at)throw new Error('本机已无有效记录。');
      const body={version:local.version};if(kind.value!=='future')body.save_id=crypto.randomUUID();
      await save('DELETE',resource(),body);await inspect(id);status.textContent='本机记录已移入回收站。';return;
    }
    if(local?.deleted_at){
      const body={version:local.version};if(kind.value!=='future')body.save_id=crypto.randomUUID();
      local=await save('POST',resource()+'/restore',body);
    }
    if(kind.value==='future'){
      let row=local??await save('POST','/unscheduled-todos',{id,text:remote.text});
      if(row.text!==remote.text)row=await save('PATCH','/todos/'+id+'/text',{text:remote.text,version:row.version});
      row=await save('PATCH',resource()+'/period',{version:row.version,period:remote.period??null,recurrence:remote.recurrence??null,due_date:remote.due_date??null});
      if(remote.completed!==row.completed)await save('PATCH',resource(),{completed:remote.completed,version:row.version});
    } else if(kind.value==='labels'){
      if(!local)await save('POST',source,{name:id,save_id:crypto.randomUUID()});
      if(Boolean(local?.archived_at)!==Boolean(remote.archived_at))await save('POST',source,{name:id,action:remote.archived_at?'archive':'restore',save_id:crypto.randomUUID()});
    } else {
      const fields=kind.value==='diary'?{title:remote.title}:{category:remote.category,date:remote.date,text:remote.text,labels:remote.labels};
      await save('PUT',source,{...fields,version:local?.version??0,save_id:crypto.randomUUID()});
    }
    await inspect(id);status.textContent='已保存到本机。';
  }
  kind.onchange=date.onchange=()=>run(load);
  dialog.addEventListener('cancel',e=>{if(busy)e.preventDefault();});
  return ()=>{scope='';dialog.showModal();void run(load);};
}
