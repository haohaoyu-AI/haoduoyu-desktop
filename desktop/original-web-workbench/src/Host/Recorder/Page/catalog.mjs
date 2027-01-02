// The host owns Windows files. Site cards are opaque navigation targets, never file names.
const ORIGINS = new Set(['haoduoyu', 'dedao', 'import']);
/** 来源听网站的。旧版网站不说，就按老办法分：得到大脑的归档算得到大脑，其余算好多鱼，不猜哪条是导入的。 */
export const originOf = c => ORIGINS.has(c?.origin) ? c.origin : c?.source === 'dedao' ? 'dedao' : 'haoduoyu';
const labelsOf = c => Array.isArray(c?.labels) ? [...new Set(c.labels.filter(name => typeof name === 'string' && name.trim()))].slice(0, 6) : [];
/** 兼容 F 接口的对象数组 [{label,existing,reason,score}]、完整响应信封 {suggestions,dismissed}、字符串数组及单字符串。 */
export function normalizeSuggestions(raw, dismissed = []) {
  const skip = new Set(Array.isArray(dismissed) ? dismissed.map(v => String(v || '').trim()).filter(Boolean) : []);
  if (raw && typeof raw === 'object' && !Array.isArray(raw) && Array.isArray(raw.dismissed)) {
    for (const d of raw.dismissed) { const s = String(d || '').trim(); if (s) skip.add(s); }
  }
  const source = raw && typeof raw === 'object' && !Array.isArray(raw) && Array.isArray(raw.suggestions)
    ? raw.suggestions : Array.isArray(raw) ? raw : raw ? [raw] : [];
  const out = [];
  for (const item of source) {
    const text = typeof item === 'string' ? item.trim()
      : item && typeof item === 'object' && typeof item.label === 'string' ? item.label.trim() : '';
    if (text && !skip.has(text) && !out.includes(text)) out.push(text);
  }
  return out;
}

const suggestionOf = (c, suggestions) => {
  const own = normalizeSuggestions(c?.label_suggestions ?? c?.label_suggestion);
  if (own.length) return own[0];
  const raw = suggestions && typeof suggestions === 'object' ? suggestions[c?.id] : null;
  const fromMap = normalizeSuggestions(raw);
  return fromMap[0] || '';
};

const suggestionsListOf = (c, suggestions) => {
  const own = normalizeSuggestions(c?.label_suggestions ?? c?.label_suggestion);
  if (own.length) return own;
  const raw = suggestions && typeof suggestions === 'object' ? suggestions[c?.id] : null;
  return normalizeSuggestions(raw);
};

export function beijingToday(now = new Date()) {
  const ms = (now instanceof Date ? now.getTime() : Number(now)) + 28800000;
  return new Date(ms).toISOString().slice(0, 10);
}

export function shiftIsoDate(isoDate, deltaDays) {
  const [y, m, d] = String(isoDate).split('-').map(Number);
  const dt = new Date(Date.UTC(y, m - 1, d + deltaDays));
  return dt.toISOString().slice(0, 10);
}

export function recentDiaryCutoff(days = 30, now = new Date()) {
  return shiftIsoDate(beijingToday(now), -(Math.max(1, days) - 1));
}

export function rowDay(row) {
  if (row?.isHistory && typeof row.month === 'string' && row.month.includes('待核')) return '';
  const d = String(row?.date || '');
  return /^\d{4}-\d{2}-\d{2}/.test(d) ? d.slice(0, 10) : '';
}

/** 将录音库搜索词与年月/待核条件映射为 /api/v1/history-recordings 查询参数（先筛选后分页）。 */
export function historyQueryParams(query = '', dateFilter = '') {
  const q = String(query || '').trim().slice(0, 200);
  if (dateFilter === 'pending') return {q, from: '', to: '', pending: true};
  if (/^\d{4}$/.test(dateFilter)) return {q, from: dateFilter + '-01-01', to: dateFilter + '-12-31', pending: false};
  if (/^\d{4}-\d{2}$/.test(dateFilter)) {
    const [y, m] = dateFilter.split('-').map(Number);
    const end = new Date(Date.UTC(y, m, 0)).toISOString().slice(0, 10);
    return {q, from: dateFilter + '-01', to: end, pending: false};
  }
  return {q, from: '', to: '', pending: false};
}

/** 旧响应保护：按递增 serial 过滤慢响应，防止覆盖新搜索结果或清空还原后的列表。 */
export function acceptHistoryResponse(activeSerial, responseSerial) {
  return Number.isInteger(activeSerial) && activeSerial > 0 && responseSerial === activeSerial;
}

