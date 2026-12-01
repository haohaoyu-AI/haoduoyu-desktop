import {renderPage,navigate} from '../controller.mjs';
import {openModal,closeModal} from '../ui/modal.mjs';
import {toast} from '../ui/toast.mjs';

const modules=['todos','notes','ideas','ai-reports','review'];
const moduleNames=['每日待办','碎碎念','想法池','AI 日报','内容复盘'];
const keys=[...modules.map((_,n)=>['Ctrl+'+(n+1),moduleNames[n]]),
  ['Ctrl+N','新建待办'],['Ctrl+Shift+N','记碎碎念'],['Ctrl+K','命令面板'],
  ['Ctrl+Alt+Space / J / N','全局快速记录（以 Windows 设置为准）'],['F5 / Ctrl+R','刷新数据'],['Esc','关闭弹层']];
export function showShortcutHelp(){
  openModal('快捷键帮助','<dl>'+keys.map(([key,label])=>'<dt><kbd>'+key+'</kbd></dt><dd>'+label+'</dd>').join('')+'</dl>');
}
function eventually(selector,action){
  const tryNow=()=>{const el=document.querySelector(selector);if(!el)return false;action(el);return true;};
  if(tryNow())return;
  const observer=new MutationObserver(()=>{if(tryNow())observer.disconnect();});
  observer.observe(document.getElementById('app'),{childList:true,subtree:true,attributes:true});
  setTimeout(()=>observer.disconnect(),2000);
}
export function installDesktopShell(bridge){
  const overlay=()=>document.querySelector('#overlay > *,dialog[open]');
  let refreshing=false;
  async function refresh(){
    if(refreshing||overlay())return;
    bridge?.postMessage('app-refresh');
    if(document.activeElement?.matches('textarea,input:not([type=button]),[contenteditable=true]')){
      toast('已请求同步，当前输入已保留');return;
    }
    refreshing=true;
    try{await renderPage();toast('已重新读取当前页面');}
    catch{toast('读取失败，本机内容已保留。',true);}finally{refreshing=false;}
  }
  document.addEventListener('keydown',e=>{
    if(e.isComposing || e.keyCode===229 || e.altKey || e.metaKey)return;
    const k=e.key.toLowerCase();
    if(k==='f5'||e.ctrlKey&&k==='r'){e.preventDefault();void refresh();return;}
    if(e.ctrlKey&&['p','u','+','-','=','0'].includes(k)){e.preventDefault();return;}
    if(!e.ctrlKey || overlay() || e.repeat)return;
    if(!e.shiftKey && /^[1-5]$/.test(k)){e.preventDefault();navigate(modules[Number(k)-1]);}
    if(k==='n'){e.preventDefault();navigate(e.shiftKey?'notes':'todos');
      if(e.shiftKey)eventually('[data-notes-action=new]:not([hidden])',button=>{button.click();eventually('#notes-active-entry textarea',el=>el.focus());});
      else eventually('#todo-text',el=>el.focus());}
  },true);
  document.addEventListener('wheel',e=>{if(e.ctrlKey)e.preventDefault();},{passive:false,capture:true});
  document.addEventListener('dragstart',e=>{if(!e.target.closest?.('textarea,input,[contenteditable=true]'))e.preventDefault();});
  let lastPage='',lastTab='';
  const observe=()=>{
    const main=document.querySelector('#main');if(!main)return;
    const page=document.querySelector('#site-nav .active[data-nav]')?.dataset.nav;
    const tab=Array.from(main.querySelectorAll('[role=tab][aria-selected=true],.page-tabs .active,[aria-pressed=true][data-ai-daily-tab]'))
      .map(el=>el.textContent).join('|');
    if(page && (page!==lastPage || tab!==lastTab)){
      if(lastPage&&!matchMedia('(prefers-reduced-motion: reduce)').matches){
        main.getAnimations().filter(a=>a.id==='desktop-route').forEach(a=>a.cancel());
        main.animate([{opacity:.82},{opacity:1}],{duration:165,easing:'ease-out',id:'desktop-route'});
      }
      lastPage=page;lastTab=tab;
    }
  };
  new MutationObserver(observe).observe(document.getElementById('app'),{subtree:true,childList:true,attributes:true,attributeFilter:['aria-selected','aria-pressed','class']});
  let lastStatus='';
  bridge?.addEventListener('message',({data})=>{
    if(data?.kind==='app-zoom'){const select=document.getElementById('windows-zoom');if(select)select.value=data.value;}
    if(data?.kind!=='desktop-sync-status')return;
    const status=data.text??'';
    if(status!==lastStatus){
      if(!status && lastStatus.includes('同步'))toast('待办已同步');
      if(/失败|暂不可用|未能/.test(status))toast(status,true);
      lastStatus=status;
    }
  });
}
export function appendZoom(host,bridge){
  const label=document.createElement('label'),select=document.createElement('select');
  label.className='field';label.textContent='内容缩放';select.id='windows-zoom';
  for(const n of [75,85,100,110,125,150,175,200])select.add(new Option(n+'%',n));
  select.value='100';select.onchange=()=>bridge?.postMessage('app-zoom:'+select.value);
  label.append(select);host.append(label);bridge?.postMessage('app-zoom:get');
}
