import {reviewEditor} from './review-edit.mjs';
import {ideaTransfers} from './idea-transfer.mjs';
import {systemIntegration} from './desktop-system.mjs';
import {installWriteback,websiteRequest} from './workspace-writeback.mjs';
import {api} from './client.mjs';
import {LOCAL_DATABASE_NAME,LOCAL_SCOPE,beijingDay} from './common.mjs';
import {openOfflineDB} from '../offline/db.mjs';
import {button,element,glyph,setText,chooseDay,shiftDay,dayName} from './desktop-controls.mjs';
import {desktopTasks} from './desktop-tasks.mjs';
import {commandPalette} from './desktop-commands.mjs';

const modules=[['todos','每日待办','check'],['notes','碎碎念','edit'],['ideas','想法池','bulb'],
  ['ai-reports','AI 日报','calendar'],['review','内容复盘','chart'],['settings','设置','settings']];
const nav=id=>document.querySelector('#site-nav .nav-item[data-nav="'+id+'"]')?.click();
const bridge=()=>globalThis.chrome?.webview;
const activeDate=()=>document.querySelector('#desk-system-day')??document.querySelector('#todo-date,#notes-date');
function goDate(date) {
  if(!activeDate())nav('todos');
  const field=activeDate();
  if(field){field.value=date;field.dispatchEvent(new Event('change',{bubbles:true}));}
}
function notesDesign(root) {
  // Reuse the real editor, draft journal, labels and IME handlers.
  if(!root.querySelector('.desk-notes-title'))root.prepend(element('h1','desk-notes-title','碎碎念'));
  const newEntry=root.querySelector('[data-notes-action="new"]');
  if(newEntry && !newEntry.nextElementSibling?.classList.contains('desk-note-start')){
    const start=element('label','desk-note-start');
    const input=element('textarea');
    input.rows=2;input.placeholder='写下一点想说的话…';input.setAttribute('aria-label','写一条碎碎念');
    // Focusing the writing surface opens the journal's real editor synchronously,
    // before any typing or IME composition, with its ordinary draft identity.
    input.onfocus=()=>newEntry.click();
    start.append(glyph('edit',20),input);newEntry.classList.add('desk-new-entry');newEntry.after(start);
  }
  const score=root.querySelector('#daily-score');
  if(!score)return;
  let range=score.querySelector('.desk-score-range');
  if(!range){
    const wrapper=element('div','desk-score');
    range=element('input','desk-score-range');range.type='range';range.min='1';range.max='10';
    range.setAttribute('aria-label','今日打分，1 至 10 分');
    range.onchange=()=>score.querySelector('[data-daily-score="'+range.value+'"]')?.click();
    wrapper.append(element('small','','1'),range,element('small','','10'));
    score.querySelector('.daily-score-scale').after(wrapper);
  }
  const pressed=score.querySelector('[data-daily-score][aria-pressed="true"]');
  range.disabled=score.querySelector('[data-daily-score]').disabled;
  const value=pressed?.dataset.dailyScore;
  if(document.activeElement!==range)range.value=value??'1';
  range.dataset.unset=String(!value);
  range.setAttribute('aria-valuetext',value?value+' 分':'尚未打分');
  const status=score.querySelector('#daily-score-status'),message=status.textContent.trim();
  status.title=message;status.classList.toggle('desk-score-status',Boolean(message));
  if(message)status.tabIndex=0;else status.removeAttribute('tabindex');
}
export function installDesktopWorkspace() {
  document.documentElement.classList.add('desktop-workspace');
  let database,scheduled=false,key='Space',statusText='同步状态待确认',settingsKeyRead=false;
  const db=()=>database??=openOfflineDB({name:LOCAL_DATABASE_NAME});
  const boundScope=async()=>{
    const store=await db();
    return store.transaction(['meta'],'readonly',async tx=>(await tx.get('meta',JSON.stringify([LOCAL_SCOPE,'desktop-auto-todos-v1','binding'])))?.value.scope);
  };
  const transfer=installWriteback(boundScope,db);
  async function openSystemTodo(date){
    nav('todos');
    for(let tries=0;tries<40;tries++){
      const field=document.querySelector('#todo-date');
      if(field){if(field.value!==date){field.value=date;field.dispatchEvent(new Event('change',{bubbles:true}));}return true;}
      await new Promise(done=>setTimeout(done,50));
    }
    return false;
  }
  const system=systemIntegration(api,bridge(),boundScope,websiteRequest(bridge()),openSystemTodo);
  function schedule(){
    if(scheduled)return;
    scheduled=true;requestAnimationFrame(()=>{scheduled=false;void update().catch(err=>console.error('桌面工作台更新失败',err));});
  }
  const editReview=reviewEditor(websiteRequest(bridge()),boundScope);
  const links=ideaTransfers(api,websiteRequest(bridge()),boundScope,db,schedule);
  if(bridge()){
    window.addEventListener('online',links.check);
    window.addEventListener('haoduoyu:idea-committed',e=>links.check(true,e.detail));
    setTimeout(links.check,5000);
  }
  const tasks=desktopTasks(db,schedule);
  const commands=()=>[
    ...modules.map(([id,name,icon])=>['跳转',name,icon,'',()=>nav(id)]),
    ['操作','文章指标与复盘写回','edit','',editReview],
    ['跳转','工作提醒','calendar','',()=>system.showReminders()],
    ['跳转','AI 待拍板','bulb','',()=>system.showReminders(true)],
    ['操作','添加待办','plus','N',()=>{nav('todos');document.querySelector('#todo-text')?.focus();}],
    ['操作','快速记录','edit','Ctrl Alt '+key,()=>bridge()?.postMessage('haoduoyu:quick-capture')],
    ['操作','与网站核对并写回','refresh','',transfer],
    ['操作','快捷键帮助','key','?',()=>openCommands(true)],
    ...Array.from(document.querySelectorAll('#todo-items .daily-todo-row[data-id]'),r=>
      ['待办',r.querySelector('.daily-todo-text').textContent,'check','',()=>tasks.select(r)])];
  const openCommands=commandPalette(commands,()=>key);
  const bar=element('header','desk-toolbar');
  const dates=element('div','desk-date-nav');
  const getDate=()=>activeDate()?.value||beijingDay(Date.now());
  const day=button('',e=>chooseDay(e.currentTarget,getDate(),goDate,activeDate()?.max),null,'desk-date-name');
  day.title='打开月历';day.setAttribute('aria-label','打开月历');
  const earlier=button('‹',()=>goDate(shiftDay(getDate(),-1)),null,'desk-icon');
  const later=button('›',()=>goDate(shiftDay(getDate(),1)),null,'desk-icon');
  earlier.setAttribute('aria-label','前一天');later.setAttribute('aria-label','后一天');
  dates.append(earlier,day,later);
  const search=button('搜索或输入命令 Ctrl K',()=>openCommands(),'search','desk-search');
  search.append(element('span','','搜索或输入命令'),element('kbd','','Ctrl K'));
  const sync=button('同步状态 · 与网站核对',transfer,'refresh','desk-sync');
  bar.append(dates,search,sync);
  const fold=button('折叠导航',()=>{
    const root=document.documentElement, folded=root.classList.toggle('desk-folded');
    try{localStorage.setItem('desktop-nav-folded',String(folded));}catch{}
    fold.setAttribute('aria-expanded',String(!folded));fold.title=folded?'展开导航':'折叠导航';fold.setAttribute('aria-label',fold.title);
  },'menu','desk-fold');
  try{document.documentElement.classList.toggle('desk-folded',localStorage.getItem('desktop-nav-folded')==='true');}catch{}
  fold.setAttribute('aria-expanded',String(!document.documentElement.classList.contains('desk-folded')));
  const subnav=element('nav','desk-subnav');subnav.setAttribute('aria-label','当前模块视图');
  let subnavKey='';
  function updateSubnav() {
    const active=document.querySelector('#site-nav .nav-list .active');
    const section=active?.dataset.nav;
    const targets=section==='todos'?'#todo-heading .todo-page-tab':section==='notes'?'#daily-notes [data-notes-view]':null;
    const controls=targets?[...document.querySelectorAll(targets)]:[];
    if(!controls.length){subnav.remove();subnavKey='';return;}
    const signature=section+controls.map(c=>c.textContent+c.getAttribute('aria-pressed')+c.getAttribute('aria-current')).join();
    if(signature!==subnavKey){
      subnavKey=signature;subnav.replaceChildren(...controls.map((c,i)=>{
        const link=button(c.textContent,()=>document.querySelectorAll(targets)[i]?.click(),null,'desk-subview');
        link.setAttribute('aria-current',c.getAttribute('aria-pressed')==='true'||c.getAttribute('aria-current')==='page'?'page':'false');
        return link;
      }));
    }
    if(active.nextElementSibling!==subnav)active.after(subnav);
  }
  function settings(main) {
    const host=main.querySelector('.todo-settings')??(document.querySelector('#site-nav .active[data-nav=settings]')?main.querySelector('#page-content'):null);
    if(!host){settingsKeyRead=false;return;}
    if(host.querySelector('.desk-hotkey-setting'))return;
    const label=element('label','desk-hotkey-setting','快速记录快捷键');
    const input=element('select'),message=element('small');
    for(const k of ['Space','J','N']){const option=element('option','','Ctrl + Alt + '+k);option.value=k;input.append(option);}
    input.value=key;input.disabled=!bridge();
    input.setAttribute('aria-label','快速记录快捷键');
    input.onchange=()=>bridge()?.postMessage('haoduoyu:capture-key:'+input.value);
    message.setAttribute('role','status');label.append(input,message);host.append(label);
    system.preferences(host);
    if(!settingsKeyRead){settingsKeyRead=true;bridge()?.postMessage('haoduoyu:capture-key:get');}
  }
  bridge()?.addEventListener('message',e=>{
    if(e.data?.kind==='desktop-material')document.documentElement.classList.toggle('desk-native-mica',e.data.mica===true);
    if(e.data?.kind==='capture-key'){
      key=e.data.key;
      const box=document.querySelector('.desk-hotkey-setting');
      if(box){box.querySelector('select').value=key;setText(box.querySelector('small'),e.data.message||'');}
    }
    if(e.data?.kind==='desktop-sync-status'){statusText=e.data.text||'已同步';schedule();}
  });
  bridge()?.postMessage('haoduoyu:capture-key:get');
  bridge()?.postMessage('haoduoyu:sync-status:get');
  bridge()?.postMessage('haoduoyu:material:get');
  async function update() {
    const main=document.querySelector('main#main'),shell=main?.closest('.shell');if(!shell)return;
    const workspace=main.parentElement;
    if(bar.parentElement!==workspace)workspace.prepend(bar);
    const brand=shell.querySelector('.sidebar-brand');if(!brand.contains(fold))brand.append(fold);
    const navList=shell.querySelector('#site-nav .nav-list');
    if(navList&&!navList.querySelector('.desk-reminders')){
      for(const [title,icon,decisions] of [['工作提醒','calendar',false],['AI 待拍板','bulb',true]]){
        const link=button(title,()=>system.showReminders(decisions),icon,'nav-item desk-reminders');
        link.dataset.deskView=decisions?'decisions':'work';link.append(element('span','nav-label',title));navList.append(link);
      }
    }
    if(system.active()){subnav.remove();subnavKey='';}else updateSubnav();
    setText(day,dayName(getDate()));later.disabled=Boolean(activeDate()?.max && getDate()>=activeDate().max);
    sync.title=(navigator.onLine?statusText:'离线，数据保存在本机')+' · 与网站核对';sync.setAttribute('aria-label',sync.title);
    sync.dataset.alert=String(!navigator.onLine||/失败|暂停|冲突|重试/.test(statusText));
    const ideaPage=document.querySelector('#site-nav .active[data-nav=ideas]') ? main.querySelector('#page-content') : null;
    if(ideaPage){
      let action=ideaPage.querySelector('.desk-idea-check');
      if(!action){action=button('核对并写回待办关联',()=>links.check(true),null,'desk-idea-check');ideaPage.prepend(action);}
      setText(action,links.status()||'核对并写回待办关联');
    }
    const notes=main.querySelector('#daily-notes');if(notes)notesDesign(notes);
    for(const hint of main.querySelectorAll('#ai-report-list-status,#ai-onepage-status,#todo-future-status,#notes-history-status')){
      hint.classList.toggle('desk-empty-message',/^(暂无|还没有|这个月还没有|这个月没有|这一天还没有)/.test(hint.textContent));
    }
    const reviewPage=document.querySelector('#site-nav .active[data-nav=review]')?main.querySelector('#page-content'):null;
    if(reviewPage&&!reviewPage.querySelector('.desk-review-edit'))reviewPage.prepend(button('文章指标与复盘写回',editReview,null,'desk-review-edit'));
    settings(main);await tasks.update(main);
  }
  globalThis.haoduoyuCapture=async({kind,text,id,date})=>{
    if(kind==='todo')await api('/todos',{method:'POST',body:{id,date,text}});
    else if(kind==='note')await api('/note-entries/'+id,{method:'PUT',headers:{'X-Note-Labels-Version':'3'},body:{version:0,save_id:id,category:'life',date,text,labels:['生活']}});
    else return false;
    window.dispatchEvent(new Event('haoduoyu:native-todo-committed'));if(kind==='note')nav('notes');return true;
  };
  document.addEventListener('keydown',e=>{
    if(e.isComposing||e.keyCode===229)return;
    if(e.ctrlKey&&!e.altKey&&e.key.toLowerCase()==='k'){e.preventDefault();openCommands();return;}
    if(document.querySelector('dialog[open],#overlay > *,.popover'))return;
    if(e.key==='Escape'){if(system.active())system.close();else tasks.close();return;}
    if(e.ctrlKey||e.altKey||e.metaKey||e.target.closest?.('input,textarea,select,[contenteditable=true]'))return;
    if(e.key.toLowerCase()==='n' && document.querySelector('#todo-form')?.offsetWidth){e.preventDefault();document.querySelector('#todo-text').focus();}
    if(e.key==='?'){e.preventDefault();openCommands(true);}
  });
  new MutationObserver(records=>{
    if(records.some(r=>!r.target.closest?.('.desktop-inspector,.desk-toolbar,.desk-subnav,.desk-hotkey-setting')))schedule();
  }).observe(document.querySelector('#app'),{childList:true,subtree:true});
  for(const event of ['online','offline','haoduoyu:desktop-status'])window.addEventListener(event,schedule);
  schedule();
}
