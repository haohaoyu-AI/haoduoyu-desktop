import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import {execFileSync} from 'node:child_process';
import {fileURLToPath} from 'node:url';
import {createMemoryDB} from '../frontend/web/offline/db.mjs';
import {createDailyScores, unreachable} from '../frontend/web/local/daily-scores.mjs';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const SCOPE = 'c'.repeat(64);
const DAY = '2026-12-02';

// A synthetic website with the real daily-scores rules: PUT carries the version it read and a save_id;
// a stale version is a 409, a repeated save_id with the same body is replayed. No production data.
function website() {
  const site = {online: true, scores: new Map(), saves: new Map(), requests: []};
  site.request = async (scope, method, route, body) => {
    site.requests.push([method, route, body]);
    if (!site.online) throw Object.assign(new Error('NETWORK_UNAVAILABLE'), {status: undefined});
    assert.equal(scope, SCOPE);
    const day = /^\/daily-scores\?date=(.+)$/.exec(route);
    if (method === 'GET' && day) {
      const row = site.scores.get(day[1]);
      return {date: day[1], score: row?.score ?? null, version: row?.version ?? 0, updated_at: null, can_edit: true};
    }
    const month = /^\/daily-scores\?month=(.+)$/.exec(route);
    if (method === 'GET' && month) return {month: month[1], items: [...site.scores].filter(([date]) => date.startsWith(month[1]))
      .map(([date, row]) => ({date, score: row.score, version: row.version}))};
    const put = /^\/daily-scores\/(.+)$/.exec(route);
    if (method === 'PUT' && put) {
      const row = site.scores.get(put[1]) ?? {score: null, version: 0};
      const replay = site.saves.get(body.save_id);
      if (replay) {
        if (replay.score !== body.score || replay.base !== body.version) throw Object.assign(new Error('WORKSPACE_HTTP'), {status: 409});
        return {date: put[1], score: row.score, version: row.version, can_edit: true};
      }
      if (row.version !== body.version) throw Object.assign(new Error('WORKSPACE_HTTP'), {status: 409});
      const next = {score: body.score, version: row.version + 1};
      site.scores.set(put[1], next); site.saves.set(body.save_id, {score: body.score, base: body.version});
      return {date: put[1], ...next, can_edit: true};
    }
    throw Object.assign(new Error('ROUTE_DENIED'), {status: 400});
  };
  return site;
}

function desk(site, {bound = SCOPE} = {}) {
  const memory = createMemoryDB(), notices = [];
  let scope = bound, ids = 0;
  const scores = createDailyScores({db: async () => memory, request: site.request, boundScope: async () => scope,
    notify: event => notices.push(event), uuid: () => '00000000-0000-4000-8000-' + String(++ids).padStart(12, '0')});
  return {scores, notices, bind: value => { scope = value; }};
}
const saveId = n => '10000000-0000-4000-8000-' + String(n).padStart(12, '0');

test('offline the score panel stays usable: last known score, editable, no thrown error', async () => {
  const site = website(), {scores} = desk(site);
  site.scores.set(DAY, {score: 6, version: 2});
  assert.equal((await scores.handle('/daily-scores?date=' + DAY)).score, 6);
  site.online = false;
  const offline = await scores.handle('/daily-scores?date=' + DAY);
  assert.deepEqual([offline.score, offline.version, offline.can_edit, offline.offline], [6, 2, true, true]);
  const unknownDay = await scores.handle('/daily-scores?date=2026-12-01');
  assert.deepEqual([unknownDay.score, unknownDay.version, unknownDay.can_edit], [null, 0, true]);
});

test('a score given offline is queued, shown, and sent with its version once the website answers', async () => {
  const site = website(), {scores, notices} = desk(site);
  site.scores.set(DAY, {score: 4, version: 1});
  await scores.handle('/daily-scores?date=' + DAY);
  site.online = false;
  const saved = await scores.handle('/daily-scores/' + DAY, {method: 'PUT', body: {score: 8, version: 1, save_id: saveId(1)}});
  assert.deepEqual([saved.score, saved.queued, saved.can_edit], [8, true, true]);
  await scores.idle();
  assert.equal(await scores.flush(), false, 'still offline: nothing is lost or dropped');
  assert.equal((await scores.queued()).length, 1);
  const shown = await scores.handle('/daily-scores?date=' + DAY);
  assert.deepEqual([shown.score, shown.pending], [8, true]);
  const month = await scores.handle('/daily-scores?month=2026-12');
  assert.deepEqual(month.items.map(item => [item.date, item.score, Boolean(item.pending)]), [[DAY, 8, true]]);
  site.online = true;
  assert.equal(await scores.flush(), true);
  assert.deepEqual(site.scores.get(DAY), {score: 8, version: 2});
  const put = site.requests.filter(([method]) => method === 'PUT').at(-1);
  assert.deepEqual(put[2], {score: 8, version: 1, save_id: saveId(1)});
  assert.equal((await scores.queued()).length, 0);
  assert.deepEqual(notices.map(event => event.kind), ['queued', 'synced']);
});

