import {beijingDay} from './common.mjs';
import {api} from './client.mjs';
import {desktopTodoDetail,resolveDesktopTodo,rescheduleDesktopTodo} from '../../../desktop-sync/desktop-todo-sync.mjs';
import {openTodoMenu} from '../pages/todo-actions.mjs';
import {todoCount,todoCountNote} from '../core/todo-count.mjs';
import {button,chooseDay,element,glyph,setText,dayName} from './desktop-controls.mjs';
import {toast} from '../ui/toast.mjs';

export function desktopTasks(db, invalidate) {
  const pane = element('aside','desktop-inspector');
  pane.setAttribute('aria-label','事项详情');
  const back=button('返回列表',close,null,'desk-back');
  const heading=element('h2','desk-pane-heading','事项详情'); heading.prepend(glyph('articles'));
  const section=element('div','desk-detail-body');
  const footer=element('footer','desk-detail-footer');
  const empty=element('p','desk-empty','选中一项待办，即可编辑标题和备注。');empty.prepend(glyph('edit',28));
  pane.append(back,heading,section,empty,footer);
  let selected,epoch=0,shown,signature='',doneOpen=false,lastDate,dirty=false;
  const drafts=new Map();
  let currentRows=[];
  const completing=new Set();
  function close(){
    const wasOpen=document.body.classList.contains('desktop-show-detail');
    document.body.classList.remove('desktop-show-detail');
    if(wasOpen && matchMedia('(max-width:1150px)').matches && pane.contains(document.activeElement))
      currentRows.find(row=>row.dataset.id===selected)?.querySelector('.desk-open-task')?.focus();
  }
  function select(row) {
    if(row.classList.contains('is-complete'))doneOpen=true;
    selected=row.dataset.id;document.body.classList.add('desktop-show-detail');invalidate();
  }
  function refresh(){window.dispatchEvent(new Event('haoduoyu:native-todo-committed'));invalidate();}
  function menu(id,target) {
    const row=currentRows.find(row=>row.dataset.id===id);
    if(row)openTodoMenu({id,date:row.dataset.date,anchor:row,target});
  }
  function move(anchor,item) {
    if(!item)return;
    chooseDay(anchor,item.date,async date=>{
      if(item.date===date)return;
      try {
        await rescheduleDesktopTodo(await db(),item,date);
        globalThis.chrome?.webview?.postMessage('haoduoyu:todo-local-change'); refresh();toast('已改到 '+dayName(date));
      } catch {toast('改期未保存，请核对当前版本和常用待办关联。',true);}
    },'','更改待办日期');
  }
  function showDetail(detail,store) {
    const item=detail?.item;
    section.hidden=footer.hidden=!item;empty.hidden=Boolean(item);
    if(!item){signature='';shown=null;return;}
    const next=JSON.stringify([item,detail.status,detail.conflict]);
    if(shown===item.id && (next===signature || dirty))return;
    shown=item.id;signature=next;dirty=false;
    const count=todoCount(item.note);
    const draft=drafts.get(item.id);
    const initial=draft?.base??{...item};
    const baseNote=todoCount(initial.note);
    const title=element('input','desk-edit-title');
    title.setAttribute('aria-label','待办标题');title.maxLength=500;title.value=draft?.text??item.text;
    const noteLabel=element('label','desk-field-label','备注');
    const note=element('textarea','desk-edit-note');note.id='desk-edit-note';noteLabel.htmlFor=note.id;
    note.placeholder='写下备注…';note.maxLength=4000;note.rows=4;note.value=draft?.note??count?.rest??item.note??'';
    const props=element('dl','desk-properties');
    for(const [symbol,name,value] of [['calendar','日期',dayName(item.date)],['chart','计次',count?count.done+' / '+(count.target??'∞'):'无'],
      ['link','来源',item.template_id?'常用待办':'日期待办'],['refresh','同步',detail.status]]){
      const key=element('dt','',name);key.prepend(glyph(symbol,15));props.append(key,element('dd','',value));
    }
    const msg=element('p','desk-detail-message');msg.setAttribute('role','status');
    const apply=button('保存修改',async()=>{
      if(apply.disabled)return;
      const text=title.value.trim(),memo=note.value;
      if(!text){msg.textContent='标题不能为空';title.focus();return;}
      apply.disabled=true;title.readOnly=note.readOnly=true;
      try {
        let version=initial.version;
        if(text!==initial.text){
          const saved=await api('/todos/'+item.id+'/text',{method:'PATCH',body:{text,version}});
          version=saved.version; initial.text=saved.text;initial.version=version;
        }
        const formatted=baseNote?todoCountNote(baseNote.done,baseNote.target,memo):memo;
        if(formatted!==(initial.note??''))await api('/todos/'+item.id+'/note',{method:'PATCH',body:{note:formatted,version}});
        drafts.delete(item.id);if(shown===item.id){dirty=false;signature='';}
        refresh();toast('修改已保存到本机');
      }catch(error){
        msg.textContent=error.message||'未保存，输入仍在此处。';
        if(error.status===409){
          const latest=await api('/todos/'+item.id).catch(()=>null);
          if(latest&&!latest.deleted_at){
            msg.textContent+=' 当前标题：'+latest.text+'　当前备注：'+(latest.note||'无');
            msg.append(button('重新读取当前版本',()=>{
              drafts.delete(item.id);dirty=false;signature='';invalidate();
            },null,'desk-text-action'));
          }
        }
      }finally{apply.disabled=false;title.readOnly=note.readOnly=false;}
    },null,'desk-primary');
    const remember=()=>{
      dirty=true;drafts.set(item.id,{base:initial,text:title.value,note:note.value});apply.hidden=false;
    };
    // Keep an independent optimistic-lock baseline while notifications repaint the list.
    title.oninput=note.oninput=remember;apply.hidden=!draft;dirty=Boolean(draft);
    title.onkeydown=e=>{if(e.key==='Enter'&&!e.isComposing&&e.keyCode!==229){e.preventDefault();if(!apply.hidden)apply.click();}};
    note.onkeydown=e=>{if(e.ctrlKey&&e.key==='Enter'&&!e.isComposing&&!apply.hidden)apply.click();};
    section.replaceChildren(title,props,noteLabel,note,apply,msg);
    footer.replaceChildren(button('更多操作',e=>menu(item.id,e.currentTarget),'menu','desk-more'));
    footer.firstChild.append('更多');
    const choice=detail.conflict,remote=choice?.remote??choice?.responseCurrent;
    if(remote && choice.local){
      const versions=element('section','desk-conflict');
      versions.append(element('strong','','版本冲突'),element('p','','本机 · '+choice.local.text),
        element('p','','网站 · '+(remote.deleted_at?'已删除':remote.text)+'（版本 '+remote.version+'）'));
      if(choice.decision)versions.append(element('small','','选择已保存在本机，等待核对完整网站记录。'));
      const options=[['website','采用网站版本'],['copy','采用网站版本，另存本机待办']];
      if(choice.reason==='text-version' && !remote.deleted_at)options.unshift(['mine','采用本机文字，保留网站备注与状态']);
      for(const [value,label] of options)versions.append(button(label,async()=>{
        try {await resolveDesktopTodo(store,choice,value);refresh();globalThis.chrome?.webview?.postMessage('haoduoyu:todo-local-change');}
        catch{toast('版本已变化，请刷新后再处理。',true);}
      },null,'desk-text-action'));
      section.append(versions);
    }
  }
  function decorate(row, detail) {
    const label=row.querySelector('label.daily-todo-text');
    if(label){
      const check=row.querySelector('[data-todo-id]');
      check.setAttribute('aria-label',(check.checked?'重新打开：':'标记完成：')+label.textContent);
      const open=button(label.textContent,()=>select(row),null,'daily-todo-text desk-open-task');
      open.title=label.textContent;label.replaceWith(open);
      const toggle=button('切换完成状态',()=>row.querySelector('[data-todo-id]').click(),'check','desk-hover-action');
      const calendar=button('改日期',e=>move(e.currentTarget,row.deskDetail?.item),'calendar','desk-hover-action');
      row.querySelector('.todo-row-menu').before(toggle,calendar);
    }
    row.deskDetail=detail;
    row.classList.toggle('desk-finishing',completing.has(row.dataset.id));
    row.classList.toggle('desktop-selected',row.dataset.id===selected);
    let status=row.querySelector('.desktop-row-status');
    const symbol={'本机已存 · 待传':'refresh','同步失败 · 等待重试':'info','冲突':'info'}[detail.status];
    if(!symbol){status?.remove();return;}
    if(status?.title===detail.status)return;
    if(!status){status=element('span','desktop-row-status');row.querySelector('.daily-todo-main').append(status);}
    status.replaceChildren(glyph(symbol,13));status.title=detail.status;status.setAttribute('aria-label',detail.status);status.setAttribute('role','img');
  }
  async function update(main) {
    const tick=++epoch,items=main.querySelector('#todo-items');
    if(!items || items.closest('[hidden]')) {
      close();pane.remove();main.classList.remove('desktop-split');currentRows=[];return;
    }
    const date=main.querySelector('#daily-todos').dataset.date;
    if(lastDate!==date){doneOpen=false;lastDate=date;close();}
    main.classList.add('desktop-split');if(pane.parentNode!==main)main.append(pane);
    const rows=currentRows=[...items.querySelectorAll('.daily-todo-row[data-id]')];
    if(!rows.some(r=>r.dataset.id===selected))selected=rows.find(r=>!r.classList.contains('is-complete'))?.dataset.id??rows[0]?.dataset.id;
    const store=await db();const details=await Promise.all(rows.map(row=>desktopTodoDetail(store,row.dataset.id)));
    if(tick!==epoch || !main.contains(items))return;
    rows.forEach((row,i)=>decorate(row,details[i]));
    const done=rows.filter(row=>row.classList.contains('is-complete'));
    let disclosure=items.querySelector('.desk-done-group');
    if(!disclosure && done.length){
      disclosure=element('li','desk-done-group');
      const group=button('',()=>{doneOpen=!doneOpen;invalidate();},null,'desk-done-toggle');
      group.removeAttribute('aria-label');disclosure.append(group);items.append(disclosure);
    }
    if(disclosure){
      disclosure.hidden=!done.length;
      disclosure.firstChild.setAttribute('aria-expanded',String(doneOpen));
      setText(disclosure.firstChild,(doneOpen?'⌄':'›')+'　已完成 ('+done.length+')');
    }
    items.classList.toggle('desk-expanded',doneOpen);
    const composer=main.querySelector('#todo-text');if(composer)composer.placeholder='添加待办';
    let heading=main.querySelector('.desk-list-heading');
    if(!heading){heading=element('header','desk-list-heading');heading.append(element('h1','','今日待办'),element('small'));main.querySelector('#todo-main').prepend(heading);}
    setText(heading.firstChild,date===beijingDay(Date.now())?'今日待办':'当日待办');
    setText(heading.lastChild,(rows.length-done.length)+' 项待完成');
    let blank=main.querySelector('.desk-task-empty');
    if(!blank){blank=element('p','desk-task-empty desk-empty','这一天还没有待办 · 按 N 添加');blank.prepend(glyph('check',28));items.after(blank);}
    blank.hidden=Boolean(rows.length)||Boolean(main.querySelector('#todo-feedback')?.textContent.trim());
    showDetail(details[rows.findIndex(row=>row.dataset.id===selected)],store);
  }
  document.addEventListener('change',e=>{
    const input=e.target;
    if(!input.matches?.('#todo-items [data-todo-id]') || !input.checked || matchMedia('(prefers-reduced-motion:reduce)').matches)return;
    const id=input.dataset.todoId;
    completing.add(id);
    setTimeout(()=>{completing.delete(id);invalidate();},200);
  },true);
  document.addEventListener('contextmenu',e=>{
    const row=e.target.closest?.('#todo-items .daily-todo-row');
    if(row){e.preventDefault();selected=row.dataset.id;invalidate();menu(selected,row.querySelector('.todo-row-menu'));}
  });
  return {update,select,close};
}
