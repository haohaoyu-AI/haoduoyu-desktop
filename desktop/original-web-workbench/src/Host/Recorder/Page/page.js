import {catalog,libraryRows} from './catalog.mjs';
let local = [], cloud = [], bridge = false;
const removedDesktop = new Set();
import {renderSafeMarkdown} from './safe-markdown.mjs';

const el = id => document.getElementById(id);
const send = (action, id = selected) => chrome.webview.postMessage({action, id});
let managementId = '';
let rows = [], selected = '', tab = 'analysis', source = '';
let filter = '', chosen = 'diary', yesterday = false, target = null;
const filters = document.querySelectorAll('[data-filter]');
for (const button of filters) button.onclick = () => {
  filter = filter === button.dataset.filter ? '' : button.dataset.filter;
  managementId = '';
  render();
};
const MODES = {note: '随手记', diary: '日记', long: '长录音'};
const ICONS = {
  note: '<rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5.5 11a6.5 6.5 0 0 0 13 0M12 17.5V21"/>',
  diary: '<path d="M6 3.5h10.5A1.5 1.5 0 0 1 18 5v15.5H7.5A1.5 1.5 0 0 1 6 19z"/><path d="M6 17h12M9.5 7.5h5M9.5 11h5"/>',
  long: '<rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8.5 20h7M12 16v4M7 8.5h6M7 11.5h4"/>',
  ok: '<path d="M5 12.5l4.5 4.5L19 7.5"/>',
  wait: '<circle cx="12" cy="12" r="8.5"/><path d="M12 7.5V12l3 2"/>',
};
function icon(name, size) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  for (const [key, value] of Object.entries({width: size, height: size, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor',
    'stroke-width': '2.3', 'stroke-linecap': 'round', 'stroke-linejoin': 'round', 'aria-hidden': 'true'})) svg.setAttribute(key, value);
  svg.innerHTML = ICONS[name];
  return svg;
}
function chip(mode, node = document.createElement('span')) {
  node.className = 'chip ' + mode;
  node.replaceChildren(icon(mode, 13), MODES[mode]);
  node.hidden = false;
  return node;
}

const requestedAudio = new Set();

