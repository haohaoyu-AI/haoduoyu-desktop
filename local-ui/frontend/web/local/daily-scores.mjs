// 「今日打分」 lives on the website. The desktop keeps the last answer for each day and month, so the
// score panel never locks when the website cannot be reached, and a queue of scores given offline.
// The queue is sent when the website answers again, with the website's version check (PUT carries the
// version that was read and a save_id): a score changed elsewhere in the meantime is never overwritten.
import {LOCAL_SCOPE} from './common.mjs';

const PREFIX = 'daily-scores-v1';
const QUEUE = JSON.stringify([LOCAL_SCOPE, PREFIX, 'queue']);
const dayKey = date => JSON.stringify([LOCAL_SCOPE, PREFIX, 'day', date]);
const monthKey = month => JSON.stringify([LOCAL_SCOPE, PREFIX, 'month', month]);
const DAY = /^\/daily-scores\?date=(\d{4}-\d{2}-\d{2})$/, MONTH = /^\/daily-scores\?month=(\d{4}-\d{2})$/;
const SAVE = /^\/daily-scores\/(\d{4}-\d{2}-\d{2})$/;
const NETWORK_CODES = new Set(['NETWORK_UNAVAILABLE', 'WORKSPACE_UNAVAILABLE', 'DESKTOP_SCOPE_PENDING', 'DESKTOP_REQUEST_TIMEOUT']);

/** True for "the website did not answer", as opposed to an answer that refused the request. */
export function unreachable(error) {
  return NETWORK_CODES.has(error?.message) || NETWORK_CODES.has(error?.code) ||
    [502, 503, 504].includes(error?.status);
}

