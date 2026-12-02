import test from 'node:test';
import assert from 'node:assert/strict';
import {createMemoryDB} from '../frontend/web/offline/db.mjs';
import {LOCAL_SCOPE} from '../frontend/web/local/common.mjs';
import {createWebsiteMirror, mergeMirror, mirrorTarget, readMirror, checkedWebsiteNotes} from '../frontend/web/local/website-readonly.mjs';

// Website 碎碎念 and 未来待办 are shown read-only on the desktop, never imported or written back. Synthetic data only.
const SCOPE = 'd'.repeat(64);
const DAY = '2026-12-02';
const BINDING = JSON.stringify([LOCAL_SCOPE, 'desktop-auto-todos-v1', 'binding']);
const uuid = n => '20000000-0000-4000-8000-' + String(n).padStart(12, '0');
const note = (n, category = 'life', extra = {}) => ({id: uuid(n), category, date: DAY, text: '网站碎碎念 ' + n, version: 1, change_seq: n,
  created_at: `2026-12-02T0${n}:00:00.000Z`, updated_at: `2026-12-02T0${n}:00:00.000Z`, deleted_at: null, labels_version: 3,
  labels: category === 'life' ? ['生活', '读书'] : ['工作'], deleted: false, can_edit: true, content_hash: 'h' + n, ...extra});

function website() {
  const site = {online: true, notes: [note(1), note(2, 'work')], future: [{id: uuid(7), text: '网站未来待办', version: 1, completed: false}], requests: []};
  site.request = async (scope, method, path) => {
    site.requests.push([method, path]);
    if (!site.online) throw Object.assign(new Error('NETWORK_UNAVAILABLE'), {code: 'NETWORK_UNAVAILABLE'});
    assert.equal(scope, SCOPE);
    assert.equal(method, 'GET');
    const list = /^\/note-entries\?category=(life|work)&date=(.+)$/.exec(path);
    if (list) return {category: list[1], date: list[2], labels_version: 3, can_edit: true,
      entries: site.notes.filter(row => row.category === list[1] && row.date === list[2])};
    if (path === '/unscheduled-todos') return {items: site.future};
    throw Object.assign(new Error('ROUTE_DENIED'), {status: 400});
  };
  return site;
}

async function desk(site, {bound = SCOPE} = {}) {
  const memory = createMemoryDB(), changes = [];
  if (bound) await memory.transaction(['meta'], 'readwrite', tx => tx.put('meta', {key: BINDING, value: {scope: bound}}));
  let offline = false, clock = Date.parse('2026-12-02T08:00:00Z');
  const mirror = createWebsiteMirror({db: async () => memory, request: site.request, boundScope: async () => bound,
    offline: () => offline, changed: target => changes.push(target.kind + (target.category ? ':' + target.category : '')),
    now: () => clock, today: () => DAY});
  return {memory, mirror, changes, setOffline: value => { offline = value; }, tick: ms => { clock += ms; }};
}
const localNotes = (entries = []) => ({date: DAY, category: 'life', labels_version: 3, entries, can_edit: true});

test('website notes and future to-dos are cached and shown read-only next to local records', async () => {
  const site = website(), d = await desk(site);
  assert.equal(await d.mirror.refreshAll(true), true);
  assert.deepEqual(d.changes.sort(), ['future', 'notes:life', 'notes:work']);
  const shown = await d.mirror.merge('/note-entries?category=life&date=' + DAY, localNotes([{...note(3), text: '本机碎碎念'}]),
    {headers: {'X-Note-Labels-Version': '3'}});
  assert.deepEqual(shown.entries.map(row => row.text), ['网站碎碎念 1', '本机碎碎念']);
  const web = shown.entries[0];
  assert.equal(web.can_edit, false); assert.equal(web.website_only, true); assert.deepEqual(web.labels, ['生活', '读书']);
  assert.equal(shown.can_edit, true, 'the day stays writable for the desktop’s own notes');
  const future = await d.mirror.merge('/unscheduled-todos', {items: []});
  assert.deepEqual(future.items.map(row => [row.text, row.website_only]), [['网站未来待办', true]]);
  // Nothing is ever written to the website, and nothing enters the local records.
  assert.ok(site.requests.every(([method]) => method === 'GET'));
  const entities = await d.memory.transaction(['entities'], 'readonly', tx => tx.getAll('entities'));
  assert.equal(entities.length, 0);
});

