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
    if (!r.failed) return button;
    const group=document.createElement('div');
    group.className='failed-row';
    group.append(button);
    const action=(title,click)=>{
      const control=document.createElement('button');
      control.className='row-action';control.textContent=title;
      control.onclick=()=>{selected=r.id;render();click();};
      group.append(control);
    };
    if(r.canRetry)action('重试',()=>send('retry',r.id));
    action('删除',()=>el('delete').click());
    return group;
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
  el('drive').disabled=!row.hasFolder;
  el('retry').hidden=!row.canRetry || ['上传中','转写中','正在保存整理结果'].includes(row.status);
  el('player').hidden=!row.hasAudio;
  el('download').hidden=row.hasAudio || !row.hasFolder;
  if (row.archived && row.hasFolder && !row.hasAudio && !requestedAudio.has(row.id)) {
    requestedAudio.add(row.id);
    send('download',row.id);
  }
  el('restore').hidden=!row.archived || !!row[tab];
  el('summary').setAttribute('aria-pressed',String(tab==='analysis'));
  el('full').setAttribute('aria-pressed',String(tab==='transcript'));
  el('body').innerHTML=renderSafeMarkdown(row[tab] || (row.archived?'本机尚未缓存这份文字。':'处理完成后，文字会显示在这里。'));
  el('copy').disabled=!row[tab];
}
let deleteId='';
el('delete').onclick=()=>{
  const row=rows.find(r=>r.id===selected);
  if(!row)return;
  deleteId=row.id;
  el('deleteTitle').textContent=row.title;
  el('driveChoice').hidden=!row.hasFolder;
  el('deleteDrive').checked=false;
  el('confirmDelete').showModal();
};
el('cancelDelete').onclick=()=>el('confirmDelete').close();
el('confirmButton').onclick=()=>{
  el('confirmDelete').close();
  el('player').pause();
  el('player').removeAttribute('src');
  el('player').load();
  source='';
  send(el('deleteDrive').checked?'deleteIncludingDrive':'delete',deleteId);
};
el('search').oninput=render;
el('summary').onclick=()=>{tab='analysis';render()};
el('full').onclick=()=>{tab='transcript';render()};
for(const action of ['drive','retry','download','restore','settings','back']) el(action).onclick=()=>send(action);
el('copy').onclick=()=>send(tab==='analysis'?'copyAnalysis':'copyTranscript');
chrome.webview.addEventListener('message',({data})=>{
  if(data.theme) {
    for(const [name,value] of Object.entries(data.theme))
      if(value && CSS.supports('color',value)) document.documentElement.style.setProperty('--'+name,value);
    if(data.scheme) document.documentElement.style.colorScheme=data.scheme;
  }
  if(data.rows) rows=data.rows;
  if(data.select){el('search').value='';selected=data.select;}
  if(data.notice!==undefined && (!data.forId || data.forId===selected)) el('notice').textContent=data.notice;
  render();
});
send('ready');
