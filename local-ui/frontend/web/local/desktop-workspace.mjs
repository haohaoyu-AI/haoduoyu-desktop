import {olderWidgetNotes,acknowledgeWidgetNote} from './widget-note-review.mjs';
import {installDesktopShell,showShortcutHelp,appendZoom} from './desktop-shell.mjs';
import {api, setDesktopPageRequest} from './client.mjs';
import {LOCAL_DATABASE_NAME,LOCAL_SCOPE} from './common.mjs';
import {openOfflineDB} from '../offline/db.mjs';
import {openModal,closeModal} from '../ui/modal.mjs';
import {openIdeaTodo} from '../pages/ideas.mjs';
import {desktopNoteSuggestionSetting} from './note-suggestions.mjs';
import {getLocalRuntime} from './runtime.mjs';
import {toast} from '../ui/toast.mjs';
import {resolveDesktopTodo} from '../../../desktop-sync/desktop-todo-sync.mjs';
import {ideaTransfers} from './idea-transfer.mjs';
import {systemIntegration} from './desktop-system.mjs';
import {installWriteback,websiteRequest} from './workspace-writeback.mjs';
import {reviewEditor} from './review-edit.mjs';
import {element,button} from './desktop-controls.mjs';

const nav = page => document.querySelector('#site-nav [data-nav="'+page+'"]')?.click();