export function createDailyScores({db, request, boundScope, offline = () => false, notify = () => {},
  uuid = () => crypto.randomUUID(), now = () => Date.now()}) {
  let flushing = null;
  async function load(key) {
    const store = await db();
    return (await store.transaction(['meta'], 'readonly', tx => tx.get('meta', key)))?.value ?? null;
  }
  async function save(key, value) {
    const store = await db();
    await store.transaction(['meta'], 'readwrite', tx => tx.put('meta', {key, value}));
  }
  async function queue() { return (await load(QUEUE))?.entries ?? {}; }
  async function send(method, path, body) {
    const scope = await boundScope();
    if (!scope) throw Object.assign(new Error('DESKTOP_SCOPE_PENDING'), {code:'DESKTOP_SCOPE_PENDING'});
    return request(scope, method, path, body);
  }
  const shown = (data, entry) => entry ? {...data, score:entry.score, pending:true, can_edit:true} : data;

  async function readDay(date, path) {
    const entry = (await queue())[date];
    if (!offline()) {
      try {
        const data = await send('GET', path);
        await save(dayKey(date), {date, score:data.score ?? null, version:data.version || 0,
          updated_at:data.updated_at ?? null, can_edit:data.can_edit !== false});
        if (entry) void flush();
        return shown(data, entry);
      } catch (error) { if (!unreachable(error)) throw error; }
    }
    // Offline the panel stays usable: the last known score (or none), and scoring goes to the queue.
    const known = await load(dayKey(date));
    return shown({date, score:known?.score ?? null, version:known?.version ?? 0, updated_at:known?.updated_at ?? null,
      can_edit:known?.can_edit !== false, offline:true}, entry);
  }

  async function readMonth(month, path) {
    const entries = Object.values(await queue()).filter(entry => entry.date.startsWith(month + '-'));
    let data = null;
    if (!offline()) {
      try {
        data = await send('GET', path);
        if (data?.month === month && Array.isArray(data.items)) await save(monthKey(month), {month, items:data.items});
      } catch (error) { if (!unreachable(error)) throw error; }
    }
    data ??= {month, items:(await load(monthKey(month)))?.items ?? [], offline:true};
    if (!entries.length) return data;
    const items = new Map((data.items || []).map(item => [item.date, item]));
    for (const entry of entries) items.set(entry.date, {...items.get(entry.date), date:entry.date, score:entry.score, pending:true});
    return {...data, items:[...items.values()].sort((a, b) => a.date.localeCompare(b.date))};
  }

  async function queueScore(date, body) {
    const store = await db(), scope = await boundScope() || '';
    const entry = await store.transaction(['meta'], 'readwrite', async tx => {
      const entries = (await tx.get('meta', QUEUE))?.value?.entries ?? {};
      const earlier = entries[date];
      // The first offline score keeps the version it was based on; later ones for the same day replace it.
      const next = {date, score:body.score, base_version:earlier ? earlier.base_version : body.version || 0,
        save_id:earlier?.score === body.score ? earlier.save_id : body.save_id || uuid(),
        previous:earlier && earlier.score !== body.score ? {score:earlier.score, version:earlier.base_version, save_id:earlier.save_id} : earlier?.previous ?? null,
        scope:earlier?.scope || scope, queued_at:new Date(now()).toISOString()};
      await tx.put('meta', {key:QUEUE, value:{entries:{...entries, [date]:next}}});
      return next;
    });
    notify({kind:'queued', date, score:entry.score});
    return {date, score:entry.score, version:entry.base_version, updated_at:null, can_edit:true, queued:true};
  }

  async function write(date, body) {
    if (!(await queue())[date] && !offline()) {
      try {
        const saved = await send('PUT', '/daily-scores/' + date, body);
        await save(dayKey(date), {date, score:saved.score, version:saved.version, updated_at:saved.updated_at ?? null, can_edit:true});
        return saved;
      } catch (error) { if (!unreachable(error)) throw error; }
    }
    const result = await queueScore(date, body);
    void flush();
    return result;
  }

  /** Remove a sent entry, unless it was replaced by a newer offline score meanwhile. */
  async function settle(entry, current) {
    const store = await db();
    await store.transaction(['meta'], 'readwrite', async tx => {
      const entries = {...((await tx.get('meta', QUEUE))?.value?.entries ?? {})};
      if (entries[entry.date]?.save_id === entry.save_id) delete entries[entry.date];
      await tx.put('meta', {key:QUEUE, value:{entries}});
      if (current) await tx.put('meta', {key:dayKey(entry.date), value:{date:entry.date, score:current.score ?? null,
        version:current.version || 0, updated_at:current.updated_at ?? null, can_edit:current.can_edit !== false}});
    });
  }

  async function rebase(entry, version) {
    const store = await db();
    return store.transaction(['meta'], 'readwrite', async tx => {
      const entries = (await tx.get('meta', QUEUE))?.value?.entries ?? {};
      if (entries[entry.date]?.save_id !== entry.save_id) return null;
      const next = {...entry, base_version:version, save_id:uuid(), previous:null};
      await tx.put('meta', {key:QUEUE, value:{entries:{...entries, [entry.date]:next}}});
      return next;
    });
  }

  async function sendOne(scope, entry, rebased = false) {
    const body = {score:entry.score, version:entry.base_version, save_id:entry.save_id};
    try {
      const saved = await request(scope, 'PUT', '/daily-scores/' + entry.date, body);
      await settle(entry, saved);
      notify({kind:'synced', date:entry.date, score:saved.score});
      return true;
    } catch (error) {
      if ([400, 404, 410, 422].includes(error.status)) {
        // The website refused this score for good (for example an invalid day): say so, keep nothing silently.
        await settle(entry, null);
        notify({kind:'rejected', date:entry.date, score:entry.score, status:error.status});
        return true;
      }
      // Offline, rate limited, a server error or a permission check: keep the score and try again later.
      if (error.status !== 409) return false;
    }
    // Version conflict: look at what the website has now.
    const current = await request(scope, 'GET', '/daily-scores?date=' + entry.date);
    if (current.score === entry.score) {
      await settle(entry, current);
      notify({kind:'synced', date:entry.date, score:current.score});
      return true;
    }
    // One of this queue's own earlier tries reached the website before its answer was lost: last one wins.
    if (!rebased && current.version === entry.base_version + 1 && entry.previous?.score === current.score) {
      try {
        // A matching score alone cannot distinguish our lost reply from another device's edit.
        // Replaying the exact request succeeds only with its receipt at this website version.
        const receipt = await request(scope, 'PUT', '/daily-scores/' + entry.date, entry.previous);
        if (receipt.version === current.version && receipt.score === current.score) {
          const next = await rebase(entry, current.version);
          return next ? sendOne(scope, next, true) : true;
        }
      } catch (error) { if (error.status !== 409) throw error; }
    }
    // Changed elsewhere since the offline score was given: keep the website's score and say so.
    await settle(entry, current);
    notify({kind:'conflict', date:entry.date, score:entry.score, website:current.score ?? null});
    return true;
  }

  /** Send the queue. Resolves false while the website still cannot be reached. */
  function flush() {
    if (flushing) return flushing;
    flushing = (async () => {
      if (offline()) return false;
      const bound = await boundScope();
      if (!bound) return false;
      for (const date of Object.keys(await queue()).sort()) {
        // Read each entry just before sending it: a newer offline score may have replaced it meanwhile.
        const entry = (await queue())[date];
        if (!entry) continue;
        const scope = entry.scope || bound;
        try { if (!await sendOne(scope, entry)) return false; }
        catch (error) {
          if (unreachable(error) || error.status === 429 || error.status >= 500) return false;
          if (error.status === 412) {
            await settle(entry, null);
            notify({kind:'rejected', date:entry.date, score:entry.score, status:412});
            continue;
          }
          return false;
        }
      }
      // Another save may have replaced an in-flight entry or added a date.
      return Object.keys(await queue()).length === 0;
    })().finally(() => { flushing = null; });
    return flushing;
  }

  async function handle(path, options = {}) {
    const method = options.method || 'GET';
    let match;
    if (method === 'GET' && (match = DAY.exec(path))) return readDay(match[1], path);
    if (method === 'GET' && (match = MONTH.exec(path))) return readMonth(match[1], path);
    if (method === 'PUT' && (match = SAVE.exec(path))) return write(match[1], options.body);
    return send(method, path, options.body);
  }

  return {handle, flush, queued:async () => Object.values(await queue()), idle:() => flushing ?? Promise.resolve(true)};
}