test('several offline scores for one day keep the first version; the last choice is sent', async () => {
  const site = website(), {scores} = desk(site);
  site.online = false;
  await scores.handle('/daily-scores/' + DAY, {method: 'PUT', body: {score: 3, version: 0, save_id: saveId(1)}});
  await scores.idle();
  await scores.handle('/daily-scores/' + DAY, {method: 'PUT', body: {score: 9, version: 0, save_id: saveId(2)}});
  await scores.idle();
  const [entry] = await scores.queued();
  assert.deepEqual([entry.score, entry.base_version, entry.save_id, entry.previous], [9, 0, saveId(2), {score:3, version:0, save_id:saveId(1)}]);
  site.online = true;
  assert.equal(await scores.flush(), true);
  assert.deepEqual(site.scores.get(DAY), {score: 9, version: 1});
});

test('a score changed elsewhere meanwhile is kept, and the owner is told', async () => {
  const site = website(), {scores, notices} = desk(site);
  site.online = false;
  await scores.handle('/daily-scores/' + DAY, {method: 'PUT', body: {score: 7, version: 0, save_id: saveId(1)}});
  await scores.idle();
  site.online = true;
  site.scores.set(DAY, {score: 5, version: 1}); // the website or phone scored the day first
  assert.equal(await scores.flush(), true);
  assert.deepEqual(site.scores.get(DAY), {score: 5, version: 1}, 'never overwritten');
  assert.deepEqual(notices.at(-1), {kind: 'conflict', date: DAY, score: 7, website: 5});
  assert.equal((await scores.queued()).length, 0);
  assert.equal((await scores.handle('/daily-scores?date=' + DAY)).score, 5);
});

test('an earlier try whose answer was lost does not count as someone else’s change', async () => {
  const site = website(), {scores, notices} = desk(site);
  site.online = false;
  await scores.handle('/daily-scores/' + DAY, {method: 'PUT', body: {score: 6, version: 0, save_id: saveId(1)}});
  await scores.idle();
  // The first try reached the website; its answer never came back. Then the owner changed the score.
  site.scores.set(DAY, {score: 6, version: 1});
  site.saves.set(saveId(1), {score:6, base:0});
  await scores.handle('/daily-scores/' + DAY, {method: 'PUT', body: {score: 7, version: 0, save_id: saveId(2)}});
  await scores.idle();
  site.online = true;
  assert.equal(await scores.flush(), true);
  assert.deepEqual(site.scores.get(DAY), {score: 7, version: 2});
  assert.equal(notices.at(-1).kind, 'synced');
});

test('another device choosing an earlier local score is still a version conflict', async () => {
  const site = website(), {scores, notices} = desk(site);
  site.online = false;
  for (const score of [6, 7]) {
    await scores.handle('/daily-scores/' + DAY, {method:'PUT', body:{score, version:0, save_id:saveId(score)}});
    await scores.idle();
  }
  site.scores.set(DAY, {score:6, version:1});
  site.online = true;
  await scores.flush();
  assert.deepEqual(site.scores.get(DAY), {score:6, version:1});
  assert.equal(notices.at(-1).kind, 'conflict');
});

test('a fresh offline install scores before the website workspace is bound and sends it afterwards', async () => {
  const site = website(), {scores, bind} = desk(site, {bound: ''});
  site.online = false;
  const empty = await scores.handle('/daily-scores?date=' + DAY);
  assert.deepEqual([empty.score, empty.can_edit], [null, true]);
  assert.equal((await scores.handle('/daily-scores/' + DAY, {method: 'PUT', body: {score: 8, version: 0, save_id: saveId(1)}})).queued, true);
  await scores.idle();
  site.online = true;
  assert.equal(await scores.flush(), false, 'waits for the workspace binding');
  bind(SCOPE);
  assert.equal(await scores.flush(), true);
  assert.deepEqual(site.scores.get(DAY), {score: 8, version: 1});
});

test('online answers that refuse a score still reach the page; timeouts and gateways count as offline', async () => {
  const site = website(), {scores} = desk(site);
  site.scores.set(DAY, {score: 2, version: 3});
  await assert.rejects(scores.handle('/daily-scores/' + DAY, {method: 'PUT', body: {score: 4, version: 1, save_id: saveId(1)}}),
    error => error.status === 409);
  assert.equal((await scores.queued()).length, 0);
  assert.ok(unreachable(Object.assign(new Error('连接超时'), {code: 'DESKTOP_REQUEST_TIMEOUT'})));
  assert.ok(unreachable(Object.assign(new Error('DESKTOP_SYNC_HTTP'), {status: 504})));
  assert.ok(!unreachable(Object.assign(new Error('WORKSPACE_HTTP'), {status: 403})));
});

// esbuild may print non-ASCII text as \\u escapes; match either form.
const loose = text => new RegExp([...text].map(c => c.charCodeAt(0) < 128 ? c.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
  : '(?:' + c + '|\\\\u' + c.charCodeAt(0).toString(16).padStart(4, '0') + ')').join(''), 'i');

test('the built page keeps the score panel open and re-reads it after a reconnect', async t => {
  const temp = await fs.mkdtemp(path.join(os.tmpdir(), 'desktop-score-'));
  t.after(() => fs.rm(temp, {recursive:true, force:true}));
  const target = path.join(temp, 'preview');
  execFileSync(process.execPath, [path.join(root, 'scripts/build.mjs'), '--desktop-sticky-refresh', target]);
  const bundle = await fs.readFile(path.join(target, 'site/app.js'), 'utf8');
  assert.match(bundle, /haoduoyu:daily-score-refresh[\s\S]{0,400}readDailyScore\d*\(/);
  assert.match(bundle, loose('已记在本机，联网后自动上传'));
  assert.match(bundle, /haoduoyu:connection-restored/);
});
