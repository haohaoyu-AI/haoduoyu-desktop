// 网站上的「碎碎念」和「未来待办」：桌面端不把它们导入本机库（网站快照缺多标签和归档状态，导入会丢字段），
// 而是在主窗口和挂件里按只读条目显示。网站原样读取后缓存在本机，断网时显示上次读到的内容。
// 这些条目不可在本机编辑或删除，不进入写回队列；本机已有的记录（同一 id，或已关联的网站 id）不重复显示。
import {LOCAL_SCOPE} from './common.mjs';

const PREFIX = 'website-readonly-v1';
export const NOTES_KEY = JSON.stringify([LOCAL_SCOPE, PREFIX, 'notes']);
export const FUTURE_KEY = JSON.stringify([LOCAL_SCOPE, PREFIX, 'future']);
const BINDING_KEY = JSON.stringify([LOCAL_SCOPE, 'desktop-auto-todos-v1', 'binding']);
const ALIAS_PREFIX = JSON.stringify([LOCAL_SCOPE, 'future-website-id']).slice(0, -1) + ',';
const BUILTINS = ['生活', '工作'];
const KEEP_DAYS = 20;
// The same checks the notes list applies (core/note-entries-state.mjs): one odd website row must never make
// the whole local list unreadable, so such a row is left out here instead.
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;
const labelOk = value => text(value) && value.isWellFormed() && value === value.trim().normalize('NFC') &&
  [...value].length >= 1 && [...value].length <= 32 && !/[\u0000-\u001f\u007f]/.test(value);
const NOTES_PATH = /^\/note-entries\?(?:category=(life|work)&date=(\d{4}-\d{2}-\d{2})|date=(\d{4}-\d{2}-\d{2})&category=(life|work))$/;
const text = value => typeof value === 'string';
const stamp = value => text(value) && Number.isFinite(Date.parse(value));
const labelsOk = labels => Array.isArray(labels) && labels.every(labelOk) && new Set(labels).size === labels.length;

/** The list a read-only merge applies to: today's or one day's notes of one category, or the future list. */
export function mirrorTarget(path) {
  const notes = NOTES_PATH.exec(path);
  if (notes) return {kind: 'notes', category: notes[1] || notes[4], date: notes[2] || notes[3]};
  return path === '/unscheduled-todos' ? {kind: 'future'} : null;
}

/** Keep only complete, visible website rows; anything else is left out rather than shown half. */
export function checkedWebsiteNotes(value, category, date) {
  if (!value || value.category !== category || value.date !== date || !Array.isArray(value.entries)) return null;
  return value.entries.filter(row => row && UUID.test(row.id) && row.category === category && row.date === date &&
    text(row.text) && Number.isSafeInteger(row.version) && row.version >= 1 && !row.deleted && row.deleted_at == null &&
    stamp(row.created_at) && stamp(row.updated_at) && text(row.content_hash) && row.content_hash && labelsOk(row.labels ?? []))
    .slice(0, 200);
}
export function checkedWebsiteFuture(value) {
  if (!value || !Array.isArray(value.items)) return null;
  return value.items.filter(row => row && UUID.test(row.id) && text(row.text) && Number.isSafeInteger(row.version) &&
    !row.deleted && row.deleted_at == null).slice(0, 1000);
}

/** One website note in the shape the local list answers with for this labels protocol, never editable here. */
export function readOnlyNote(row, protocol) {
  const {labels = [], label, labels_version, ...rest} = row;
  const custom = row.category === 'life' ? labels.filter(name => !BUILTINS.includes(name)) : [];
  return {...rest, deleted: false, can_edit: false, website_only: true, labels_version: protocol,
    ...(protocol === 1 ? {label: custom[0] || null} : {labels: protocol === 3 ? labels : custom})};
}

/** Website ids that already have a desktop record: the same id, or a future to-do linked to its website copy. */
async function linkedFutureIds(tx, scope) {
  const linked = new Set();
  for (const row of await tx.getAll('meta'))
    if (row.key.startsWith(ALIAS_PREFIX) && row.value?.scope === scope && text(row.value.remote)) linked.add(row.value.remote);
  return linked;
}

/** Read what was cached for the bound website workspace. */
export async function readMirror(db, target) {
  return db.transaction(['meta'], 'readonly', async tx => {
    const scope = (await tx.get('meta', BINDING_KEY))?.value?.scope;
    if (!scope) return null;
    if (target.kind === 'notes') {
      const cached = (await tx.get('meta', NOTES_KEY))?.value;
      const day = cached?.scope === scope ? cached.days?.[target.date]?.[target.category] : null;
      return day ? {scope, rows: day.entries, fetchedAt: day.fetched_at} : {scope, rows: null, fetchedAt: 0};
    }
    const cached = (await tx.get('meta', FUTURE_KEY))?.value;
    const linked = await linkedFutureIds(tx, scope);
    return cached?.scope === scope ? {scope, rows: cached.items, fetchedAt: cached.fetched_at, linked} :
      {scope, rows: null, fetchedAt: 0, linked};
  });
}

