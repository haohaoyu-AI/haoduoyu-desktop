import {olderWidgetNotes,acknowledgeWidgetNote} from './widget-note-review.mjs';
import {installDesktopShell,showShortcutHelp,appendZoom} from './desktop-shell.mjs';
import {api, setDesktopPageRequest, setDesktopReadMerge} from './client.mjs';
import {LOCAL_DATABASE_NAME,LOCAL_SCOPE,beijingDay} from './common.mjs';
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
import {createDailyScores} from './daily-scores.mjs';
import {createWebsiteMirror} from './website-readonly.mjs';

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
  // The host says when the website stops or starts answering; offline scores go straight to the queue.
  let connection='online',flushTimer=0,flushFailures=0;
  const queuedDays=new Set();
  const dayLabel=date=>Number(date.slice(5,7))+'月'+Number(date.slice(8))+'日';
  function scoreNotice(event){
    if(event.kind==='queued'){queuedDays.add(event.date);return;}
    window.dispatchEvent(new Event('haoduoyu:daily-score-refresh'));
    const day=dayLabel(event.date),wasQueued=queuedDays.delete(event.date);
    if(event.kind==='synced'&&wasQueued)toast(day+'的打分已上传网站');
    else if(event.kind==='conflict')toast(day+'离线打的 '+event.score+' 分没有上传：网站上这一天已是'+
      (event.website==null?'未打分':' '+event.website+' 分')+'（在别处改过）。需要的话请重新打分。',true);
    else if(event.kind==='rejected')toast(day+'离线打的 '+event.score+' 分网站没有接受，请重新打分。',true);
  }
  const scores=createDailyScores({db,request:websiteRequest(bridge,{timeout:15000}),boundScope,
    offline:()=>connection==='offline',notify:scoreNotice});
  const retryDelays=[2,5,15,30,60];
  async function flushScores(){
    clearTimeout(flushTimer);
    if(!bridge||connection==='offline')return; // retried when the host reports the website again
    let sent=false;
    try {
      if(!(await scores.queued()).length){flushFailures=0;return;}
      sent=await scores.flush();
    } catch { sent=false; }
    if(sent){flushFailures=0;return;}
    flushTimer=setTimeout(flushScores,retryDelays[Math.min(flushFailures++,retryDelays.length-1)]*1000);
  }
  if(bridge)setDesktopPageRequest(async(path,options)=>{
    if(/^\/daily-scores(?:[?/]|$)/.test(path)){
      const result=await scores.handle(path,options);
      if(result?.queued)void flushScores();
      return result;
    }
    const scope=await boundScope();
    if(!scope)throw Error('请等待网站工作区完成核对。');
    return request(scope,options.method||'GET',path,options.body);
  });
  // Website notes and future to-dos are shown read-only next to the desktop's own records (see website-readonly.mjs).
  // No step is needed: lists read the cache at once; the cache follows the website after every sync round,
  // when the connection returns, and whenever a shown list is more than a minute old.
  let mirrorRefreshed=0;
  const mirror=createWebsiteMirror({db,request:websiteRequest(bridge,{timeout:15000}),boundScope,
    offline:()=>connection==='offline',today:()=>beijingDay(Date.now()),
    changed:target=>{
      window.dispatchEvent(new Event(target.kind==='notes'?'haoduoyu:native-note-committed':'haoduoyu:website-future-refreshed'));
      try{bridge?.postMessage('haoduoyu:website-readonly-changed');}catch{}
    }});
  async function refreshMirror(force=false){
    if(!bridge||connection==='offline'||!force&&Date.now()-mirrorRefreshed<30000)return;
    // A first start binds the website workspace during its first sync round: wait for that, unthrottled.
    try{if(!await boundScope())return;}catch{return;}
    mirrorRefreshed=Date.now();await mirror.refreshAll(force);
  }
  if(bridge){
    setDesktopReadMerge(mirror.merge);
    window.addEventListener('haoduoyu:desktop-status',()=>void refreshMirror());
    // Registered before the score listener below, so it marks the connection online itself.
    window.addEventListener('haoduoyu:connection-restored',()=>{connection='online';void refreshMirror(true);});
    setTimeout(()=>void refreshMirror(true),4000);
  }
  if(bridge){
    setTimeout(flushScores,3000);
    window.addEventListener('online',flushScores);
    // The connection came back without a restart: send queued scores and re-read website data in place.
    window.addEventListener('haoduoyu:connection-restored',()=>{
      connection='online';flushFailures=0;void flushScores();
      for(const name of ['haoduoyu:daily-score-refresh','haoduoyu:native-todo-committed','haoduoyu:native-note-committed'])
        window.dispatchEvent(new Event(name));
    });
  }
  const writeback=installWriteback(boundScope,db);
  const review=reviewEditor(request,boundScope);
  const links=ideaTransfers(api,request,boundScope,db,()=>{});
  if(bridge){
    window.addEventListener('online',()=>links.check());
    window.addEventListener('haoduoyu:connection-restored',()=>links.check());
    window.addEventListener('haoduoyu:idea-committed',e=>links.check(true,e.detail));
    setTimeout(()=>links.check(),5000);
  }
  let lastReview='';
  async function checkOldWidgetNotes(){
    const notes=await olderWidgetNotes(await db());
    const key=notes.map(row=>row.id).sort().join();
    if(key && key!==lastReview)toast('有往日挂件碎碎念待确认，按 Ctrl+K 选「确认挂件碎碎念」查看。');
    lastReview=key;
  }
  async function reviewWidgetNotes(){
    const database=await db(),notes=await olderWidgetNotes(database);
    openModal('确认挂件碎碎念','<section id="widget-note-review"></section>');
    const panel=document.querySelector('#widget-note-review');
    panel.append(element('p','muted','网站只接受北京时间当天新增的碎碎念。当天没有写回的记录已无法补传；点「确认保留在本机」后，原文会继续留在这台电脑上。'));
    if(!notes.length)panel.append(element('p','','暂无待确认的碎碎念。'));
    for(const row of notes){
      const entry=element('article','desk-system-card');
      entry.append(element('small','muted',row.date+' · '+(row.category==='life'?'生活':'工作')),
        element('p','',row.text),button('确认保留在本机',async()=>{
          await acknowledgeWidgetNote(database,row.id);bridge?.postMessage('haoduoyu:todo-local-change');await reviewWidgetNotes();
        }));
      panel.append(entry);
    }
  }
  if(bridge){
    window.addEventListener('haoduoyu:review-widget-notes',()=>reviewWidgetNotes().catch(()=>toast('往日记录读取失败，请重新打开。',true)));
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
    // Website requests follow the Windows proxy (including PAC) unless the owner picks one here.
    const proxyField=element('label','field','网络代理'),proxyMode=element('select'),proxyAddress=element('input'),proxyNote=element('small','muted');
    for(const [value,label] of [['system','跟随系统（默认）'],['manual','手动'],['none','不使用']])proxyMode.add(new Option(label,value));
    proxyMode.id='desktop-proxy-mode';proxyAddress.id='desktop-proxy-address';proxyAddress.type='text';
    proxyAddress.placeholder='127.0.0.1:7890';proxyAddress.hidden=true;proxyAddress.setAttribute('aria-label','代理地址');
    proxyMode.disabled=proxyAddress.disabled=!bridge;
    proxyMode.onchange=()=>{proxyAddress.hidden=proxyMode.value!=='manual';};
    const proxySave=button('保存代理设置',()=>{
      if(proxyMode.value==='manual'&&!proxyAddress.value.trim()){proxyNote.textContent='请填写代理地址，例如 127.0.0.1:7890。';return;}
      proxyNote.textContent='正在保存…';bridge?.postMessage(['proxy-set',proxyMode.value,proxyAddress.value.trim()]);
    });
    proxySave.id='desktop-proxy-save';proxySave.disabled=!bridge;
    proxyField.append(proxyMode,proxyAddress,proxySave,proxyNote);host.append(proxyField);
    bridge?.postMessage('haoduoyu:proxy:get');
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
    if(e.data?.kind==='desktop-connection'){
      connection=e.data.state==='offline'?'offline':'online';
      if(connection==='online'){flushFailures=0;void flushScores();}
    }
    if(e.data?.kind==='desktop-proxy'){
      const mode=document.getElementById('desktop-proxy-mode'),address=document.getElementById('desktop-proxy-address');
      if(mode&&address){
        mode.value=e.data.mode;address.value=e.data.address||'';address.hidden=e.data.mode!=='manual';
        mode.parentElement.querySelector('small').textContent=e.data.message||'';
      }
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