export function installDesktopWorkspace() {
  let database,checking=false,deferredConflict=false,hotkey='Space',status='';
  const dismissed=new Set();
  const bridge=globalThis.chrome?.webview;
  installDesktopShell(bridge);
  const db=()=>database??=openOfflineDB({name:LOCAL_DATABASE_NAME});
  const boundScope=async()=>(await db()).transaction(['meta'],'readonly',async tx=>
    (await tx.get('meta',JSON.stringify([LOCAL_SCOPE,'desktop-auto-todos-v1','binding'])))?.value.scope);
  const request=websiteRequest(bridge);
  if(bridge)setDesktopPageRequest(async(path,options)=>{
    const scope=await boundScope();
    if(!scope)throw Error('请等待网站工作区完成核对。');
    return request(scope,options.method||'GET',path,options.body);
  });
  const writeback=installWriteback(boundScope,db);
  const review=reviewEditor(request,boundScope);
  const links=ideaTransfers(api,request,boundScope,db,()=>{});
  if(bridge){
    window.addEventListener('online',()=>links.check());
    window.addEventListener('haoduoyu:idea-committed',e=>links.check(true,e.detail));
    setTimeout(()=>links.check(),5000);
  }
  let lastReview='';
  async function checkOldWidgetNotes(){
    const notes=await olderWidgetNotes(await db());
    const key=notes.map(row=>row.id).sort().join();
    if(key && key!==lastReview)toast('昨天及以前在挂件记的碎碎念还没写回网站，按 Ctrl+K 选「确认挂件碎碎念」查看。');
    lastReview=key;
  }
  async function reviewWidgetNotes(){
    const database=await db(),notes=await olderWidgetNotes(database);
    openModal('确认挂件碎碎念','<section id="widget-note-review"></section>');
    const panel=document.querySelector('#widget-note-review');
    panel.append(element('p','muted','这些是在桌面挂件记、还没写回网站的碎碎念。网站只接受当天的碎碎念，请核对原文后确认保留在本机。'));
    if(!notes.length)panel.append(element('p','','暂无待确认的碎碎念。'));
    for(const row of notes){
      const entry=element('article','desk-system-card');
      entry.append(element('small','muted',row.date+' · '+(row.category==='life'?'生活':'工作')),
        element('p','',row.text),button('确认保留在本机',async()=>{
          await acknowledgeWidgetNote(database,row.id);await reviewWidgetNotes();
        }));
      panel.append(entry);
    }
  }
  if(bridge){
    const check=()=>{void checkOldWidgetNotes().catch(()=>{});};
    window.addEventListener('online',check);window.addEventListener('focus',check);
    setTimeout(check,1500);
  }
  async function openTodo(date){
    nav('todos');
    for(let i=0;i<40;i++){
      const field=document.querySelector('#todo-date');
      if(field){if(field.value!==date){field.value=date;field.dispatchEvent(new Event('change',{bubbles:true}));}return true;}
      await new Promise(done=>setTimeout(done,50));
    }
    return false;
  }
  window.addEventListener('haoduoyu:open-widget-row',async event=>{
    const {date,id}=event.detail;
    if(!await openTodo(date))return;
    document.querySelector('[data-action="todo-panel"][data-panel=""]')?.click();
    for(let attempt=0;attempt<30;attempt++){
      const row=document.querySelector('.daily-todo-row[data-id="'+CSS.escape(id)+'"]');
      if(row){row.scrollIntoView({block:'center'});row.querySelector('.todo-row-menu')?.focus();return;}
      await new Promise(done=>setTimeout(done,75));
    }
  });
  const system=systemIntegration(api,bridge,boundScope,request,openTodo);
  function settings(){
    openModal('Windows 设置','<div id="desktop-options" class="form-grid"></div>');
    const host=document.querySelector('#desktop-options');
    const field=element('label','field','快速记录快捷键'),select=element('select'),message=element('small','muted');
    for(const key of ['Space','J','N'])select.add(new Option('Ctrl + Alt + '+key,key));
    select.value=hotkey;select.disabled=!bridge;select.id='desktop-capture-key';
    select.onchange=()=>bridge?.postMessage('haoduoyu:capture-key:'+select.value);
    field.append(select,message);host.append(field);appendZoom(host,bridge);
    host.append(button('打开关窗草稿文件夹',()=>bridge?.postMessage('app-open-close-drafts')));system.preferences(host);host.insertAdjacentHTML("beforeend",desktopNoteSuggestionSetting());
    bridge?.postMessage('haoduoyu:capture-key:get');
  }
  async function conflicts(manual=false){
    if(checking)return;
    if(document.querySelector('#overlay > *,dialog[open]')){deferredConflict=true;return;}
    deferredConflict=false;
    checking=true;
    try {
      const store=await db(),scope=await boundScope();
      const rows=await store.transaction(['conflicts'],'readonly',tx=>tx.getAll('conflicts'));
      const row=rows.find(r=>r.protocol==='desktop-auto-todos-v1' && r.scope===scope && r.local &&
        (manual || !r.decision && !dismissed.has(JSON.stringify([r.id,r.local.version,(r.remote??r.responseCurrent)?.version]))));
      if(!row){if(manual)toast(status||'暂无待处理冲突');return;}
      if(document.querySelector('#overlay > *,dialog[open]')){deferredConflict=true;return;}
      const remote=row.remote??row.responseCurrent;
      dismissed.add(JSON.stringify([row.id,row.local.version,remote?.version]));
      openModal('待办同步冲突','<div class="offline-conflict" id="desktop-conflict"></div>');
      const host=document.getElementById('desktop-conflict');
      host.append(element('h3','','两份内容已保留'),element('p','','本机内容'),element('pre','',row.local.text),
        element('p','','网站内容'),element('pre','',remote?.deleted_at?'已删除':remote?.text??'等待核对网站记录'));
      if(!remote)return;
      if(row.decision)host.append(element('p','muted','选择已保存在本机，等待核对网站记录。'));
      const actions=element('div','offline-conflict-actions');
      const choices=[['website','用线上'],['copy','两份都留']];
      if(row.reason==='text-version'&&!remote.deleted_at)choices.unshift(['mine','用本机文字']);
      for(const [value,label] of choices)actions.append(button(label,async()=>{
        try {await resolveDesktopTodo(store,row,value);closeModal();bridge?.postMessage('haoduoyu:todo-local-change');
          window.dispatchEvent(new Event('haoduoyu:native-todo-committed'));void conflicts();}
        catch{closeModal();toast('内容已变化，请重新核对。',true);void conflicts(true);}
      }));
      host.append(actions);
    }finally{checking=false;}
  }
  function commands(){
    openModal('命令面板','<label class="field">搜索命令或待办<input id="desktop-command-query" type="search"></label><div id="desktop-command-list" class="form-grid"></div>');
    const input=document.getElementById('desktop-command-query'),list=document.getElementById('desktop-command-list');
    const commands=[...Array.from(document.querySelectorAll('#site-nav .nav-item[data-nav]'),node=>[node.textContent.trim(),()=>node.click()]),
      ['快速记录',()=>bridge?.postMessage('haoduoyu:quick-capture')],['打开或关闭桌面挂件',()=>bridge?.postMessage('haoduoyu-open-native-sticky')],['确认挂件碎碎念',reviewWidgetNotes],['Windows 设置',settings],['快捷键帮助',showShortcutHelp],
      ['与网站核对并写回',writeback],['处理待办冲突',()=>conflicts(true)],['文章指标与复盘',review],
      ['核对待办关联',async()=>{await links.check(true);toast(links.status()||'暂无待核对关联');}],
      ['工作提醒',()=>system.showReminders()],['AI 待拍板',()=>system.showReminders(true)],
      ...Array.from(document.querySelectorAll('.idea-card[data-status=idea]'),card=>['转成待办 · '+card.querySelector('.idea-title-text').textContent,()=>openIdeaTodo(card.dataset.idea)]),
      ...Array.from(document.querySelectorAll('#todo-items .daily-todo-row'),row=>[row.querySelector('.daily-todo-text')?.textContent,
        ()=>{row.scrollIntoView({block:'center'});row.querySelector('input,button')?.focus();}])];
    function render(){
      const found=commands.filter(([label])=>label && label.toLowerCase().includes(input.value.trim().toLowerCase()));
      list.replaceChildren(...found.map(([label,action])=>button(label,()=>{closeModal();action();})));
      if(!found.length)list.append(element('p','muted','没有匹配的命令或待办'));
    }
    render();input.oninput=render;
    input.closest('[role=dialog]').addEventListener('keydown',e=>{
      if(e.isComposing||e.keyCode===229)return;
      const buttons=[...list.querySelectorAll('button')],i=buttons.indexOf(document.activeElement);
      if(!buttons.length)return;
      if(e.key==='Enter'&&document.activeElement===input){e.preventDefault();buttons[0].click();}
      if(e.key==='ArrowUp'||e.key==='ArrowDown'){e.preventDefault();buttons[(i<0?(e.key==='ArrowDown'?0:buttons.length-1):(i+(e.key==='ArrowDown'?1:-1)+buttons.length)%buttons.length)].focus();}
    });
    requestAnimationFrame(()=>input.focus());
  }
  globalThis.haoduoyuCapture=async({kind,text,id,date})=>{
    if(kind==='todo')await api('/todos',{method:'POST',body:{id,date,text}});
    else if(kind==='note')await api('/note-entries/'+id,{method:'PUT',headers:{'X-Note-Labels-Version':'3'},body:{version:0,save_id:id,category:'life',date,text,labels:['生活']}});
    else return false;
    window.dispatchEvent(new Event('haoduoyu:native-todo-committed'));if(kind==='note')nav('notes');return true;
  };
  document.addEventListener('keydown',e=>{
    if(e.ctrlKey&&!e.altKey&&!e.metaKey&&!e.isComposing&&e.keyCode!==229&&e.key.toLowerCase()==='k'&&
      !document.querySelector('#overlay > *,dialog[open]')){e.preventDefault();commands();}
  });
  bridge?.addEventListener('message',e=>{
    if(e.data?.kind==='capture-key'){
      hotkey=e.data.key;const select=document.getElementById('desktop-capture-key');
      if(select){select.value=hotkey;select.nextElementSibling.textContent=e.data.message||'';}
    }
    if(e.data?.kind==='desktop-sync-status'){
      status=e.data.text||'';
      void getLocalRuntime().then(local=>local.refreshDesktopStatus());
      if(status.includes('冲突'))void conflicts();
    }
  });
  window.addEventListener('haoduoyu:open-desktop-conflicts',()=>conflicts(true));
  window.addEventListener('haoduoyu:desktop-status',()=>conflicts());
  const overlay=document.getElementById('overlay');
  if(overlay)new MutationObserver(()=>{if(deferredConflict&&!overlay.firstChild)void conflicts();})
    .observe(overlay,{childList:true});
  document.addEventListener('close',()=>{if(deferredConflict)void conflicts();},true);
  // A retained conflict can also be reopened after a restart from Ctrl+K.
  void conflicts();
}