/** Store a website answer. Resolves true when it differs from what was shown before. */
export async function saveMirror(db, scope, target, rows, now = Date.now()) {
  return db.transaction(['meta'], 'readwrite', async tx => {
    if ((await tx.get('meta', BINDING_KEY))?.value?.scope !== scope) return false;
    if (target.kind === 'notes') {
      const cached = (await tx.get('meta', NOTES_KEY))?.value;
      const days = cached?.scope === scope ? {...cached.days} : {};
      const before = days[target.date]?.[target.category]?.entries;
      days[target.date] = {...days[target.date], [target.category]: {entries: rows, fetched_at: now}};
      const keep = Object.keys(days).sort().slice(-KEEP_DAYS);
      await tx.put('meta', {key: NOTES_KEY, value: {scope, days: Object.fromEntries(keep.map(date => [date, days[date]]))}});
      return JSON.stringify(before ?? null) !== JSON.stringify(rows);
    }
    const before = (await tx.get('meta', FUTURE_KEY))?.value;
    await tx.put('meta', {key: FUTURE_KEY, value: {scope, items: rows, fetched_at: now}});
    return before?.scope !== scope || JSON.stringify(before.items) !== JSON.stringify(rows);
  });
}

/** Add the cached website rows that have no desktop record to a local list answer. */
export function mergeMirror(target, local, mirror, protocol = 3) {
  if (!mirror?.rows?.length || !local || typeof local !== 'object') return local;
  if (target.kind === 'notes') {
    if (!Array.isArray(local.entries) || local.date !== target.date || local.category !== target.category) return local;
    const ids = new Set(local.entries.map(row => row.id));
    const extra = mirror.rows.filter(row => !ids.has(row.id)).map(row => readOnlyNote(row, protocol));
    if (!extra.length) return local;
    const entries = [...local.entries, ...extra].sort((a, b) =>
      String(a.created_at).localeCompare(String(b.created_at)) || String(a.id).localeCompare(String(b.id))).slice(0, 200);
    return {...local, entries};
  }
  if (!Array.isArray(local.items)) return local;
  const ids = new Set(local.items.map(row => row.id));
  const extra = mirror.rows.filter(row => !ids.has(row.id) && !mirror.linked?.has(row.id))
    .map(row => ({...row, website_only: true}));
  return extra.length ? {...local, items: [...local.items, ...extra]} : local;
}

/**
 * The page side: answers list reads from the cache at once, and refreshes the cache from the website in the
 * background (after each sync round, when the connection returns, and when a list is older than a minute).
 * `changed` is told which list changed so the open view and the widget re-read it.
 */
export function createWebsiteMirror({db, request, boundScope, offline = () => false, changed = () => {},
  now = () => Date.now(), today}) {
  const flights = new Map();
  const FRESH = 60_000;
  const keyOf = target => target.kind === 'notes' ? target.category + ':' + target.date : 'future';
  function refresh(target, {force = false, fetchedAt = 0} = {}) {
    if (offline()) return Promise.resolve(false);
    if (!force && now() - fetchedAt < FRESH) return Promise.resolve(false);
    const key = keyOf(target);
    if (flights.has(key)) return flights.get(key);
    const flight = (async () => {
      const scope = await boundScope();
      if (!scope) return false;
      const path = target.kind === 'notes' ? '/note-entries?category=' + target.category + '&date=' + target.date : '/unscheduled-todos';
      let rows;
      try {
        const value = await request(scope, 'GET', path);
        rows = target.kind === 'notes' ? checkedWebsiteNotes(value, target.category, target.date) : checkedWebsiteFuture(value);
      } catch { return false; }
      if (!rows) return false;
      const store = await db();
      if (!await saveMirror(store, scope, target, rows, now())) return false;
      changed(target);
      return true;
    })().finally(() => flights.delete(key));
    flights.set(key, flight);
    return flight;
  }
  async function merge(path, result, options = {}) {
    const target = mirrorTarget(path);
    if (!target || (options.method ?? 'GET') !== 'GET' || options.websiteMirror === false) return result;
    const header = Object.entries(options.headers || {}).find(([name]) => name.toLowerCase() === 'x-note-labels-version')?.[1];
    const protocol = Number(header || 3);
    let mirror = null;
    try { mirror = await readMirror(await db(), target); } catch { return result; }
    if (mirror) void refresh(target, {fetchedAt: mirror.fetchedAt});
    const merged = options.envelope && result && typeof result === 'object' && 'data' in result
      ? {...result, data: mergeMirror(target, result.data, mirror, protocol)} : mergeMirror(target, result, mirror, protocol);
    return merged;
  }
  /** Today's notes (for the widget) and the future list, refreshed together. */
  function refreshAll(force = false) {
    const day = today();
    return Promise.all([
      refresh({kind: 'notes', category: 'life', date: day}, {force}),
      refresh({kind: 'notes', category: 'work', date: day}, {force}),
      refresh({kind: 'future'}, {force}),
    ]).then(results => results.some(Boolean));
  }
  return {merge, refresh, refreshAll};
}