export function catalog(local, items, suggestions = null) {
  const rows = local.map(r => ({...r, origin: 'haoduoyu', labels: [], canLabel: false, suggestion: '', listStatus:
    (r.unclassified || r.pendingUpload || !r.archived ? '本机 · ' : '') + r.status}));
  const byId = new Map(rows.map(r => [r.id, r]));
  const seen = new Set();
  for (const c of items) {
    if (!c || typeof c.id !== 'string' || !c.id || seen.has(c.id)) continue;
    seen.add(c.id);
    const uuid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/i;
    const match = c.source === 'desktop' && uuid.test(c.id) && byId.get(c.id.replaceAll('-', '').toLowerCase());
    if (match) {
      match.remote = c.id;
      match.labels = labelsOf(c);
      match.canLabel = c.can_label === true;
      match.suggestions = suggestionsListOf(c, suggestions);
      match.suggestion = match.suggestions[0] || '';
      if (!match.analysis) match.analysis = String(c.preview || '');
      continue;
    }
    const seconds = Math.floor(Number(c.duration_ms) / 1000);
    const from = originOf(c);
    const origin = c.localOnly ? '本机待传' : from === 'import' ? '导入' : from === 'history' ? '历史'
      : ({app:'手机', desktop:'电脑', web:'网页', dedao:'得到大脑'})[c.source] || '归档';
    const stamp = c.started_at ?? c.created_at;
    const time = typeof stamp === "number" ? stamp : Date.parse(stamp);
    const date = Number.isFinite(time) && Math.abs(time)<8e15 ? new Date(time + 28800000).toISOString().slice(0,16).replace('T',' ') : String(c.business_day || '');
    const sugList = suggestionsListOf(c, suggestions);
    rows.push({id:'site:'+c.id, remote:c.id, siteOnly:true, mode:c.mode, date, origin:from, labels:labelsOf(c), canLabel:c.can_label === true,
      suggestions:sugList, suggestion:sugList[0] || '',
      duration:seconds > 0 ? Math.floor(seconds/60)+':'+String(seconds%60).padStart(2,'0') : origin,
      title:String(c.title || c.preview || '录音'), analysis:String(c.preview || ''), transcript:'',
      pendingUpload:c.localOnly || c.status==='failed', unclassified:c.mode==='pending' || c.status==='unclassified',
      status:origin+' · '+(c.status_label || (c.status==='failed'?'失败，可重试':'查看详情'))});
  }
  return rows.sort((a,b)=>String(b.date || '').localeCompare(String(a.date || '')));
}

/** 历史录音按原录制日期和原始来源融入长录音；无日期的排在最后，保留日期待核标记。 */
export function mergeHistoryRows(baseRows, historyRows, suggestions = null, canLabelHistory = false) {
  if (!historyRows?.length) return baseRows;
  const merged = [...baseRows, ...historyRows.map(h => {
    const remote = h.remote || (h.play ? 'history:' + h.play : '');
    const sugList = suggestionsListOf({id: remote, label_suggestions: h.suggestions ?? h.label_suggestions ?? h.suggestion}, suggestions);
    return {
      ...h,
      mode: 'long',
      isHistory: true,
      remote,
      origin: originOf(h),
      labels: Array.isArray(h.labels) ? h.labels : [],
      canLabel: h.canLabel === true || (canLabelHistory && !!remote),
      suggestions: sugList,
      suggestion: sugList[0] || ''
    };
  })];
  return merged.sort((a, b) => {
    const da = rowDay(a), db = rowDay(b);
    if (da && db) return String(b.date || '').localeCompare(String(a.date || ''));
    if (da) return -1;
    if (db) return 1;
    return String(a.title || '').localeCompare(String(b.title || ''));
  });
}

/** 贴过的标签，用得多的在前。给列表上面那排筛选用。 */
export function labelNames(rows) {
  const used = new Map();
  for (const row of rows) for (const name of row.labels || []) used.set(name, (used.get(name) || 0) + 1);
  return [...used].sort((a, b) => b[1] - a[1]).map(([name]) => name);
}

