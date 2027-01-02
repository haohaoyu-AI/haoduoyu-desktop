import {historyRow} from './history.mjs';
import {acceptHistoryResponse,archiveSummary,beijingToday,catalog,historyQueryParams,libraryRows,mergeHistoryRows,normalizeSuggestions,recentDiaryCutoff,rowDay,shiftIsoDate,tagCounts} from './catalog.mjs';
import {renderSafeMarkdown} from './safe-markdown.mjs';

let local = [], cloud = [], historyItems = [], bridge = false;
const removedDesktop = new Set();
const dismissedSuggestions = new Set();
const fetchedSuggestions = new Set();
const requestedAudio = new Set();
const savingHistory = new Set();
let suggestionSerial = 0;

const el = id => document.getElementById(id);
const send = (action, id = selected) => chrome.webview.postMessage({action, id});
const TAG_COLORS = ['#637e68','#5f80a1','#bb774c','#c6a040','#977491','#76a8a2','#8a6e54','#6a7f99'];
const tagColor = name => {
  let h = 0;
  for (let i = 0; i < name.length; i++) h = (h * 31 + name.charCodeAt(i)) >>> 0;
  return TAG_COLORS[h % TAG_COLORS.length];
};

let managementId = '';
let rows = [], selected = '', tab = 'analysis', source = '';
let mode = 'long'; // 只剩 'long'（长录音，含融入的历史录音）和 'diary'（日记录音）
let byTag = false; // 长录音：按年月(false) / 按标签(true)
let from = '', label = '', untagged = false, dateFilter = '', pop = '', earlier = false, diaryMonth = '';
let chosen = 'diary', yesterday = false, target = null;
const site = {labels: 'none', choices: [], suggestions: null, facets: null, partial: false, diaryNext: null, diaryEarlierRequested: false, loadingMore: false, canAutoHop: false, lastOffset: -1, canImport: false, transfers: null};
let labelEdit = '', labelBusy = false, labelFocus = false, labelTimer = 0, transferTimer = 0;
let labelDraft = '', labelDone = false, msgText = '';

// 历史录音（融入长录音，按需分页，绝不批量拉全文；搜索/清空/日期切换透传 q/from/to/pending 并受 serial 旧响应保护）
let historyEnabled = false, historySerial = 0, historyNext = null, historyBusy = false;
let historySearchTimer = 0, historyLastKey = '';
let historyReading = 0, historyPendingRow = null;
let returnScrollY = 0, playbackRate = 1;
const SPEEDS = [1, 1.25, 1.5, 1.75, 2];

const MODES = {note: '随手记', diary: '日记录音', long: '长录音'};
const ORIGIN_LABELS = {'': '全部', haoduoyu: '好多鱼', dedao: '得到大脑', import: '导入'};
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
function chip(m, node = document.createElement('span')) {
  node.className = 'chip ' + m;
  node.replaceChildren(icon(m, 13), MODES[m]);
  node.hidden = false;
  return node;
}
function dot(color) {
  const i = document.createElement('i');
  i.className = 'dot';
  i.style.setProperty('--c', color);
  return i;
}
function tagEl(name, node = 'span') {
  const one = document.createElement(node);
  one.className = 'tag';
  one.textContent = name;
  if (node === 'button') one.type = 'button';
  return one;
}

function rebuildRows() {
  const base = catalog(local, cloud, site.suggestions);
  rows = mergeHistoryRows(base, historyItems, site.suggestions, site.labels === 'ready');
}

function requestLabelSuggestions(row) {
  if (!row || mode !== 'long' || !row.remote || !row.canLabel || site.labels !== 'ready') return;
  if (fetchedSuggestions.has(row.remote)) return;
  fetchedSuggestions.add(row.remote);
  chrome.webview.postMessage({action: 'labelSuggestions', id: row.remote, serial: ++suggestionSerial});
}

function clearHistoryText() {
  if (historyPendingRow) chrome.webview.postMessage({action: 'historyCancel', id: ''});
  historyPendingRow = null;
  el('historyText').hidden = el('historyRetry').hidden = true;
  el('historyRetry').onclick = null;
  el('historyMessage').textContent = el('historySummary').textContent = el('historyTranscript').textContent = '';
}

function loadHistoryPage(reset, force = false) {
  if (!historyEnabled) return;
  const params = historyQueryParams(el('search').value, mode === 'long' ? dateFilter : '');
  const key = JSON.stringify(params);
  if (reset) {
    if (!force && key === historyLastKey && (historyBusy || historyItems.length > 0)) return;
    historyLastKey = key;
    historyItems = [];
    historyNext = 0;
    clearHistoryText();
  } else if (historyBusy || historyNext == null) {
    return;
  }
  historyBusy = true;
  el('historyMore').hidden = true;
  el('historyInfo').textContent = historyItems.length ? '正在读取更多历史录音…' : '';
  chrome.webview.postMessage({action: 'historyList', id: '', serial: ++historySerial, offset: historyNext, ...params});
}

function scheduleHistorySearch(immediate = false) {
  clearTimeout(historySearchTimer);
  if (!historyEnabled || mode !== 'long') return;
  if (immediate) { loadHistoryPage(true); return; }
  historySearchTimer = setTimeout(() => loadHistoryPage(true), 220);
}

function selectHistoryDetail(row) {
  clearHistoryText();
  if (!row?.isHistory) return;
  if (!row.detail) {
    el('historyMessage').textContent = row.missing ? '未取得原声，暂无文字。'
      : row.result === 'needs_review' ? '这条录音待回听，暂时没有可读的整理结果。'
      : row.modern ? '这条录音暂时没有可读的文字。' : '当前网站尚未提供历史录音的文字。';
    return;
  }
  historyPendingRow = row;
  el('historyMessage').textContent = '正在读取这条录音的总结和全文…';
  chrome.webview.postMessage({action: 'historyDetail', id: row.detail, serial: ++historyReading});
}

function dateLabel(d) {
  if (d === 'pending') return '日期待核';
  if (!d) return '全部年月';
  return d.slice(0, 4) + '年' + (d.length > 4 ? Number(d.slice(5, 7)) + '月' : '');
}
function formatCnDate(iso) {
  if (!iso || iso.length < 10) return iso || '';
  return Number(iso.slice(0, 4)) + '年' + Number(iso.slice(5, 7)) + '月' + Number(iso.slice(8, 10)) + '日';
}
function diaryHeading(day, today, yesterdayDay) {
  if (!day) return '日期待核';
  if (day === today) return '今天 · ' + Number(day.slice(5, 7)) + '月' + Number(day.slice(8, 10)) + '日';
  if (day === yesterdayDay) return '昨天 · ' + Number(day.slice(5, 7)) + '月' + Number(day.slice(8, 10)) + '日';
  return formatCnDate(day);
}

