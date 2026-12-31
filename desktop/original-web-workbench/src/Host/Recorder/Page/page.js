import {historyView} from './history.mjs';
import {catalog,labelNames,libraryRows} from './catalog.mjs';
let local = [], cloud = [], bridge = false;
const removedDesktop = new Set();
import {renderSafeMarkdown} from './safe-markdown.mjs';

const el = id => document.getElementById(id);
const send = (action, id = selected) => chrome.webview.postMessage({action, id});
let managementId = '';
let rows = [], selected = '', tab = 'analysis', source = '';
let filter = '', chosen = 'diary', yesterday = false, target = null;
// 来源、标签筛选；网站说的几样（旧版网站不说，就都不显示）：标签读没读出来、常用标签、能不能导入、导入进度。
let from = '', label = '';
const site = {labels: 'none', choices: [], canImport: false, transfers: null};
let labelEdit = '', labelBusy = false, labelFocus = false, labelTimer = 0, transferTimer = 0;
// labelDraft：输入框里正在存的那几个字（存上了才清，没存上原样留着）；labelDone：点「完成」时顺手存的，存上了才收起编辑。
let labelDraft = '', labelDone = false;
const archive = historyView(el, render);
let beforeHistory = '';
function leaveHistory() {
  archive.close();
  selected = beforeHistory;
  filter = '';
}
const filters = document.querySelectorAll('[data-filter]');
for (const button of filters) button.onclick = () => {
  const next = filter === button.dataset.filter ? '' : button.dataset.filter;
  if (filter === 'history') leaveHistory();
  filter = next;
  managementId = '';
  if (filter === 'history') {
    beforeHistory = selected;
    selected = '';
    archive.open();
    return;
  }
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

function tag(name, node = 'span') {
  const one = document.createElement(node);
  one.className = 'tag';
  one.textContent = name;
  if (node === 'button') one.type = 'button';
  return one;
}
/** 没有进行中的工作时只保留导入。选「导入」来源后仍能查看本机导入记录。 */
function paintImport() {
  const now = site.transfers, badge = el('transferBadge'), button = el('transfers');
  const active = !!(now?.attention || now?.sending || now?.processing);
  const history = !active && from === 'import' && filter !== 'history' && site.labels !== 'none' && now?.sent > 0;
  el('import').hidden = !site.canImport;
  button.hidden = !site.canImport || !(active || history);
  const title = history ? '导入记录' : '导入进度';
  button.firstChild.nodeValue = title;
  button.title = history ? '查看本机导入记录' : '看导入的文件传到哪了';
  const text = !now ? '' : now.attention ? String(now.attention) : now.sending ? (now.percent ? now.percent + '%' : String(now.sending)) :
    now.processing ? '处理中' : '';
  badge.textContent = text;
  badge.hidden = !text;
  badge.classList.toggle('bad', !!now?.attention);
  button.setAttribute('aria-label', now?.attention ? '导入进度，' + now.attention + ' 个文件需要处理'
    : now?.sending ? '导入进度，正在上传 ' + now.sending + ' 个文件' :
    now?.processing ? '导入进度，正在处理 ' + now.processing + ' 个文件' : title);
  clearTimeout(transferTimer);
  if (site.canImport && active) transferTimer = setTimeout(() => send('transferStatus', ''), 5000);
}
/** 列表上面那排：来源里的「导入」只有新版网站才有；标签一排，点一下只看贴了它的。 */
function paintFilters() {
  const known = site.labels !== 'none';
  el('origin').querySelector('[value=import]').hidden = !known;
  if (from === 'import' && !known) from = '';
  el('origin').value = from;
  const names = site.labels === 'ready' ? labelNames(rows) : [];
  if (label && !names.includes(label)) label = '';
  el('labelFilter').hidden = !names.length;
  el('labelFilter').replaceChildren(...(names.length ? ['', ...names] : []).map(name => {
    const one = tag(name || '全部标签', 'button');
    one.setAttribute('aria-pressed', String(label === name));
    one.onclick = () => { label = label === name ? '' : name; managementId = ''; render(); };
    return one;
  }));
  el('labelNotice').hidden = site.labels !== 'failed';
}
/** 详情里的标签：直接看得到「添加标签 / 改标签」。保存交给网站那一条（先读最新的再改），这里只在它确认以后才改显示。
 *  正在改的时候，输入框和「加上」是同一个不换：别的消息让页面重画，光标、草稿、输入法里还没选定的字都留着。 */
function paintLabels(row) {
  const box = el('labels'), own = row?.labels || [], can = !!row?.remote && row.canLabel && site.labels === 'ready';
  if (!can && labelEdit === row?.id) labelEdit = '';
  const editing = can && labelEdit === row.id;
  box.hidden = !row || !own.length && !can;
  if (box.hidden) { box.replaceChildren(); delete box.dataset.row; return; }
  const change = (edit, typed = '') => {
    if (labelBusy) return false;
    if (edit.add && !own.includes(edit.add) && own.length >= 6) { el('notice').textContent = '一条录音最多 6 个标签。'; return false; }
    if (edit.add && own.includes(edit.add)) return false;
    labelBusy = true;
    labelFocus = editing;
    labelDraft = typed;
    el('notice').textContent = '';
    clearTimeout(labelTimer);
    labelTimer = setTimeout(() => {
      if (!labelBusy) return;
      labelBusy = labelDone = false;
      labelDraft = '';
      el('notice').textContent = '标签没存上，请再试一次。';
      render();
    }, 20000);
    chrome.webview.postMessage({action: 'label', id: row.remote, ...edit});
    render();
    return true;
  };
  const nodes = (editing ? [...new Set([...own, ...site.choices])] : own).map(name => {
    if (!editing) return tag(name);
    const one = tag(name, 'button');
    one.setAttribute('aria-pressed', String(own.includes(name)));
    one.disabled = labelBusy;
    one.onclick = () => change(own.includes(name) ? {remove: name} : {add: name});
    return one;
  });
  if (can) {
    const toggle = document.createElement('button');
    toggle.id = 'labelEdit';
    toggle.type = 'button';
    toggle.className = 'text';
    toggle.textContent = editing ? '完成' : own.length ? '改标签' : '＋ 添加标签';
    toggle.setAttribute('aria-expanded', String(editing));
    toggle.disabled = editing && labelBusy;
    toggle.onclick = () => {
      // 写好了没点「加上」就点「完成」：也算，存上了才收起；没存上编辑还开着，字还在框里。
      const left = editing ? el('labelNew')?.value.trim() : '';
      if (left && !own.includes(left)) { if (change({add: left}, left)) labelDone = true; return; }
      labelEdit = editing ? '' : row.id;
      render();
      if (!editing) el('labelNew')?.focus();
    };
    nodes.push(toggle);
  }
  const old = editing && box.dataset.row === row.id ? el('labelNew') : null;
  const input = old || document.createElement('input'), add = old ? el('labelAdd') : document.createElement('button');
  const writing = !!old && document.activeElement === old;
  if (editing) {
    const submit = () => {
      const name = input.value.trim();
      if (!name) return;
      if (own.includes(name)) input.value = ''; else change({add: name}, name);
    };
    input.onkeydown = event => { if (event.key === 'Enter' && !event.isComposing && event.keyCode !== 229) { event.preventDefault(); submit(); } };
    add.onclick = submit;
    if (!old) {
      input.id = 'labelNew';
      input.maxLength = 12;
      input.placeholder = '输入新标签';
      input.setAttribute('aria-label', '新标签');
      input.autocomplete = 'off';
      add.type = 'button';
      add.id = 'labelAdd';
      add.textContent = '加上';
    }
    if (input.disabled !== labelBusy) input.disabled = add.disabled = labelBusy;
  }
  if (old) {
    // 只换输入框前面的标签和按钮；输入框本身不动，不碰它的字。
    for (const node of [...box.children]) if (node !== input && node !== add) node.remove();
    input.before(...nodes);
  } else box.replaceChildren(...nodes, ...(editing ? [input, add] : []));
  if (editing) box.dataset.row = row.id; else delete box.dataset.row;
  // 存的时候输入框先灰掉；存完光标回到框里，接着贴下一个。
  if (editing && !labelBusy && (writing || labelFocus)) { if (document.activeElement !== input) input.focus(); labelFocus = false; }
}

function render() {
  const query = el('search').value.trim().toLocaleLowerCase();
  for (const button of filters) button.setAttribute('aria-pressed', String(filter === button.dataset.filter));
  paintImport();
  const historical = filter === 'history';
  el('historyForm').hidden = !historical;
  for (const id of ['origin','search','catalogNotice','listNotice']) el(id).hidden = historical;
  if (historical) el('labelFilter').hidden = el('labelNotice').hidden = true;
  else paintFilters();
  const {items, recovery} = historical ? {items: archive.items, recovery: []} : libraryRows(rows,filter,query,from,label);
  // An explicit host request may reopen a single older job for repair or readback.
  const requested = rows.find(item => item.id === managementId);
  if (requested && !query && !filter && !from && !label && !items.includes(requested) && !recovery.includes(requested)) recovery.push(requested);
  const open = el('recovery')?.open || recovery.some(item => item.id === managementId);
  const first = historical && items[0]?.modern ? null : items[0];
  const row = items.find(r => r.id === selected) || (open && recovery.find(r => r.id === selected)) || first || (open && recovery[0]) || null;
  selected = row?.id || '';
  archive.download(historical ? row : null);
  el('historyReading').hidden = !historical || !row?.modern;
  el('historyOriginal').textContent = historical && row?.original && row.original !== row.title ? '原标题 · ' + row.original : '';
  el('historyOriginal').hidden = !el('historyOriginal').textContent;
  const metadata = r => [r.date, r.duration].filter(Boolean).join(' · ');
  const card = r => {
    const button = document.createElement('button');
    button.dataset.recordingId = r.id;
    button.classList.toggle('warning', !!r.warning);
    button.classList.toggle('failed',!!r.failed); // 网站上的条目不带这一项：不带就不是失败，别标红
    button.setAttribute('aria-current',String(r.id === selected));
    const lines = historical ? [['strong',r.title],['small',[r.listDate,r.duration,r.listStatus].filter(Boolean).join(' · ')]]
      : [['strong',r.title],['small',metadata(r)],['small',r.listStatus || r.status]];
    for (const [tag,text] of lines) {
      const label = document.createElement(tag);
      label.textContent = text;
      if (tag === 'strong' && MODES[r.mode]) {
        const top = document.createElement('div');
        top.className = 'item-top';
        top.append(chip(r.mode), label);
        button.append(top);
      } else button.append(label);
    }
    if (r.labels?.length) {
      const tags = document.createElement('div');
      tags.className = 'tags';
      tags.append(...r.labels.map(name => tag(name)));
      button.append(tags);
    }
    button.onclick = () => {
      if (historical && selected !== r.id) archive.select(r);
      selected=r.id;
      el('notice').textContent='';
      render();
      if (historical) el('list').querySelector('[aria-current=true]')?.scrollIntoView({block: 'nearest'});
    };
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
  const cards = document.createDocumentFragment();
  let month;
  for (const item of items) {
    if (historical && month !== item.month) {
      const heading = document.createElement('h3');
      heading.textContent = month = item.month;
      cards.append(heading);
    }
    cards.append(card(item));
  }
  el('list').replaceChildren(cards);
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
  const next = !row?.hasAudio ? '' : historical ? 'https://audio.recordings.invalid/history/' + row.play
    : 'https://audio.recordings.invalid/' + row.id + '/' + encodeURIComponent('音频.mp3');
  if (source !== next) {
    el('player').pause();
    source = next;
    el('player').preload = historical ? 'none' : 'metadata';
    el('player').onerror = historical && next ? () => {
      if (source === next) el('notice').textContent = el('player').error?.code === 3
        ? '解码失败，可下载原件后尝试其他播放器。'
        : '无法播放，请核对网络和访问权限，或下载原件后尝试其他播放器。';
    } : null;
    if (next) el('player').src=next;
    else {
      el('player').removeAttribute('src');
      el('player').load();
    }
  }
  el('detail').hidden=!row;
  el('empty').hidden=!!row;
  el('empty').textContent=historical ? archive.empty : query || filter || from || label?'没有找到匹配的录音。':recovery.length?'展开录音管理可处理未完成的录音。':'还没有录音。';
  paintLabels(row);
  if (!row) return;
  // 本机原声是一份 MP3。跨设备录音由网站核对分段并合并，历史原件走原有下载。
  el('saveAudio').hidden=historical || !(row.hasAudio || row.remote);
  el('saveAudio').onclick=()=>row.hasAudio ? send('saveAudio',row.id) : send('remoteDownload',row.remote);
  el('remote').hidden=!row.remote;
  el('remote').onclick=()=>send('remote',row.remote);
  el('delete').hidden=!!row.siteOnly;
  el('classify').hidden=row.siteOnly || !row.unclassified;
  el('title').textContent=row.title;
  el('meta').textContent=metadata(row);
  if (MODES[row.mode]) chip(row.mode, el('modeChip')); else el('modeChip').hidden = true;
  el('places').replaceChildren(...(row.places || []).map(place => {
    const tag = document.createElement('span');
    tag.className = 'place ' + (place.done ? 'ok' : 'wait');
    tag.append(icon(place.done ? 'ok' : 'wait', 13), place.text);
    return tag;
  }));
  const missing=!row.siteOnly && !row.hasAudio && !row.hasFolder && !row.remote;
  el('status').textContent=row.status+(missing?' · 本机缺少原声，请核对备份':'');
  el('status').classList.toggle('warning', missing || !!row.warning);
  el('status').classList.toggle('failed',!!row.failed);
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
  if(historical)el('body').textContent=row.modern ? '' : '当前网站尚未提供历史录音的文字。有原声的录音仍可回听和下载。';
  else if(row.siteOnly)el('body').textContent=row.analysis || '打开详情查看原声和整理进度。';
  else if(row.unclassified)el('body').textContent=row.hasAudio?'原音已存本机，可以先回听，再选择分类。':'本机没有可回听的原声。';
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
// 顶栏：导入录音、导入进度都交给网站的录音库（选文件、上传、每个文件的进度都在那边），这里只是把入口摆到眼前。
el('import').onclick=()=>send('import','');
el('transfers').onclick=()=>send('transfers','');
el('labelReload').onclick=()=>send('reload','');
el('origin').onchange=()=>{from=el('origin').value;managementId='';render();};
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
  if (data.historyDetail || data.historyDetailError) {
    if (filter === 'history') archive.receiveDetail(data);
    return;
  }
  if (data.historyRecordings !== undefined) {
    const enabled = data.historyRecordings === true;
    el('historyTab').hidden = !enabled;
    document.querySelector('[data-filter=diary]').textContent = enabled ? '语音速记（日记）' : '日记';
    if (!enabled) {
      archive.transfers([]);
      if (filter === 'history') leaveHistory();
    }
  }
  if (data.historyDownloads) archive.transfers(data.historyDownloads);
  if (data.historyPage || data.historyFailed) archive.receive(data);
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
    // 新版网站多说的几样。旧版不说：不显示导入、不显示标签，和以前一样。
    site.labels=['ready','failed'].includes(data.labels)?data.labels:'none';
    site.choices=Array.isArray(data.label_choices)?data.label_choices.filter(name=>typeof name==='string' && name).slice(0,24):[];
    site.canImport=data.import===true;
    site.transfers=data.transfers && typeof data.transfers==='object'?data.transfers:null;
    el('catalogNotice').textContent=data.partial?'这里只显示部分录音。查找更早的记录，请点下方「最近删除与管理」。':'';
  }
  if(data.transfers!==undefined && !data.cloud){
    site.transfers=data.transfers && typeof data.transfers==='object'?data.transfers:null;
    // 录音页自己隔几秒问来的进度：只改顶栏那个数字，不重画列表和详情，正在打的字、键盘停在哪都不受打扰。
    if(Object.keys(data).every(key=>key==='transfers')){paintImport();return;}
  }
  if(data.labelSaved && typeof data.labelSaved.id==='string' && Array.isArray(data.labelSaved.labels)){
    // 网站确认存上了：这一条换成它回的那份，常用标签也跟着换。
    clearTimeout(labelTimer);labelBusy=false;
    const names=data.labelSaved.labels.filter(name=>typeof name==='string' && name);
    // 网站确认了，输入框里那几个字才清掉（这期间又改过的不清）；点「完成」顺手存的，这时才收起编辑。
    if(labelDraft && el('labelNew')?.value.trim()===labelDraft)el('labelNew').value='';
    if(labelDraft && labelDone)labelEdit='';
    labelDraft='';labelDone=false;
    cloud=cloud.map(row=>row?.id===data.labelSaved.id?{...row,labels:names}:row);
    if(Array.isArray(data.labelSaved.choices))site.choices=data.labelSaved.choices.filter(name=>typeof name==='string' && name).slice(0,24);
    rows=catalog(local,cloud);
  }
  // 没存上：不改显示，输入框里的字原样留着，可以直接再试。
  if(data.labelFailed){clearTimeout(labelTimer);labelBusy=false;labelDraft='';labelDone=false;}
  if(data.catalogNotice)el('catalogNotice').textContent=data.catalogNotice;
  if(data.history!==undefined || bridge)el('history').hidden=!bridge && !data.history;
  if(data.rows)local=data.rows;
  if(data.deletedId || data.rows || data.cloud){
    // The website may still return its cached snapshot while the desktop deletion is queued.
    cloud=cloud.filter(row=>row?.source!=='desktop' || !removedDesktop.has(String(row.id).toLowerCase()));
    rows=catalog(local,cloud);
  }
  if(data.select){if(filter==='history')leaveHistory();filter='';el('search').value='';selected=managementId=data.select;}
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
  if (target?.type === 'search' && target.value) return;
  if (target?.id === 'labelNew') { labelEdit = ''; render(); return; }
  if (target === el('player')) { target.blur(); return; }
  goBack();
});
send('ready');