export function tagCounts(rows, remoteFacets = null) {
  const used = new Map();
  let untagged = 0;
  for (const row of rows) {
    const labels = row.labels || [];
    if (!labels.length) untagged++;
    for (const name of labels) used.set(name, (used.get(name) || 0) + 1);
  }
  let total = rows.length;
  if (remoteFacets && typeof remoteFacets === 'object') {
    if (Number.isFinite(remoteFacets.total) && remoteFacets.total > total) total = remoteFacets.total;
    if (Number.isFinite(remoteFacets.untagged) && remoteFacets.untagged > untagged) untagged = remoteFacets.untagged;
    if (Array.isArray(remoteFacets.tags)) {
      for (const item of remoteFacets.tags) {
        const name = typeof item?.name === 'string' ? item.name.trim() : typeof item?.label === 'string' ? item.label.trim() : '';
        const count = Number(item?.count) || 0;
        if (name && count > (used.get(name) || 0)) used.set(name, count);
      }
    }
  }
  const tags = [...used].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0])).map(([name, count]) => ({name, count}));
  return {total, untagged, tags};
}

export function archiveSummary(rows, remoteFacets = null) {
  const byYear = new Map();
  let pendingCount = 0;
  for (const row of rows) {
    const day = rowDay(row);
    if (!day) { pendingCount++; continue; }
    const year = day.slice(0, 4), month = day.slice(0, 7);
    if (!byYear.has(year)) byYear.set(year, {year, count: 0, months: new Map()});
    const entry = byYear.get(year);
    entry.count++;
    entry.months.set(month, (entry.months.get(month) || 0) + 1);
  }
  if (remoteFacets && typeof remoteFacets === 'object') {
    if (Number.isFinite(remoteFacets.undated) && remoteFacets.undated > pendingCount) pendingCount = remoteFacets.undated;
    if (Array.isArray(remoteFacets.years)) {
      for (const y of remoteFacets.years) {
        const year = String(y?.year || '').slice(0, 4);
        const count = Number(y?.count) || 0;
        if (!/^\d{4}$/.test(year)) continue;
        if (!byYear.has(year)) byYear.set(year, {year, count, months: new Map()});
        else if (count > byYear.get(year).count) byYear.get(year).count = count;
      }
    }
    if (Array.isArray(remoteFacets.months)) {
      for (const m of remoteFacets.months) {
        const month = String(m?.month || '').slice(0, 7);
        const count = Number(m?.count) || 0;
        if (!/^\d{4}-\d{2}$/.test(month)) continue;
        const year = month.slice(0, 4);
        if (!byYear.has(year)) byYear.set(year, {year, count, months: new Map()});
        const entry = byYear.get(year);
        if (count > (entry.months.get(month) || 0)) entry.months.set(month, count);
      }
    }
  }
  const years = [...byYear.values()]
    .sort((a, b) => b.year.localeCompare(a.year))
    .map(y => ({
      year: y.year,
      count: y.count,
      months: [...y.months.entries()].sort((a, b) => b[0].localeCompare(a[0])).map(([month, count]) => ({month, count}))
    }));
  return {years, pendingCount};
}

// Keep unfinished audio reachable outside the two regular categories.
// from：只看这个来源（好多鱼 / 得到大脑 / 导入 / 历史）；label：只看贴了这个标签的。
export function libraryRows(rows, filter, query, from = '', label = '', options = {}) {
  const items = [], recovery = [];
  const {date = '', untagged = false, diaryCutoff = '', earlier = false} = options || {};
  const q = String(query || '').trim().toLocaleLowerCase();
  for (const row of rows) {
    const classified = !row.unclassified && ['diary','long'].includes(row.mode);
    if (!classified) {
      if (!filter && !q && !from && !label && !date && !untagged && (row.unclassified || row.canRetry || row.pendingUpload || row.failed ||
          (!row.siteOnly && !row.archived))) recovery.push(row);
      continue;
    }
    if (filter && row.mode !== filter) continue;
    if (from && (row.origin || 'haoduoyu') !== from) continue;
    if (untagged) {
      if ((row.labels || []).length > 0) continue;
    } else if (label && !(row.labels || []).includes(label)) {
      continue;
    }
    const day = rowDay(row);
    if (date === 'pending') {
      if (day) continue;
    } else if (date) {
      if (!day || !day.startsWith(date)) continue;
    } else if (filter === 'diary' && diaryCutoff && !earlier) {
      if (day && day < diaryCutoff) continue;
    }
    const haystack = [row.title, row.original, row.analysis, row.transcript, row.date, ...(row.labels || [])];
    if (q && !haystack.some(t => String(t ?? '').toLocaleLowerCase().includes(q))) continue;
    items.push(row);
  }
  return {items, recovery};
}