/** 顶栏导入和进度 */
function paintImport() {
  const now = site.transfers, badge = el('transferBadge'), button = el('transfers');
  const active = !!(now?.attention || now?.sending || now?.processing);
  const showHistory = !active && from === 'import' && site.labels !== 'none' && now?.sent > 0;
  el('import').hidden = !site.canImport;
  button.hidden = !site.canImport || !(active || showHistory);
  const title = showHistory ? '导入记录' : '导入进度';
  button.firstChild.nodeValue = title;
  button.title = showHistory ? '查看本机导入记录' : '看导入的文件传到哪了';
  const text = !now ? '' : now.attention ? String(now.attention) : now.sending ? (now.percent ? now.percent + '%' : String(now.sending)) :
    now.processing ? '处理中' : '';
  badge.textContent = text;
  badge.hidden = !text;
  badge.classList.toggle('bad', !!now?.attention);
  clearTimeout(transferTimer);
  if (site.canImport && active) transferTimer = setTimeout(() => send('transferStatus', ''), 5000);
}

function renderArchiveNav(modeRows) {
  const {years, pendingCount} = archiveSummary(modeRows, site.facets);
  const box = document.createElement('div');
  box.className = 'archive';
  const head = document.createElement('div');
  head.className = 'row';
  const b = document.createElement('b');
  b.textContent = '按年月找';
  const allBtn = document.createElement('button');
  allBtn.type = 'button';
  allBtn.className = 'link';
  const totalCount = Math.max(modeRows.length, Number(site.facets?.total) || 0);
  allBtn.textContent = '全部 ' + totalCount + ' 条';
  allBtn.onclick = () => { dateFilter = ''; pop = ''; scheduleHistorySearch(true); render(); };
  head.append(b, allBtn);
  box.append(head);

  const selectedYear = /^\d{4}/.test(dateFilter) ? dateFilter.slice(0, 4) : '';
  const yearsDiv = document.createElement('div');
  yearsDiv.className = 'years';
  for (const y of years) {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = selectedYear === y.year ? 'on' : '';
    btn.innerHTML = `${y.year}年 <small>${y.count}条</small>`;
    btn.onclick = () => {
      pop = dateFilter !== y.year ? 'date' : '';
      dateFilter = y.year;
      scheduleHistorySearch(true);
      render();
    };
    yearsDiv.append(btn);
  }
  if (pendingCount > 0) {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = dateFilter === 'pending' ? 'on' : '';
    btn.innerHTML = `日期待核 <small>${pendingCount}条</small>`;
    btn.onclick = () => { dateFilter = 'pending'; pop = ''; scheduleHistorySearch(true); render(); };
    yearsDiv.append(btn);
  }
  box.append(yearsDiv);

  const activeYearObj = years.find(y => y.year === selectedYear);
  if (activeYearObj) {
    const mh = document.createElement('div');
    mh.className = 'muted-head';
    mh.textContent = selectedYear + ' 年 · 有录音的月份';
    const monthsDiv = document.createElement('div');
    monthsDiv.className = 'months';
    const fullBtn = document.createElement('button');
    fullBtn.type = 'button';
    fullBtn.className = dateFilter === selectedYear ? 'on' : '';
    fullBtn.innerHTML = `全年 <small>${activeYearObj.count}条</small>`;
    fullBtn.onclick = () => { dateFilter = selectedYear; pop = ''; scheduleHistorySearch(true); render(); };
    monthsDiv.append(fullBtn);
    for (const m of activeYearObj.months) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = dateFilter === m.month ? 'on' : '';
      btn.innerHTML = `${Number(m.month.slice(-2))}月 <small>${m.count}条</small>`;
      btn.onclick = () => { dateFilter = m.month; pop = ''; scheduleHistorySearch(true); render(); };
      monthsDiv.append(btn);
    }
    box.append(mh, monthsDiv);
  }
  return box;
}

function renderTagsNav(modeRows) {
  const {total, untagged: untaggedCount, tags} = tagCounts(modeRows, site.facets);
  const wrap = document.createElement('div');
  wrap.className = 'tags-nav';
  const makeBtn = (text, count, color, active, onClick, extraClass = '') => {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = (active ? 'on ' : '') + extraClass;
    btn.setAttribute('aria-pressed', String(active));
    btn.append(dot(color), document.createTextNode(text));
    const sm = document.createElement('small');
    sm.textContent = String(count);
    btn.append(sm);
    btn.onclick = onClick;
    return btn;
  };
  wrap.append(makeBtn('全部', total, '#7b7468', !label && !untagged, () => {
    label = ''; untagged = false; dateFilter = ''; pop = ''; msgText = ''; el('content').classList.remove('opened'); render();
  }));
  for (const t of tags) {
    wrap.append(makeBtn(t.name, t.count, tagColor(t.name), !untagged && label === t.name, () => {
      label = t.name; untagged = false; dateFilter = ''; pop = ''; msgText = ''; el('content').classList.remove('opened'); render();
    }));
  }
  wrap.append(makeBtn('未标注', untaggedCount, '#c5bfb1', untagged, () => {
    label = ''; untagged = true; dateFilter = ''; pop = ''; msgText = ''; el('content').classList.remove('opened'); render();
  }, 'untagged-btn'));
  return wrap;
}