test('a record the desktop already has is not shown twice: the same id, or a linked future copy', async () => {
  const site = website(), d = await desk(site);
  await d.mirror.refreshAll(true);
  const same = await d.mirror.merge('/note-entries?category=life&date=' + DAY, localNotes([{...note(1), text: '本机改过的同一条'}]), {});
  assert.deepEqual(same.entries.map(row => row.text), ['本机改过的同一条']);
  await d.memory.transaction(['meta'], 'readwrite', tx => tx.put('meta', {
    key: JSON.stringify([LOCAL_SCOPE, 'future-website-id', 'local-1']), value: {scope: SCOPE, local: 'local-1', remote: uuid(7)}}));
  const linked = await d.mirror.merge('/unscheduled-todos', {items: [{id: 'local-1', text: '本机的那条', version: 2}]});
  assert.deepEqual(linked.items.map(row => row.text), ['本机的那条']);
});

test('older labels protocols get the shape the local list uses; the widget reads date-first paths', () => {
  const target = mirrorTarget('/note-entries?date=' + DAY + '&category=life');
  assert.deepEqual(target, {kind: 'notes', category: 'life', date: DAY});
  const mirror = {rows: [note(1)]};
  assert.equal(mergeMirror(target, localNotes(), mirror, 1).entries[0].label, '读书');
  assert.deepEqual(mergeMirror(target, localNotes(), mirror, 2).entries[0].labels, ['读书']);
  assert.equal(mirrorTarget('/note-entries/labels'), null);
  assert.equal(mirrorTarget('/unscheduled-todos/' + uuid(1)), null);
});

test('rows the notes list would reject are left out instead of breaking the list', () => {
  const rows = checkedWebsiteNotes({category: 'life', date: DAY, entries: [
    note(1), note(2, 'life', {id: 'not-a-uuid'}), note(3, 'life', {labels: [' 空格']}), note(4, 'life', {deleted: true}),
    note(5, 'life', {date: '2026-12-01'}), note(6, 'life', {content_hash: ''}),
  ]}, 'life', DAY);
  assert.deepEqual(rows.map(row => row.text), ['网站碎碎念 1']);
  assert.equal(checkedWebsiteNotes({category: 'work', date: DAY, entries: []}, 'life', DAY), null);
});

test('offline the last website answer stays on screen; the next answer replaces it after reconnecting', async () => {
  const site = website(), d = await desk(site);
  await d.mirror.refreshAll(true);
  d.setOffline(true); site.online = false;
  site.notes.push(note(5));
  assert.equal(await d.mirror.refreshAll(true), false);
  let shown = await d.mirror.merge('/note-entries?category=life&date=' + DAY, localNotes(), {});
  assert.deepEqual(shown.entries.map(row => row.text), ['网站碎碎念 1']);
  d.setOffline(false); site.online = true; d.changes.length = 0;
  assert.equal(await d.mirror.refreshAll(true), true);
  assert.deepEqual(d.changes, ['notes:life']);
  shown = await d.mirror.merge('/note-entries?category=life&date=' + DAY, localNotes(), {});
  assert.deepEqual(shown.entries.map(row => row.text), ['网站碎碎念 1', '网站碎碎念 5']);
});

test('a list read starts a background refresh only when its copy is old; the 与网站核对 dialog sees local records only', async () => {
  const site = website(), d = await desk(site);
  await d.mirror.merge('/note-entries?category=life&date=' + DAY, localNotes(), {});
  await new Promise(resolve => setTimeout(resolve, 0));
  await new Promise(resolve => setTimeout(resolve, 0));
  const first = site.requests.length;
  assert.ok(first >= 1, 'a missing copy is fetched');
  await d.mirror.merge('/note-entries?category=life&date=' + DAY, localNotes(), {});
  await new Promise(resolve => setTimeout(resolve, 0));
  assert.equal(site.requests.length, first, 'a fresh copy is not fetched again');
  const own = await d.mirror.merge('/note-entries?category=life&date=' + DAY, localNotes(), {websiteMirror: false});
  assert.deepEqual(own.entries, []);
});

test('another website workspace never shows this cache, and nothing is fetched before the workspace is bound', async () => {
  const site = website(), d = await desk(site);
  await d.mirror.refreshAll(true);
  await d.memory.transaction(['meta'], 'readwrite', tx => tx.put('meta', {key: BINDING, value: {scope: 'e'.repeat(64)}}));
  const mirror = await readMirror(d.memory, {kind: 'notes', category: 'life', date: DAY});
  assert.equal(mirror.rows, null);
  const unbound = await desk(website(), {bound: null});
  assert.equal(await unbound.mirror.refreshAll(true), false);
});
