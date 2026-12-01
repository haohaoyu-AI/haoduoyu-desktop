import {installWriteback} from './workspace-writeback.mjs';
import {api} from './client.mjs';
import {LOCAL_DATABASE_NAME,LOCAL_SCOPE} from './common.mjs';
import {openOfflineDB} from '../offline/db.mjs';
import {desktopTodoDetail,resolveDesktopTodo} from '../../../desktop-sync/desktop-todo-sync.mjs';

const modules=[['todos','每日待办'],['notes','碎碎念'],['ideas','想法池'],['ai-reports','AI 日报'],['review','内容复盘'],['settings','设置']];
function el(tag,text,cls) {
  const node=document.createElement(tag);
  if(text) node.textContent=text;
  if(cls) node.className=cls;
  return node;
}
function button(label,action) {
  const node=el('button',label); node.type='button'; node.onclick=action; return node;
}
export function installDesktopWorkspace() {
  document.documentElement.classList.add('desktop-workspace');
  let database,selected=null,generation=0,focusBack, scheduled=false;
  const db=()=>database??=openOfflineDB({name:LOCAL_DATABASE_NAME});
  const transfer=installWriteback(async()=>{
    const store=await db();
    return store.transaction(['meta'],'readonly',async tx=>(await tx.get('meta',JSON.stringify([LOCAL_SCOPE,'desktop-auto-todos-v1','binding'])))?.value.scope);
  },db);
  const pane=el('aside',null,'desktop-inspector');
  pane.setAttribute('aria-label','事项详情');
  const openCommand=button('搜索命令  Ctrl K',()=>showCommands());
  openCommand.className='desktop-command-trigger';
  const sync=button('与网站核对',transfer); sync.className='desktop-command-trigger';
  const dialog=el('dialog',null,'desktop-commands');
  dialog.setAttribute('aria-label','命令面板');
  const query=el('input'); query.placeholder='搜索命令或跳转到模块'; query.setAttribute('aria-label','搜索命令');
  const list=el('div');
  dialog.append(el('h2','命令面板'),query,list);
  document.body.append(dialog);
  dialog.addEventListener('close',()=>focusBack?.focus());
  const wake=()=>globalThis.chrome?.webview?.postMessage('haoduoyu:todo-local-change');
  const refresh=()=>window.dispatchEvent(new Event('haoduoyu:native-todo-committed'));
  globalThis.haoduoyuCapture=async({kind,text,id,date})=>{
    if(kind==='todo') await api('/todos',{method:'POST',body:{id,date,text}});
    else if(kind==='note') await api('/note-entries/'+id,{method:'PUT',headers:{'X-Note-Labels-Version':'3'},
      body:{version:0,save_id:id,category:'life',date,text,labels:['生活']}});
    else return false;
    refresh(); if(kind==='note') document.querySelector('[data-nav="notes"]')?.click();
    return true;
  };
  function commands() {
    return [...modules.map(([id,name])=>['打开'+name,()=>document.querySelector('[data-nav="'+id+'"]')?.click()]),
      ['与网站核对并写回',transfer],
      ['快速记录',()=>globalThis.chrome?.webview?.postMessage('haoduoyu:quick-capture')],
      ['快捷键帮助',()=>showCommands(true)],
      ...Array.from(document.querySelectorAll('.daily-todo-row'),row=>[row.querySelector('.daily-todo-text')?.textContent,()=>selectRow(row)])];
  }
  function renderCommands() {
    list.replaceChildren();
    for(const [name,run] of commands().filter(([name])=>name?.includes(query.value.trim()))) {
      list.append(button(name,()=>{dialog.close();run();}));
    }
    if(!list.childElementCount)list.append(el('p','没有匹配的命令，试试输入模块名。'));
  }
  function showCommands(help=false) {
    if(!dialog.open){focusBack=document.activeElement;dialog.showModal();}
    query.hidden=help; query.value='';
    if(help) {
      list.replaceChildren(el('p','Ctrl+K　搜索命令与当前待办'),el('p','方向键　移动选择　·　Enter　执行　·　Esc　返回'),
        el('p','Ctrl+Alt+Space　快速记录（可在记录窗更换）'),button('返回命令',()=>showCommands()));
      list.lastChild.focus();
    } else {renderCommands();query.focus();}
  }
  query.oninput=renderCommands;
  dialog.onkeydown=e=>{
    if(e.isComposing)return;
    const choices=[...list.querySelectorAll('button')],i=choices.indexOf(document.activeElement);
    if(['ArrowUp','ArrowDown'].includes(e.key)&&choices.length) {
      e.preventDefault();choices[(i+(e.key==='ArrowDown'?1:-1)+choices.length)%choices.length].focus();
    } else if(e.key==='Enter' && document.activeElement===query) {e.preventDefault();choices[0]?.click();}
  };
  document.addEventListener('keydown',e=>{
    if(e.ctrlKey && !e.altKey && !e.isComposing && e.key.toLowerCase()==='k') {e.preventDefault();showCommands();}
    if(e.key==='Escape' && !dialog.open) closePane();
  });
  function closePane(){document.body.classList.remove('desktop-show-detail');}
  function selectRow(row) {
    selected=row.dataset.id;document.body.classList.add('desktop-show-detail');schedule();
  }
  document.addEventListener('click',e=>{
    const row=e.target.closest?.('.daily-todo-row');if(row&&!e.target.closest('button,label,input,textarea'))selectRow(row);
  });
  document.addEventListener('contextmenu',e=>{
    const row=e.target.closest?.('.daily-todo-row');
    if(row){e.preventDefault();selectRow(row);row.querySelector('[data-action="todo-menu"]')?.click();}
  });
  function schedule(){if(!scheduled){scheduled=true;requestAnimationFrame(()=>{scheduled=false;void update().catch(()=>pane.replaceChildren(el('p','暂时无法读取本机详情。')));});}}
  async function update() {
    const epoch=++generation;
    const main=document.querySelector('main#main');
    if(!main || !document.querySelector('.shell'))return;
    const header=document.querySelector('#page-header');
    if(header && !header.contains(openCommand))header.append(sync,openCommand);
    const rows=[...main.querySelectorAll('.daily-todo-row')];
    if(!main.querySelector('#todo-form')&&!rows.length){pane.remove();closePane();main.classList.remove('desktop-split');return;}
    main.classList.add('desktop-split'); if(pane.parentNode!==main) main.append(pane);
    if(!rows.some(r=>r.dataset.id===selected)) selected=rows[0]?.dataset.id;
    const store=await db();
    const details=await Promise.all(rows.map(r=>desktopTodoDetail(store,r.dataset.id)));
    if(epoch!==generation)return;
    rows.forEach((r,i)=>{
      r.classList.toggle('desktop-selected',r.dataset.id===selected);
      if(!r.querySelector('.desktop-details-button')){
        const show=button('详情',()=>selectRow(r));show.className='desktop-details-button';
        r.querySelector('.daily-todo-main')?.append(show);
      }
      let status=r.querySelector('.desktop-row-status');
      if(!status){status=el('small',null,'desktop-row-status');r.querySelector('.daily-todo-main')?.append(status);}
      status.dataset.state=details[i].status;
      if(status.textContent!==details[i].status)status.textContent=details[i].status;
    });
    const detail=details[rows.findIndex(r=>r.dataset.id===selected)];
    pane.replaceChildren(button('返回列表',closePane),el('h2','事项详情'));
    if(!detail?.item){pane.append(el('p','今天留点空白。添加第一条待办后，可以在这里查看详情。'));return;}
    const activeRow=rows.find(r=>r.dataset.id===selected);
    pane.append(el('small',detail.item.date),el('h3',detail.item.text),el('p',detail.status,'desktop-inspector-state'),
      el('h4','备注'),el('p',detail.item.note||'暂无备注'),
      button(detail.item.completed?'重新打开待办':'标记完成',()=>activeRow?.querySelector('[data-todo-id]')?.click()),
      button('更多操作',()=>activeRow?.querySelector('[data-action="todo-menu"]')?.click()));
    if(detail.conflict?.remote && detail.conflict.local) {
      const choice=detail.conflict;
      pane.append(el('p','本机：'+(choice.local?.text??'已删除')),el('p','网站：'+(choice.remote?.deleted_at?'已删除':choice.remote?.text??'尚未取得')),
        ...[false,true].map(copy=>button(copy?'采用网站版本，另存本机待办':'采用网站版本',async()=>{
          try{await resolveDesktopTodo(store,choice,copy);wake();refresh();schedule();}
          catch{pane.append(el('p','版本已变化，请刷新后再处理。'));}
        })));
    }
  }
  new MutationObserver(records=>{
    if(records.some(r=>!pane.contains(r.target)&&!dialog.contains(r.target)&&!r.target.closest?.('.desktop-row-status'))) schedule();
  }).observe(document.querySelector('#app'),{childList:true,subtree:true});
  window.addEventListener('haoduoyu:desktop-status',schedule);
  schedule();
}