function renderPanel(modeRows) {
  const panel = el('panel');
  panel.replaceChildren();
  if (!pop) return;
  if (pop === 'filter') {
    const box = document.createElement('div');
    box.className = 'pop';
    const title = document.createElement('div');
    title.className = 'pop-title';
    title.textContent = '录音来源';
    const row = document.createElement('div');
    row.className = 'row';
    const origins = ['', 'haoduoyu', 'dedao'];
    if (site.labels !== 'none' || modeRows.some(r => r.origin === 'import')) origins.push('import');
    for (const o of origins) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'filter-chip' + (from === o ? ' on' : '');
      btn.textContent = ORIGIN_LABELS[o] || o;
      btn.onclick = () => { from = o; pop = ''; managementId = ''; render(); };
      row.append(btn);
    }
    box.append(title, row);
    panel.append(box);
    return;
  }
  if (pop === 'date' && mode === 'long') {
    const box = document.createElement('div');
    box.className = 'pop';
    box.append(renderArchiveNav(modeRows));
    panel.append(box);
    return;
  }
  if (pop === 'date' && mode === 'diary') {
    const box = document.createElement('div');
    box.className = 'pop';
    const months = [...new Set(modeRows.map(r => rowDay(r).slice(0, 7)).filter(Boolean))].sort((a, b) => b.localeCompare(a));
    if (!diaryMonth || !months.includes(diaryMonth)) diaryMonth = months[0] || beijingToday().slice(0, 7);
    const top = document.createElement('div');
    top.className = 'row';
    const sel = document.createElement('select');
    sel.setAttribute('aria-label', '选择年月');
    for (const m of (months.length ? months : [diaryMonth])) {
      const opt = document.createElement('option');
      opt.value = m;
      opt.textContent = m;
      opt.selected = m === diaryMonth;
      sel.append(opt);
    }
    sel.onchange = () => { diaryMonth = sel.value; render(); };
    const recentBtn = document.createElement('button');
    recentBtn.type = 'button';
    recentBtn.className = 'link';
    recentBtn.textContent = '最近30天';
    recentBtn.onclick = () => { dateFilter = ''; earlier = false; pop = ''; render(); };
    const monthBtn = document.createElement('button');
    monthBtn.type = 'button';
    monthBtn.className = 'link';
    monthBtn.textContent = '整月';
    monthBtn.onclick = () => { dateFilter = diaryMonth; pop = ''; render(); };
    top.append(sel, recentBtn, monthBtn);
    box.append(top);

    const [y, m] = diaryMonth.split('-').map(Number);
    const cal = document.createElement('div');
    cal.className = 'cal';
    for (const wd of '一二三四五六日') {
      const sp = document.createElement('span');
      sp.textContent = wd;
      cal.append(sp);
    }
    const lead = (new Date(Date.UTC(y, m - 1, 1)).getUTCDay() + 6) % 7;
    for (let i = 0; i < lead; i++) cal.append(document.createElement('span'));
    const daysInMonth = new Date(Date.UTC(y, m, 0)).getUTCDate();
    const daysSet = new Set(modeRows.map(rowDay).filter(Boolean));
    for (let d = 1; d <= daysInMonth; d++) {
      const iso = diaryMonth + '-' + String(d).padStart(2, '0');
      if (daysSet.has(iso)) {
        const b = document.createElement('button');
        b.type = 'button';
        b.className = dateFilter === iso ? 'on' : '';
        b.textContent = String(d);
        b.onclick = () => { dateFilter = iso; pop = ''; render(); };
        cal.append(b);
      } else {
        const sp = document.createElement('span');
        sp.textContent = String(d);
        cal.append(sp);
      }
    }
    const hint = document.createElement('small');
    hint.textContent = '着色日期有录音，点年月可跳到往月';
    box.append(cal, hint);
    panel.append(box);
  }
}

/** 详情里的标签 + 小鱼建议 */
function paintLabels(row) {
  const box = el('labels');
  const own = row?.labels || [];
  const can = !!row?.remote && row.canLabel && site.labels === 'ready';
  const sugList = (row?.suggestions || (row?.suggestion ? [row.suggestion] : []))
    .filter(s => s && !own.includes(s) && !dismissedSuggestions.has(row?.remote + ':' + s));
  const suggestion = sugList[0] || '';
  if (!can && labelEdit === row?.id) labelEdit = '';
  const editing = can && labelEdit === row.id;
  box.hidden = !row || mode === 'diary' || (!own.length && !can && !suggestion);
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

  const rowDiv = document.createElement('div');
  rowDiv.className = 'labels-row';
  const list = editing ? [...new Set([...own, ...site.choices])] : own;
  for (const name of list) {
    const one = tagEl(name, 'button');
    if (editing) {
      one.setAttribute('aria-pressed', String(own.includes(name)));
      one.disabled = labelBusy;
      one.onclick = () => change(own.includes(name) ? {remove: name} : {add: name});
    } else {
      one.prepend(dot(tagColor(name)));
      one.onclick = () => { mode = 'long'; byTag = true; label = name; untagged = false; dateFilter = ''; pop = ''; el('content').classList.remove('opened'); render(); };
    }
    rowDiv.append(one);
  }

  if (can) {
    const toggle = document.createElement('button');
    toggle.id = 'labelEdit';
    toggle.type = 'button';
    toggle.className = 'edit-btn';
    toggle.textContent = editing ? '完成' : own.length ? '编辑标签' : '＋ 添加标签';
    toggle.setAttribute('aria-expanded', String(editing));
    toggle.disabled = editing && labelBusy;
    toggle.onclick = () => {
      const left = editing ? el('labelNew')?.value.trim() : '';
      if (left && !own.includes(left)) { if (change({add: left}, left)) labelDone = true; return; }
      labelEdit = editing ? '' : row.id;
      render();
      if (!editing) el('labelNew')?.focus();
    };
    rowDiv.append(toggle);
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
    const oldRow = box.querySelector('.labels-row');
    if (oldRow) oldRow.replaceWith(rowDiv);
    else box.prepend(rowDiv);
  } else {
    box.replaceChildren(rowDiv);
    if (editing) {
      const editRow = document.createElement('div');
      editRow.className = 'labels-row';
      editRow.append(input, add);
      box.append(editRow);
    }
  }

  if (!editing && suggestion && can) {
    const sugDiv = document.createElement('div');
    sugDiv.className = 'suggestion';
    sugDiv.append(document.createTextNode('小鱼建议'));
    const accept = document.createElement('button');
    accept.type = 'button';
    accept.className = 'accept';
    accept.textContent = '＋ ' + suggestion;
    accept.disabled = labelBusy;
    accept.onclick = () => change({add: suggestion});
    const skip = document.createElement('button');
    skip.type = 'button';
    skip.className = 'skip';
    skip.textContent = '忽略';
    skip.onclick = () => {
      dismissedSuggestions.add(row.remote + ':' + suggestion);
      chrome.webview.postMessage({action: 'dismissLabelSuggestion', id: row.remote, label: suggestion});
      render();
    };
    sugDiv.append(accept, skip);
    box.append(sugDiv);
  }

  if (editing) box.dataset.row = row.id; else delete box.dataset.row;
  if (editing && !labelBusy && (writing || labelFocus)) { if (document.activeElement !== input) input.focus(); labelFocus = false; }
}

