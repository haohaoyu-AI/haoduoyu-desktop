// The host owns Windows files. Site cards are opaque navigation targets, never file names.
const ORIGINS = new Set(['haoduoyu', 'dedao', 'import']);
/** 来源听网站的。旧版网站不说，就按老办法分：得到大脑的归档算得到大脑，其余算好多鱼，不猜哪条是导入的。 */
export const originOf = c => ORIGINS.has(c?.origin) ? c.origin : c?.source === 'dedao' ? 'dedao' : 'haoduoyu';
const labelsOf = c => Array.isArray(c?.labels) ? [...new Set(c.labels.filter(name => typeof name === 'string' && name.trim()))].slice(0, 6) : [];
export function catalog(local, items) {
  const rows = local.map(r => ({...r, origin: 'haoduoyu', labels: [], canLabel: false, listStatus:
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
      if (!match.analysis) match.analysis = String(c.preview || '');
      continue;
    }
    const seconds = Math.floor(Number(c.duration_ms) / 1000);
    const from = originOf(c);
    const origin = c.localOnly ? '本机待传' : from === 'import' ? '导入' : ({app:'手机', desktop:'电脑', web:'网页', dedao:'得到大脑'})[c.source] || '归档';
    const stamp = c.started_at ?? c.created_at;
    const time = typeof stamp === "number" ? stamp : Date.parse(stamp);
    const date = Number.isFinite(time) && Math.abs(time)<8e15 ? new Date(time + 28800000).toISOString().slice(0,16).replace('T',' ') : String(c.business_day || '');
    rows.push({id:'site:'+c.id, remote:c.id, siteOnly:true, mode:c.mode, date, origin:from, labels:labelsOf(c), canLabel:c.can_label === true,
      duration:seconds > 0 ? Math.floor(seconds/60)+':'+String(seconds%60).padStart(2,'0') : origin,
      title:String(c.title || c.preview || '录音'), analysis:String(c.preview || ''), transcript:'',
      pendingUpload:c.localOnly || c.status==='failed', unclassified:c.mode==='pending' || c.status==='unclassified',
      status:origin+' · '+(c.status_label || (c.status==='failed'?'失败，可重试':'查看详情'))});
  }
  return rows.sort((a,b)=>b.date.localeCompare(a.date));
}

/** 贴过的标签，用得多的在前。给列表上面那排筛选用。 */
export function labelNames(rows) {
  const used = new Map();
  for (const row of rows) for (const name of row.labels || []) used.set(name, (used.get(name) || 0) + 1);
  return [...used].sort((a, b) => b[1] - a[1]).map(([name]) => name);
}

// Keep unfinished audio reachable outside the two regular categories.
// from：只看这个来源（好多鱼 / 得到大脑 / 导入）；label：只看贴了这个标签的。
export function libraryRows(rows, filter, query, from = '', label = '') {
  const items = [], recovery = [];
  for (const row of rows) {
    const classified = !row.unclassified && ['diary','long'].includes(row.mode);
    if (!classified) {
      if (!filter && !query && !from && !label && (row.unclassified || row.canRetry || row.pendingUpload || row.failed ||
          (!row.siteOnly && !row.archived))) recovery.push(row);
      continue;
    }
    if (filter && row.mode !== filter) continue;
    if (from && (row.origin || 'haoduoyu') !== from) continue;
    if (label && !(row.labels || []).includes(label)) continue;
    if ([row.title,row.analysis,row.transcript,row.date].some(t => String(t ?? '').toLocaleLowerCase().includes(query))) items.push(row);
  }
  return {items, recovery};
}