function render() {
  const query = el('search').value.trim().toLocaleLowerCase();
  for (const button of filters) button.setAttribute('aria-pressed', String(filter === button.dataset.filter));
  const {items, recovery} = libraryRows(rows,filter,query);
  // An explicit host request may reopen a single older job for repair or readback.
  const requested = rows.find(item => item.id === managementId);
  if (requested && !query && !filter && !items.includes(requested) && !recovery.includes(requested)) recovery.push(requested);
  const open = el('recovery')?.open || recovery.some(item => item.id === managementId);
  const row = items.find(r => r.id === selected) || (open && recovery.find(r => r.id === selected)) || items[0] || (open && recovery[0]) || null;
  selected = row?.id || '';
  const card = r => {
    const button = document.createElement('button');
    button.dataset.recordingId = r.id;
    button.classList.toggle('failed',r.failed);
    button.setAttribute('aria-current',String(r.id === selected));
    for (const [tag,text] of [['strong',r.title],['small',r.date+' · '+r.duration],['small',r.listStatus || r.status]]) {
      const label = document.createElement(tag);
      label.textContent = text;
      if (tag === 'strong' && MODES[r.mode]) {
        const top = document.createElement('div');
        top.className = 'item-top';
        top.append(chip(r.mode), label);
        button.append(top);
      } else button.append(label);
    }
    button.onclick = () => { selected=r.id; el('notice').textContent=''; render(); };
    if (!r.canRetry && !r.setupHint && !r.needsFolder) return button;
    const item = document.createElement('div');
    item.className='needs-setup';
    item.append(button);
    if(r.canRetry){
      const retry=document.createElement('button');
      retry.className='list-retry';
      retry.textContent=r.needsStart?'转成文字':'重试';
      retry.onclick=()=>send('retry',r.id);
      item.append(retry);
    }
    if(!r.setupHint && !r.needsFolder)return item;
    const setup = document.createElement('a');
    setup.href='#settings';
    setup.textContent=r.needsFolder?'选保存文件夹':'去设置';
    setup.setAttribute('aria-label',r.title+'：'+setup.textContent);
    setup.onclick=event=>{event.preventDefault();send('settings',r.id);};
    item.append(setup);
    return item;
  };
  el('list').replaceChildren(...items.map(card));
  if (recovery.length) {
    const details = document.createElement('details'), summary = document.createElement('summary');
    details.id = 'recovery';
    details.open = !!open;
    summary.textContent = '录音管理 · ' + recovery.length;
    details.append(summary, ...recovery.map(card));
    details.ontoggle = () => {
      if (!details.open && details.isConnected && recovery.some(item => item.id === selected)) {
        managementId = selected = '';
        render();
      }
    };
    el('list').append(details);
  }
  const next = row?.hasAudio ? 'https://audio.recordings.invalid/'+row.id+'/'+encodeURIComponent('音频.mp3') : '';
  if (source !== next) {
    source = next;
    if (next) el('player').src=next;
    else el('player').removeAttribute('src');
    el('player').load();
  }
  el('detail').hidden=!row;
  el('empty').hidden=!!row;
  el('empty').textContent=query || filter?'没有找到匹配的录音。':recovery.length?'展开录音管理可处理未完成的录音。':'还没有录音。';
  if (!row) return;
  el('remote').hidden=!row.remote;
  el('remote').onclick=()=>send('remote',row.remote);
  el('delete').hidden=!!row.siteOnly;
  el('classify').hidden=row.siteOnly || !row.unclassified;
  el('title').textContent=row.title;
  el('meta').textContent=row.date+' · '+row.duration;
  if (MODES[row.mode]) chip(row.mode, el('modeChip')); else el('modeChip').hidden = true;
  el('places').replaceChildren(...(row.places || []).map(place => {
    const tag = document.createElement('span');
    tag.className = 'place ' + (place.done ? 'ok' : 'wait');
    tag.append(icon(place.done ? 'ok' : 'wait', 13), place.text);
    return tag;
  }));
  el('status').textContent=row.status;
  el('status').classList.toggle('failed',row.failed);
  el('drive').hidden=!row.hasFolder;
  el('retry').hidden=!row.canRetry;
  el('retry').textContent=row.needsStart?'转成文字':'重试';
  el('player').hidden=!row.hasAudio;
  el('download').hidden=row.hasAudio || !row.hasFolder;
  if (row.archived && row.hasFolder && !row.hasAudio && !requestedAudio.has(row.id)) {
    requestedAudio.add(row.id);
    send('download',row.id);
  }
  el('restore').hidden=!row.archived || !!row[tab];
  el('summary').setAttribute('aria-pressed',String(tab==='analysis'));
  el('full').setAttribute('aria-pressed',String(tab==='transcript'));
  document.querySelector('.tabs').hidden=row.siteOnly || row.unclassified || row.failed || row.needsStart || !!row.setupHint;
  if(row.siteOnly)el('body').textContent=row.analysis || '打开详情查看原声和整理进度。';
  else if(row.unclassified)el('body').textContent='原音已存本机，可以先回听，再选择分类。';
  else if(row.failed)el('body').textContent='这条没整理成功：'+row.status.replace(/^失败 · /,'')+' 可以'+(row.canRetry?'点「重试」再试一次，或':'在保留原音后')+'删除它。';
  else if(row.needsStart)el('body').textContent='这条是更新前录的，还没转成文字。点「转成文字」只整理这一条，会用网站上的 API 额度。';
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
  el('deleteLibrary').hidden=!row.inLibrary;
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
// Keep an explicitly opened legacy recording while searching. Clearing the query restores the player.
el('search').oninput=render;
el('summary').onclick=()=>{tab='analysis';render()};
el('full').onclick=()=>{tab='transcript';render()};
for(const action of ['drive','retry','download','restore','history','back']) el(action).onclick=()=>send(action);
el('classify').onclick=()=>openModes(rows.find(r=>r.id===selected));
function dayLabel(offset) {
  const day = new Date(target.date.slice(0,10)+'T00:00:00+08:00');
  return new Intl.DateTimeFormat('zh-CN', {timeZone: 'Asia/Shanghai', month: 'numeric', day: 'numeric'}).format(day.getTime()+offset*86400000);
}
function paintModes() {
  for (const card of document.querySelectorAll('.mode-card')) card.setAttribute('aria-checked', String(card.dataset.mode === chosen));
  el('diaryExtra').hidden = chosen !== 'diary';
  el('longExtra').hidden = chosen !== 'long';
  el('dayToday').textContent = '录音当天 ' + dayLabel(0);
  el('dayYesterday').textContent = '前一天 ' + dayLabel(-1);
  el('dayToday').setAttribute('aria-pressed', String(!yesterday));
  el('dayYesterday').setAttribute('aria-pressed', String(yesterday));
}
function openModes(row) {
  if(!row?.unclassified || el('confirmDelete').open)return;
  target=row;
  for(const card of document.querySelectorAll('.mode-card')){
    card.disabled=(card.dataset.mode==='diary' && row.seconds>1800);
  }
  chosen=row.preferredMode;
  if(!['diary','long'].includes(chosen) || document.querySelector('.mode-card[data-mode='+chosen+']').disabled)
    chosen=row.seconds>1800?'long':'diary';
  yesterday = false;
  el('longTitle').value = '';
  paintModes();
  el('modes').showModal();
  document.querySelector('.mode-card[aria-checked=true]').focus();
}
for (const card of document.querySelectorAll('.mode-card')) card.onclick = () => {
  chosen = card.dataset.mode;
  paintModes();
};
el('dayToday').onclick = () => { yesterday = false; paintModes(); };
el('dayYesterday').onclick = () => { yesterday = true; paintModes(); };
el('closeModes').onclick = el('cancelModes').onclick = () => el('modes').close();
el('saveModes').onclick = () => {
  chrome.webview.postMessage({action: 'classify', id: target.id, mode: chosen, yesterday: chosen === 'diary' && yesterday,
    title: chosen === 'long' ? el('longTitle').value.trim() : ''});
  el('modes').close();
};
el('copy').onclick=()=>send(tab==='analysis'?'copyAnalysis':'copyTranscript');
chrome.webview.addEventListener('message',({data})=>{
  if(data.deletedId){
    local=local.filter(row=>row.id!==data.deletedId);
    if(data.deletedSiteId)removedDesktop.add(data.deletedSiteId.toLowerCase());
  }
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
  if(typeof data.storageNotice==='string'){
    el('storageNotice').textContent=data.storageNotice;
    el('storageNotice').hidden=!data.storageNotice;
  }
  if(data.cloud){
    cloud=data.cloud;
    bridge=true;
    el('catalogNotice').textContent=data.partial?'这里只显示部分录音。查找更早的记录，请点下方「最近删除与管理」。':'';
  }
  if(data.catalogNotice)el('catalogNotice').textContent=data.catalogNotice;
  if(data.history!==undefined || bridge)el('history').hidden=!bridge && !data.history;
  if(data.rows)local=data.rows;
  if(data.deletedId || data.rows || data.cloud){
    // The website may still return its cached snapshot while the desktop deletion is queued.
    cloud=cloud.filter(row=>row?.source!=='desktop' || !removedDesktop.has(String(row.id).toLowerCase()));
    rows=catalog(local,cloud);
  }
  if(data.select){filter='';el('search').value='';selected=managementId=data.select;}
  if(data.notice!==undefined && (!data.forId || data.forId===selected)) el('notice').textContent=data.notice;
  render();
  if(data.classify)openModes(rows.find(r=>r.id===data.classify));
  if(data.back)goBack();
});
// 返回：有打开的小窗先收小窗，没有才关上录音库。
function goBack() {
  const open = document.querySelector('dialog[open]');
  if (!open) send('back');
  else if (open !== el('confirmDelete') || !busyDelete) open.close();
}
addEventListener('keydown', event => {
  if (event.defaultPrevented || event.isComposing || event.keyCode === 229 || event.repeat) return;
  if (event.key === 'BrowserBack' || (event.key === 'ArrowLeft' && event.altKey && !event.ctrlKey && !event.shiftKey)) {
    event.preventDefault();
    goBack();
    return;
  }
  // Esc 先归小窗、搜索框里的字和播放器，都用不上时才关上录音库。
  if (event.key !== 'Escape' || document.querySelector('dialog[open]')) return;
  const target = event.target;
  if (target === el('search') && target.value) return;
  if (target === el('player')) { target.blur(); return; }
  goBack();
});
send('ready');