function render() {
  const query = el('search').value.trim().toLocaleLowerCase();
  const isLong = mode === 'long';
  const groupByTag = isLong && byTag;
  const desk = innerWidth > 860 && isLong;

  el('tabLong').classList.toggle('on', isLong);
  el('tabLong').setAttribute('aria-pressed', String(isLong));
  el('tabDiary').classList.toggle('on', !isLong);
  el('tabDiary').setAttribute('aria-pressed', String(!isLong));
  el('switch').hidden = !isLong;
  el('byDate').classList.toggle('on', !byTag);
  el('byDate').setAttribute('aria-pressed', String(!byTag));
  el('byTag').classList.toggle('on', byTag);
  el('byTag').setAttribute('aria-pressed', String(byTag));
  el('content').classList.toggle('desk', desk);
  el('msg').textContent = msgText;
  el('labelNotice').hidden = site.labels !== 'failed';
  paintImport();

  const modeRows = rows.filter(r => !r.unclassified && r.mode === mode);
  const today = beijingToday();
  const yesterdayDay = shiftIsoDate(today, -1);
  const cutoff = recentDiaryCutoff(30);

  // 左栏 / 紧凑区
  el('rail').hidden = !desk;
  if (desk) {
    if (pop === 'date') pop = '';
    el('rail').replaceChildren(groupByTag ? renderTagsNav(modeRows) : renderArchiveNav(modeRows));
  }
  el('compact').replaceChildren(groupByTag && !desk ? renderTagsNav(modeRows) : '');

  const {items, recovery} = libraryRows(rows, mode, query, from, groupByTag ? label : '', {
    date: dateFilter,
    untagged: groupByTag && untagged,
    diaryCutoff: mode === 'diary' ? cutoff : '',
    earlier
  });
  // 未完成本机录音始终可在「录音管理」里找回
  const allRecovery = !query && !from && !label && !untagged && !dateFilter
    ? libraryRows(rows, '', '', '', '').recovery
    : recovery;
  const requested = rows.find(item => item.id === managementId);
  if (requested && !query && !from && !label && !untagged && !dateFilter && !items.includes(requested) && !allRecovery.includes(requested)) allRecovery.push(requested);

  // 工具栏
  const tools = el('tools');
  tools.replaceChildren();
  if (groupByTag) {
    const st = document.createElement('strong');
    st.innerHTML = `${untagged ? '未标注' : (label || '全部')} <small>· ${items.length} 条</small>`;
    tools.append(st);
  } else if (desk) {
    const sp = document.createElement('small');
    sp.textContent = dateLabel(dateFilter) + ' · ' + items.length + ' 条';
    tools.append(sp);
  } else {
    const dateBtn = document.createElement('button');
    dateBtn.type = 'button';
    dateBtn.textContent = '▦ ' + (mode === 'diary' ? (dateFilter || '最近30天') : dateLabel(dateFilter)) + ' ﹀';
    dateBtn.onclick = () => { pop = pop === 'date' ? '' : 'date'; render(); };
    tools.append(dateBtn);
  }
  const filterBtn = document.createElement('button');
  filterBtn.type = 'button';
  filterBtn.className = from ? 'active' : '';
  filterBtn.textContent = (from ? ORIGIN_LABELS[from] || from : '筛选') + ' ≡';
  filterBtn.onclick = () => { pop = pop === 'filter' ? '' : 'filter'; render(); };
  tools.append(filterBtn);

  renderPanel(modeRows);

  // 日记录音范围提示：无参首屏的 next 是混合列表偏移，绝不用于日记录音翻页；首次点击或触底更早一律从 offset=0 起步。
  const canFetchEarlier = site.diaryNext != null || (!site.diaryEarlierRequested && site.partial);
  const hasOlderDiary = mode === 'diary' && !dateFilter && ((!earlier && modeRows.some(r => { const d = rowDay(r); return d && d < cutoff; })) || canFetchEarlier);
  el('periodInfo').textContent = mode === 'diary' && !dateFilter
    ? (earlier ? '全部日期 · 共 ' + items.length + ' 条' : formatCnDate(cutoff) + ' — ' + formatCnDate(today))
    : '';

  const openRecovery = el('recovery')?.open || allRecovery.some(item => item.id === managementId);
  const row = items.find(r => r.id === selected) || (openRecovery && allRecovery.find(r => r.id === selected)) || items[0] || (openRecovery && allRecovery[0]) || null;
  const changedSelection = selected !== (row?.id || '');
  selected = row?.id || '';
  if (changedSelection) clearHistoryText();
  if (changedSelection && row) requestLabelSuggestions(row);

const metadata = r => [r.listDate || r.date, r.duration].filter(Boolean).join(' · ');
const shortRowDate = r => {
  const d = rowDay(r);
  if (d && d.length >= 10) return d.slice(5, 7) + '/' + d.slice(8, 10);
  if (r.isHistory && r.month && String(r.month).includes('待核')) return '待核';
  return (r.listDate || r.date || '').slice(0, 5) || '—';
};
const card = r => {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'entry-btn';
    button.dataset.recordingId = r.id;
    button.classList.toggle('warning', !!r.warning);
    button.classList.toggle('failed', !!r.failed);
    button.setAttribute('aria-current', String(r.id === selected));
    const dateNode = document.createElement('time');
    dateNode.className = 'row-date';
    dateNode.textContent = shortRowDate(r);
    const titleNode = document.createElement('strong');
    titleNode.textContent = r.title;
    const tagNode = document.createElement('em');
    tagNode.className = 'row-tag';
    tagNode.textContent = (r.labels?.length && !groupByTag) ? r.labels[0] : (r.listStatus || r.status || '');
    const durNode = document.createElement('small');
    durNode.className = 'row-dur';
    durNode.textContent = r.duration || '';
    const chev = document.createElement('span');
    chev.className = 'row-chev';
    chev.setAttribute('aria-hidden', 'true');
    chev.textContent = '›';
    button.append(dateNode, titleNode, tagNode, durNode, chev);
    button.onclick = () => {
      const prev = selected;
      returnScrollY = el('list').scrollTop;
      selected = r.id;
      el('notice').textContent = '';
      el('content').classList.add('opened');
      if (r.isHistory) {
        if (prev !== r.id || (!historyPendingRow && el('historyText').hidden)) selectHistoryDetail(r);
      } else {
        clearHistoryText();
      }
      render();
    };
    if (!r.canRetry && !r.setupHint && !r.needsFolder) return button;
    const item = document.createElement('div');
    item.className = 'needs-setup';
    item.append(button);
    if (r.canRetry) {
      const retry = document.createElement('button');
      retry.type = 'button';
      retry.className = 'list-retry';
      retry.textContent = r.needsStart ? '转成文字' : '重试';
      retry.onclick = () => send('retry', r.id);
      item.append(retry);
    }
    if (!r.setupHint && !r.needsFolder) return item;
    const setup = document.createElement('a');
    setup.href = '#settings';
    setup.textContent = r.needsFolder ? '选保存文件夹' : '去设置';
    setup.setAttribute('aria-label', r.title + '：' + setup.textContent);
    setup.onclick = event => { event.preventDefault(); send('settings', r.id); };
    item.append(setup);
    return item;
  };

  const frag = document.createDocumentFragment();
  let prevGroup = '';
  for (const item of items) {
    if (!groupByTag) {
      const d = rowDay(item);
      const grp = isLong ? (item.isHistory && item.month ? item.month : (d ? d.slice(0, 7) : '日期待核')) : d;
      if (grp !== prevGroup) {
        prevGroup = grp;
        const h3 = document.createElement('h3');
        h3.className = 'day';
        if (isLong) {
          const cnt = items.filter(v => {
            const vd = rowDay(v);
            return (v.isHistory && v.month ? v.month : (vd ? vd.slice(0, 7) : '日期待核')) === grp;
          }).length;
          h3.textContent = (/^\d{4}-\d{2}$/.test(grp) ? dateLabel(grp) : grp) + ' · ' + cnt + ' 条';
        } else {
          h3.textContent = diaryHeading(grp, today, yesterdayDay);
        }
        frag.append(h3);
      }
    }
    frag.append(card(item));
  }
  if (hasOlderDiary) {
    const moreBtn = document.createElement('button');
    moreBtn.type = 'button';
    moreBtn.className = 'link load-earlier';
    moreBtn.disabled = site.loadingMore;
    moreBtn.textContent = site.loadingMore ? '正在加载更早录音…' : '查看更早的录音 ↓';
    moreBtn.onclick = () => {
      earlier = true;
      if (canFetchEarlier && !site.loadingMore) {
        const offset = site.diaryEarlierRequested && site.diaryNext != null ? site.diaryNext : 0;
        site.diaryEarlierRequested = true;
        site.loadingMore = true;
        site.canAutoHop = true;
        site.lastOffset = Number(offset);
        chrome.webview.postMessage({action: 'loadMoreSite', id: '', mode: 'diary', earlier: true, offset});
      }
      render();
    };
    frag.append(moreBtn);
  }
  el('list').replaceChildren(frag);
  el('historyMore').hidden = !(isLong && historyEnabled && historyNext != null && !historyBusy);

  if (allRecovery.length) {
    const details = document.createElement('details'), summary = document.createElement('summary');
    details.id = 'recovery';
    details.open = !!openRecovery;
    summary.textContent = '录音管理 · ' + allRecovery.length;
    details.append(summary, ...allRecovery.map(card));
    details.ontoggle = () => {
      if (!details.open && details.isConnected && allRecovery.some(item => item.id === selected)) {
        managementId = selected = '';
        render();
      }
    };
    el('list').append(details);
  }

  // 播放器
  const nextSrc = !row?.hasAudio ? '' : row.isHistory ? 'https://audio.recordings.invalid/history/' + row.play
    : 'https://audio.recordings.invalid/' + row.id + '/' + encodeURIComponent('音频.mp3');
  if (source !== nextSrc) {
    el('player').pause();
    source = nextSrc;
    el('player').preload = row?.isHistory ? 'none' : 'metadata';
    el('player').onerror = row?.isHistory && nextSrc ? () => {
      if (source === nextSrc) el('notice').textContent = el('player').error?.code === 3
        ? '解码失败，可下载原件后尝试其他播放器。'
        : '无法播放，请核对网络和访问权限，或下载原件后尝试其他播放器。';
    } : null;
    if (nextSrc) el('player').src = nextSrc;
    else { el('player').removeAttribute('src'); el('player').load(); }
  }

  el('detail').hidden = !row;
  el('empty').hidden = !!row;
  el('empty').textContent = query || from || label || untagged || dateFilter
    ? '没有找到匹配的录音。'
    : allRecovery.length ? '展开录音管理可处理未完成的录音。' : '还没有录音。';
  paintLabels(row);
  if (!row) return;

  const isHist = !!row.isHistory;
  el('historyReading').hidden = !isHist || !row.modern;
  el('historyOriginal').textContent = isHist && row.original && row.original !== row.title ? '原标题 · ' + row.original : '';
  el('historyOriginal').hidden = !el('historyOriginal').textContent;
  el('historySave').hidden = !isHist || !row.play;
  if (!el('historySave').hidden) {
    el('historySave').disabled = savingHistory.has(row.play);
    el('historySave').textContent = el('historySave').disabled ? '正在下载…' : '下载原件';
    el('historySave').onclick = () => { el('notice').textContent = ''; chrome.webview.postMessage({action: 'historySave', id: row.play}); };
  }
  el('saveAudio').hidden = isHist || !(row.hasAudio || row.remote);
  el('saveAudio').onclick = () => row.hasAudio ? send('saveAudio', row.id) : send('remoteDownload', row.remote);
  el('remote').hidden = !row.remote;
  el('remote').onclick = () => send('remote', row.remote);
  el('delete').hidden = !!row.siteOnly;
  el('classify').hidden = row.siteOnly || !row.unclassified;
  el('title').textContent = row.title;
  el('meta').textContent = metadata(row);
  if (MODES[row.mode]) chip(row.mode, el('modeChip')); else el('modeChip').hidden = true;
  el('places').replaceChildren(...(row.places || []).map(place => {
    const p = document.createElement('span');
    p.className = 'place ' + (place.done ? 'ok' : 'wait');
    p.append(icon(place.done ? 'ok' : 'wait', 13), place.text);
    return p;
  }));
  const missing = !row.siteOnly && !row.hasAudio && !row.hasFolder && !row.remote;
  el('status').textContent = row.status + (missing ? ' · 本机缺少原声，请核对备份' : '');
  el('status').classList.toggle('warning', missing || !!row.warning);
  el('status').classList.toggle('failed', !!row.failed);
  el('drive').hidden = !row.hasFolder;
  el('retry').hidden = !row.canRetry;
  el('retry').textContent = row.needsStart ? '转成文字' : '重试';
  el('player').hidden = !row.hasAudio;
  el('playerBar').hidden = !row.hasAudio;
  el('player').playbackRate = playbackRate;
  el('playerSpeed').textContent = playbackRate + '×';
  el('playerToggle').textContent = el('player').paused ? '▶' : '⏸';
  el('download').hidden = row.hasAudio || !row.hasFolder;
  if (row.archived && row.hasFolder && !row.hasAudio && !requestedAudio.has(row.id)) {
    requestedAudio.add(row.id);
    send('download', row.id);
  }
  el('restore').hidden = !row.archived || !!row[tab];
  el('summary').setAttribute('aria-pressed', String(tab === 'analysis'));
  el('full').setAttribute('aria-pressed', String(tab === 'transcript'));
  document.querySelector('.tabs').hidden = isHist || row.siteOnly || row.unclassified || row.failed || row.needsStart || !!row.setupHint;
  if (isHist) el('body').textContent = row.modern ? '' : '当前网站尚未提供历史录音的文字。有原声的录音仍可回听和下载。';
  else if (row.siteOnly) el('body').textContent = row.analysis || '打开详情查看原声和整理进度。';
  else if (row.unclassified) el('body').textContent = row.hasAudio ? '原音已存本机，可以先回听，再选择分类。' : '本机没有可回听的原声。';
  else if (row.failed) el('body').textContent = '这条没整理成功：' + row.status.replace(/^失败 · /, '') + ' 可以' + (row.canRetry ? '点「重试」再试一次，或' : '在保留原音后') + '删除它。';
  else if (row.needsStart) el('body').textContent = '这条是更新前录的，还没转成文字。点「转成文字」只整理这一条，会用网站上的 API 额度。';
  else if (row.setupHint) el('body').textContent = row.setupHint;
  else el('body').innerHTML = renderSafeMarkdown(row[tab] || (row.archived ? '本机尚未缓存这份文字。' : '处理完成后，文字会显示在这里。'));
  el('copy').disabled = !row[tab];
}

