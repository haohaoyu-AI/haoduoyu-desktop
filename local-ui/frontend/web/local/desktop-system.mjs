import {beijingDay} from './common.mjs';
import {visibleWorkReminders} from '../core/work-reminders-state.mjs';
import {dayDecisions,decisionStatus} from '../pages/ai-decisions.mjs';
import {element,button} from './desktop-controls.mjs';

export async function systemSnapshot(api, day) {
  const [todos, reminders] = await Promise.all([api('/todos?date='+day),api('/work-reminders?date='+day)]);
  const tasks = todos.items.map(({id,text,version,completed})=>({id,text,version,completed,kind:'todo',date:day}));
  return {day,total:tasks.length,rows:tasks.slice(0,5),alerts:[
    ...visibleWorkReminders(reminders.items).map(({id,summary,version})=>({id,text:summary,version,kind:'work',date:day})),
    ...tasks.filter(t=>!t.completed)
  ]};
}
export async function setSystemTodo(api, row, completed) {
  const current=await api('/todos/'+row.id);
  if(current.deleted_at || current.date!==row.date) return false;
  if(current.completed===completed)return true;
  if(current.version!==row.version)return false;
  await api('/todos/'+row.id,{method:'PATCH',body:{completed,version:current.version}});
  return true;
}
export function systemIntegration(api, bridge, boundScope, request, goDate) {
  const today=()=>beijingDay(Date.now());
  let remindersView,selectedLink;
  const active=()=>Boolean(remindersView?.isConnected);
  function close(){
    if(!active())return;
    remindersView.remove();selectedLink?.removeAttribute('aria-current');
    document.querySelector('#site-nav [data-nav].active')?.setAttribute('aria-current','page');
    remindersView=null;
  }
  document.addEventListener('click',e=>{if(e.target.closest?.('#site-nav [data-nav]'))close();},true);
  window.addEventListener('popstate',close);
  async function showReminders(decisions=false, date=today()){
    close();
    const host=document.querySelector('main#main');if(!host)return;
    const panel=element('section','desk-system-view');
    remindersView=panel;panel.setAttribute('aria-label',decisions?'AI 待拍板':'工作提醒');
    const heading=element('h1','',panel.getAttribute('aria-label')), day=element('input');
    day.type='hidden';day.id='desk-system-day';day.value=date;
    document.querySelector('#site-nav [data-nav].active')?.removeAttribute('aria-current');
    selectedLink=document.querySelector('#site-nav [data-desk-view="'+(decisions?'decisions':'work')+'"]');
    selectedLink?.setAttribute('aria-current','page');
    const list=element('section'), status=element('small');
    const load=async()=>{
      const selected=day.value;if(!selected)return;
      const current=()=>panel.isConnected&&day.value===selected;
      function render(rows){
        list.replaceChildren();
        const texts=decisions?dayDecisions(rows).flatMap(r=>(r.decisions||[]).filter(item=>!decisionStatus(item).status)):visibleWorkReminders(rows).map(r=>r.summary);
        for(const text of texts)list.append(element('article','desk-system-card',text));
        if(!texts.length)list.append(element('p','',decisions?'当天没有待拍板的事项':'当天没有工作提醒'));
      }
      try{
        const local=await api('/work-reminders?date='+selected);
        if(!current())return;
        render(local.items);status.textContent='本机记录';
        if(!bridge)return;
        const {scope_id}=await request('','GET','/workbench-snapshot/scope');
        const bound=await boundScope();
        if(!scope_id||bound&&scope_id!==bound)throw Error('工作区已切换');
        const remote=await request(scope_id,'GET','/work-reminders?date='+selected);
        if(current()){render(remote.items);status.textContent='已读取网站 · '+(decisions?'请在原对话回复':'查看提醒');}
      }catch{if(current())status.textContent='暂未取得网站记录';}
    };
    day.onchange=load;
    const back=button('返回',()=>{close();selectedLink?.focus();},null,'desk-text-action');
    const header=element('header');header.append(heading,back);
    panel.append(header,day,status,list);host.append(panel);heading.tabIndex=-1;heading.focus();await load();
  }
  let cachedWork=null;
  async function alerts(){
    const day=today(), data=await systemSnapshot(api,day);
    const scope=await boundScope();
    if(!scope)return data;
    if(cachedWork?.day!==day||cachedWork.scope!==scope||Date.now()-cachedWork.time>=900000){
      try{
        const web=await request(scope,'GET','/work-reminders?date='+day);
        cachedWork={scope,day,time:Date.now(),rows:web.items};
      }catch{return data;}
    }
    data.alerts=[...visibleWorkReminders(cachedWork.rows).map(({id,summary,version})=>({id,text:summary,version,kind:'work',date:day})),
      ...data.alerts.filter(r=>r.kind==='todo')];return data;
  }
  globalThis.haoduoyuSystem=async(action,row)=>{
    if(action==='alerts')return alerts();
    if(action==='snapshot')return systemSnapshot(api,today());
    if(action==='work'){await showReminders(false,row.date);return true;}
    if(action==='open'){close();goDate(row.date);return true;}
    if(action==='toggle'||action==='complete'){
      const ok=await setSystemTodo(api,row,action==='complete'||!row.completed);
      if(ok)window.dispatchEvent(new Event('haoduoyu:native-todo-committed'));
      return ok;
    }
    return false;
  };
  const checks=new Map();
  bridge?.addEventListener('message',e=>{
    if(e.data?.kind!=='system-settings')return;
    for(const [name,box] of checks){box.checked=!!e.data[name];box.disabled=false;box.title=e.data.error||'';}
  });
  function preferences(host){
    for(const [name,label] of [['resident','关闭窗口后驻留托盘'],['startup','登录 Windows 时启动'],['alerts','每天北京时间 09:00 后提醒今日工作和待办']]){
      const line=element('label','desk-system-option'),box=element('input');box.type='checkbox';box.disabled=true;
      box.onchange=()=>{box.disabled=true;bridge?.postMessage('haoduoyu:system:'+name+':'+box.checked);};
      line.append(box,document.createTextNode(label));host.append(line);checks.set(name,box);
    }
    bridge?.postMessage('haoduoyu:system:get');
  }
  return {showReminders,preferences,active,close};
}
