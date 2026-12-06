import {renderSafeMarkdown} from './safe-markdown.mjs';

const el = id => document.getElementById(id);
const send = (action, id = selected) => chrome.webview.postMessage({action, id});
let rows = [], selected = '', tab = 'analysis', source = '';

const requestedAudio = new Set();

function render() {
  const query = el('search').value.trim().toLocaleLowerCase();
  const matches = rows.filter(r => [r.title,r.analysis,r.transcript].some(t => t.toLocaleLowerCase().includes(query)));
  const row = matches.find(r => r.id === selected) || matches[0];
  selected = row?.id || '';
  el('list').replaceChildren(...matches.map(r => {
    const button = document.createElement('button');
    button.classList.toggle('failed',r.failed);
    button.setAttribute('aria-current',String(r.id === selected));
    for (const [tag,text] of [['strong',r.title],['small',r.date+' · '+r.duration],['small',r.status]]) {
      const label = document.createElement(tag);
      label.textContent = text;
      button.append(label);
    }
    button.onclick = () => { selected=r.id; el('notice').textContent=''; render(); };
    if (!r.canRetry && !r.setupHint) return button;
    const item = document.createElement('div');
    item.className='needs-setup';
    item.append(button);
    if(r.canRetry){
      const retry=document.createElement('button');
      retry.className='list-retry';
      retry.textContent='重试';
      retry.onclick=()=>send('retry',r.id);
      item.append(retry);
    }
    if(!r.setupHint)return item;
    const setup = document.createElement('a');
    setup.href='#settings';
    setup.textContent='去设置';
    setup.setAttribute('aria-label',r.title+'：去设置');
    setup.onclick=event=>{event.preventDefault();send('settings',r.id);};
    item.append(setup);
    return item;
  }));
  const next = row?.hasAudio ? 'https://audio.recordings.invalid/'+row.id+'/'+encodeURIComponent('音频.mp3') : '';
  if (source !== next) {
    source = next;
    if (next) el('player').src=next;
    else el('player').removeAttribute('src');
    el('player').load();
  }
  el('detail').hidden=!row;
  el('empty').hidden=!!row;
  el('empty').textContent=query?'没有找到匹配的录音。':'还没有录音。点主窗口「开始录音」或挂件麦克风即可开始。';
  if (!row) return;
  el('title').textContent=row.title;
  el('meta').textContent=row.date+' · '+row.duration;
  el('status').textContent=row.status;
  el('status').classList.toggle('failed',row.failed);
  el('drive').hidden=!row.hasFolder;
  el('retry').hidden=!row.canRetry;
  el('player').hidden=!row.hasAudio;
  el('download').hidden=row.hasAudio || !row.hasFolder;
  if (row.archived && row.hasFolder && !row.hasAudio && !requestedAudio.has(row.id)) {
    requestedAudio.add(row.id);
    send('download',row.id);
  }
  el('restore').hidden=!row.archived || !!row[tab];
  el('summary').setAttribute('aria-pressed',String(tab==='analysis'));
  el('full').setAttribute('aria-pressed',String(tab==='transcript'));
  document.querySelector('.tabs').hidden=row.failed || !!row.setupHint;
  if(row.failed)el('body').textContent='这条没整理成功：'+row.status.replace(/^失败 · /,'')+' 可以'+(row.canRetry?'点「重试」再试一次，或':'在保留原音后')+'删除它。';
  else if(row.setupHint)el('body').textContent=row.setupHint;
  else el('body').innerHTML=renderSafeMarkdown(row[tab] || (row.archived?'本机尚未缓存这份文字。':'处理完成后，文字会显示在这里。'));
  el('copy').disabled=!row[tab];
}
let deleteId='',deleteTitle='',noticeTimer,busyDelete=false;
el('delete').onclick=()=>{
  const row=rows.find(r=>r.id===selected);
  if(!row)return;
  deleteId=row.id;
  el('deleteTitle').textContent=deleteTitle=row.title;
  el('deleteError').textContent='';
  el('driveChoice').hidden=!row.hasFolder;
  el('deleteDrive').checked=false;
  el('confirmDelete').showModal();
};
el('cancelDelete').onclick=()=>el('confirmDelete').close();
el('confirmButton').onclick=()=>{
  setDeleting(true);
  el('player').pause();
  el('player').removeAttribute('src');
  el('player').load();
  source='';
  send(el('deleteDrive').checked?'deleteIncludingDrive':'delete',deleteId);
};
function setDeleting(value){
  busyDelete=value;
  for(const id of ['confirmButton','cancelDelete','deleteDrive'])el(id).disabled=value;
  el('confirmButton').textContent=value?'删除中…':'删除录音';
}
el('confirmDelete').oncancel=e=>{if(busyDelete)e.preventDefault();};
el('search').oninput=render;
el('summary').onclick=()=>{tab='analysis';render()};
el('full').onclick=()=>{tab='transcript';render()};
for(const action of ['drive','retry','download','restore','settings','back','record']) el(action).onclick=()=>send(action);
el('copy').onclick=()=>send(tab==='analysis'?'copyAnalysis':'copyTranscript');
chrome.webview.addEventListener('message',({data})=>{
  if(data.deletedId===deleteId){
    setDeleting(false);el('confirmDelete').close();
    el('listNotice').textContent=data.deletionWarning || '✓ 已删除「'+deleteTitle+'」';
    clearTimeout(noticeTimer);if(!data.deletionWarning)noticeTimer=setTimeout(()=>el('listNotice').textContent='',3000);
  }
  if(data.deleteFailed===deleteId){
    setDeleting(false);el('deleteError').textContent=data.notice;return;
  }
  if(data.theme) {
    for(const [name,value] of Object.entries(data.theme))
      if(value && CSS.supports('color',value)) document.documentElement.style.setProperty('--'+name,value);
    if(data.scheme) document.documentElement.style.colorScheme=data.scheme;
  }
  if(data.recording!==undefined){
    el('record').textContent=data.recording?'■ 停止录音'+(data.elapsed?' '+data.elapsed:''):'● 开始录音';
    el('record').disabled=!!data.busy;
  }
  if(data.sidebar!==undefined) el('back').hidden=!!data.sidebar;
  if(data.rows) rows=data.rows;
  if(data.select){el('search').value='';selected=data.select;}
  if(data.notice!==undefined && (!data.forId || data.forId===selected)) el('notice').textContent=data.notice;
  render();
});
send('ready');