// 事件绑定
el('tabLong').onclick = () => { mode = 'long'; pop = ''; dateFilter = ''; earlier = false; msgText = ''; el('content').classList.remove('opened'); render(); };
el('tabDiary').onclick = () => { mode = 'diary'; pop = ''; dateFilter = ''; label = ''; untagged = false; earlier = false; msgText = ''; el('content').classList.remove('opened'); render(); };
el('byDate').onclick = () => { byTag = false; label = ''; untagged = false; pop = ''; render(); };
el('byTag').onclick = () => { byTag = true; dateFilter = ''; pop = ''; render(); };
el('backToList').onclick = () => {
  el('content').classList.remove('opened');
  requestAnimationFrame(() => { el('list').scrollTop = returnScrollY; });
};
el('playerSpeed').onclick = () => {
  playbackRate = SPEEDS[(SPEEDS.indexOf(playbackRate) + 1) % SPEEDS.length];
  el('player').playbackRate = playbackRate;
  el('playerSpeed').textContent = playbackRate + '×';
};
el('playerBack15').onclick = () => { el('player').currentTime = Math.max(0, (el('player').currentTime || 0) - 15); };
el('playerForward15').onclick = () => {
  const dur = Number.isFinite(el('player').duration) ? el('player').duration : Infinity;
  el('player').currentTime = Math.min(dur, (el('player').currentTime || 0) + 15);
};
el('playerToggle').onclick = () => {
  const p = el('player');
  if (p.paused) p.play().catch(() => {});
  else p.pause();
};
for (const ev of ['play', 'pause', 'ended']) el('player').addEventListener(ev, () => {
  el('playerToggle').textContent = el('player').paused ? '▶' : '⏸';
});
el('playerTranscriptBtn').onclick = () => {
  if (!el('historyText').hidden) { el('historyFullHeading').scrollIntoView({behavior: 'smooth', block: 'start'}); return; }
  if (!el('full').hidden) el('full').click();
};
el('playerMore').onclick = () => {
  const actions = document.querySelector('.row-actions');
  if (actions) actions.scrollIntoView({behavior: 'smooth', block: 'nearest'});
};
el('historyMore').onclick = () => loadHistoryPage(false);
el('historyJump').onclick = () => el('historyFullHeading').scrollIntoView();
el('historyTop').onclick = () => { el('detailCard').scrollTop = 0; };
el('list').onscroll = () => {
  const box = el('list');
  const canFetchEarlier = site.diaryNext != null || (!site.diaryEarlierRequested && site.partial);
  if (mode === 'diary' && !dateFilter && box.scrollTop > 0 && box.scrollHeight - box.clientHeight - box.scrollTop < 12) {
    const top = box.scrollTop;
    let changed = false;
    if (!earlier) { earlier = true; changed = true; }
    if (canFetchEarlier && !site.loadingMore) {
      const offset = site.diaryEarlierRequested && site.diaryNext != null ? site.diaryNext : 0;
      site.diaryEarlierRequested = true;
      site.loadingMore = true;
      site.canAutoHop = false; // 触底不自动连拉
      site.lastOffset = Number(offset);
      chrome.webview.postMessage({action: 'loadMoreSite', id: '', mode: 'diary', earlier: true, offset});
      changed = true;
    }
    if (changed) { render(); box.scrollTop = top; }
  }
};
window.addEventListener('resize', render);

let deleteId = '', deleteTitle = '', noticeTimer, busyDelete = false;
el('delete').onclick = () => {
  const row = rows.find(r => r.id === selected);
  if (!row) return;
  deleteId = row.id;
  el('deleteTitle').textContent = deleteTitle = row.title;
  el('deleteError').textContent = '';
  el('driveChoice').hidden = !row.hasFolder;
  el('deleteLibrary').hidden = !row.inLibrary;
  el('deleteDrive').checked = false;
  el('confirmDelete').showModal();
};
el('cancelDelete').onclick = () => el('confirmDelete').close();
el('confirmButton').onclick = () => {
  setDeleting(true);
  el('player').pause();
  el('player').removeAttribute('src');
  el('player').load();
  source = '';
  send(el('deleteDrive').checked ? 'deleteIncludingDrive' : 'delete', deleteId);
};
function setDeleting(value) {
  busyDelete = value;
  for (const id of ['confirmButton', 'cancelDelete', 'deleteDrive']) el(id).disabled = value;
  el('confirmButton').textContent = value ? '删除中…' : '删除录音';
}
el('confirmDelete').oncancel = e => { if (busyDelete) e.preventDefault(); };
el('search').oninput = () => {
  pop = '';
  const empty = !el('search').value.trim();
  scheduleHistorySearch(empty);
  render();
};
el('summary').onclick = () => { tab = 'analysis'; render(); };
el('full').onclick = () => { tab = 'transcript'; render(); };
for (const action of ['drive', 'retry', 'download', 'restore', 'history', 'back']) el(action).onclick = () => send(action);
el('import').onclick = () => send('import', '');
el('transfers').onclick = () => send('transfers', '');
el('labelReload').onclick = () => send('reload', '');
el('classify').onclick = () => openModes(rows.find(r => r.id === selected));

function dayLabel(offset) {
  const day = new Date(target.date.slice(0, 10) + 'T00:00:00+08:00');
  return new Intl.DateTimeFormat('zh-CN', {timeZone: 'Asia/Shanghai', month: 'numeric', day: 'numeric'}).format(day.getTime() + offset * 86400000);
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
  if (!row?.unclassified || el('confirmDelete').open) return;
  target = row;
  for (const card of document.querySelectorAll('.mode-card')) card.disabled = (card.dataset.mode === 'diary' && row.seconds > 1800);
  chosen = row.preferredMode;
  if (!['diary', 'long'].includes(chosen) || document.querySelector('.mode-card[data-mode=' + chosen + ']').disabled)
    chosen = row.seconds > 1800 ? 'long' : 'diary';
  yesterday = false;
  el('longTitle').value = '';
  paintModes();
  el('modes').showModal();
  document.querySelector('.mode-card[aria-checked=true]').focus();
}
for (const card of document.querySelectorAll('.mode-card')) card.onclick = () => { chosen = card.dataset.mode; paintModes(); };
el('dayToday').onclick = () => { yesterday = false; paintModes(); };
el('dayYesterday').onclick = () => { yesterday = true; paintModes(); };
el('closeModes').onclick = el('cancelModes').onclick = () => el('modes').close();
el('saveModes').onclick = () => {
  chrome.webview.postMessage({action: 'classify', id: target.id, mode: chosen, yesterday: chosen === 'diary' && yesterday,
    title: chosen === 'long' ? el('longTitle').value.trim() : ''});
  el('modes').close();
};
el('copy').onclick = () => send(tab === 'analysis' ? 'copyAnalysis' : 'copyTranscript');

function renderHistoryDownloads(downloads) {
  const panel = el('historyDownloads');
  savingHistory.clear();
  panel.hidden = !downloads.length;
  panel.replaceChildren(...downloads.map(({play, title, result}) => {
    const line = document.createElement('div'), text = document.createElement('span'), action = document.createElement('button');
    if (!result) savingHistory.add(play);
    text.textContent = '「' + title + '」' + (result || '正在下载，离开录音库后继续');
    action.textContent = result ? '关闭' : '取消下载';
    action.onclick = () => chrome.webview.postMessage({action: 'historyDismiss', id: play});
    line.append(text, action);
    return line;
  }));
}

chrome.webview.addEventListener('message', ({data}) => {
  if (data.historyDetail || data.historyDetailError) {
    const row = historyPendingRow, detail = data.historyDetail;
    if (!row || historyReading !== data.serial || row.detail !== (detail?.detail_id ?? data.id)) return;
    historyPendingRow = null;
    if (detail?.result_version === 1 && detail.result_status === 'ready' &&
        typeof detail.ai_summary === 'string' && typeof detail.transcript === 'string') {
      el('historyMessage').textContent = '';
      el('historySummary').textContent = detail.ai_summary.trim() ? detail.ai_summary : '暂无 AI 总结。';
      el('historyTranscript').textContent = detail.transcript.trim() ? detail.transcript : '暂无转写文字。';
      el('historyText').hidden = false;
      return;
    }
    const refresh = data.historyDetailError !== 'retry';
    el('historyMessage').textContent = refresh ? '这条录音的文字已不可用，请刷新列表。' : '暂时读不到这条录音的文字，请稍后重试。';
    el('historyRetry').textContent = refresh ? '刷新列表' : '重试';
    el('historyRetry').onclick = () => refresh ? loadHistoryPage(true) : selectHistoryDetail(row);
    el('historyRetry').hidden = false;
    return;
  }
  if (data.historyRecordings !== undefined) {
    historyEnabled = data.historyRecordings === true;
    if (historyEnabled) loadHistoryPage(true, true);
    else {
      clearTimeout(historySearchTimer);
      historyLastKey = '';
      historyItems = [];
      historyNext = null;
      historyBusy = false;
      renderHistoryDownloads([]);
      rebuildRows();
    }
  }
  if (data.historyDownloads) renderHistoryDownloads(data.historyDownloads);
  if (data.historyPage || data.historyFailed) {
    if (acceptHistoryResponse(historySerial, data.serial) && historyBusy) {
      historyBusy = false;
      if (data.historyFailed) {
        el('historyInfo').textContent = '历史录音暂时没读出来。';
        el('historyMore').textContent = '重试读取历史录音';
        el('historyMore').hidden = false;
      } else {
        const page = data.historyPage;
        for (const item of page.items) historyItems.push(historyRow(item, historyItems.length, page.result_version));
        historyNext = page.next;
        el('historyMore').textContent = '加载更多历史录音 ↓';
        el('historyInfo').textContent = '';
        rebuildRows();
      }
    }
  }
  if (data.deletedId) {
    local = local.filter(row => row.id !== data.deletedId);
    if (data.deletedSiteId) removedDesktop.add(data.deletedSiteId.toLowerCase());
  }
  if (data.deletedId === deleteId) {
    setDeleting(false); el('confirmDelete').close();
    el('listNotice').textContent = data.deletionWarning || '✓ 已删除「' + deleteTitle + '」';
    clearTimeout(noticeTimer); if (!data.deletionWarning) noticeTimer = setTimeout(() => el('listNotice').textContent = '', 3000);
  }
  if (data.deleteFailed === deleteId) {
    setDeleting(false); el('deleteError').textContent = data.notice; return;
  }
  if (data.theme) {
    for (const [name, value] of Object.entries(data.theme))
      if (value && CSS.supports('color', value)) document.documentElement.style.setProperty('--' + name, value);
    if (data.scheme) document.documentElement.style.colorScheme = data.scheme;
  }
  if (typeof data.storageNotice === 'string') {
    el('storageNotice').textContent = data.storageNotice;
    el('storageNotice').hidden = !data.storageNotice;
  }
  if (data.siteMoreFailed) { site.loadingMore = false; site.canAutoHop = false; if (site.diaryNext == null) site.diaryEarlierRequested = false; render(); return; }
  if (data.cloud) {
    let added = 0;
    if (data.append) {
      const seen = new Set(cloud.map(r => r?.id));
      const fresh = data.cloud.filter(r => r?.id && !seen.has(r.id));
      added = fresh.length;
      cloud = [...cloud, ...fresh];
    } else {
      cloud = data.cloud;
    }
    bridge = true;
    site.loadingMore = false;
    if (!data.append) {
      // 无参首屏返回的 next 是混合列表偏移，绝不能用作日记录音 earlier 分页起点
      site.partial = data.partial === true || data.next != null;
      site.diaryNext = null;
      site.diaryEarlierRequested = false;
      site.canAutoHop = false;
      site.lastOffset = -1;
      site.labels = ['ready', 'failed'].includes(data.labels) ? data.labels : 'none';
      site.choices = Array.isArray(data.label_choices) ? data.label_choices.filter(name => typeof name === 'string' && name).slice(0, 24) : [];
      site.suggestions = data.suggestions && typeof data.suggestions === 'object' ? data.suggestions : null;
      site.facets = data.facets && typeof data.facets === 'object' ? data.facets : null;
      site.canImport = data.import === true;
      site.transfers = data.transfers && typeof data.transfers === 'object' ? data.transfers : null;
      el('catalogNotice').textContent = data.partial ? '这里只显示部分录音。查找更早的记录，请点下方「最近删除与管理」。' : '';
    } else {
      site.diaryNext = data.next !== undefined ? data.next : null;
      if (added === 0 && site.canAutoHop && mode === 'diary' && !dateFilter && site.diaryNext != null && Number(site.diaryNext) > site.lastOffset) {
        // 首次点击「查看更早的录音 ↓」若 offset=0 与首屏完全重叠且 next 严格递增，仅自动续拉 1 页（不递归、不连拉）
        site.canAutoHop = false;
        site.loadingMore = true;
        site.lastOffset = Number(site.diaryNext);
        chrome.webview.postMessage({action: 'loadMoreSite', id: '', mode: 'diary', earlier: true, offset: site.diaryNext});
      } else {
        site.canAutoHop = false;
      }
    }
  }
  if (data.transfers !== undefined && !data.cloud) {
    site.transfers = data.transfers && typeof data.transfers === 'object' ? data.transfers : null;
    if (Object.keys(data).every(key => key === 'transfers')) { paintImport(); return; }
  }
  if (data.labelSuggestions && typeof data.id === 'string') {
    const payload = data.labelSuggestions?.data ?? data.labelSuggestions;
    const dismissed = Array.isArray(payload?.dismissed) ? payload.dismissed : [];
    for (const d of dismissed) {
      const s = String(d || '').trim();
      if (s) dismissedSuggestions.add(data.id + ':' + s);
    }
    const list = normalizeSuggestions(payload, dismissed);
    site.suggestions = {...(site.suggestions || {}), [data.id]: list};
    rebuildRows();
    render();
    return;
  }
  if (data.labelSaved && typeof data.labelSaved.id === 'string' && Array.isArray(data.labelSaved.labels)) {
    clearTimeout(labelTimer); labelBusy = false;
    const names = data.labelSaved.labels.filter(name => typeof name === 'string' && name);
    if (labelDraft && el('labelNew')?.value.trim() === labelDraft) el('labelNew').value = '';
    if (labelDraft && labelDone) labelEdit = '';
    labelDraft = ''; labelDone = false;
    cloud = cloud.map(row => row?.id === data.labelSaved.id ? {...row, labels: names} : row);
    if (data.labelSaved.id.startsWith('history:')) {
      historyItems = historyItems.map(h => ('history:' + h.play) === data.labelSaved.id ? {...h, labels: names} : h);
    }
    if (Array.isArray(data.labelSaved.choices)) site.choices = data.labelSaved.choices.filter(name => typeof name === 'string' && name).slice(0, 24);
    const updated = rows.find(r => r.remote === data.labelSaved.id);
    if (updated) msgText = '已更新「' + updated.title + '」的标签';
    rebuildRows();
  }
  if (data.labelFailed) { clearTimeout(labelTimer); labelBusy = false; labelDraft = ''; labelDone = false; }
  if (data.catalogNotice) el('catalogNotice').textContent = data.catalogNotice;
  if (data.history !== undefined || bridge) el('history').hidden = !bridge && !data.history;
  if (data.rows) local = data.rows;
  if (data.deletedId || data.rows || data.cloud) {
    cloud = cloud.filter(row => row?.source !== 'desktop' || !removedDesktop.has(String(row.id).toLowerCase()));
    rebuildRows();
  }
  if (data.select) {
    const targetRow = rows.find(r => r.id === data.select);
    if (targetRow?.mode === 'diary') { mode = 'diary'; earlier = true; }
    else if (targetRow?.mode === 'long') mode = 'long';
    el('search').value = '';
    dateFilter = ''; label = ''; untagged = false; from = '';
    selected = managementId = data.select;
    el('content').classList.add('opened');
  }
  if (data.notice !== undefined && (!data.forId || data.forId === selected)) el('notice').textContent = data.notice;
  render();
  if (data.classify) openModes(rows.find(r => r.id === data.classify));
  if (data.back) goBack();
});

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
  if (event.key !== 'Escape' || document.querySelector('dialog[open]')) return;
  const target = event.target;
  if (target?.type === 'search' && target.value) return;
  if (target?.id === 'labelNew') { labelEdit = ''; render(); return; }
  if (target === el('player')) { target.blur(); return; }
  goBack();
});
send('ready');
