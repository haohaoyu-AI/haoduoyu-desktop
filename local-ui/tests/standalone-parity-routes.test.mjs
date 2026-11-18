import test from 'node:test';
import assert from 'node:assert/strict';
import {createMemoryDB} from '../frontend/web/offline/db.mjs';
import {createLocalApi, LOCAL_SCOPE} from '../frontend/web/local/api.mjs';
import {readLocalWeeklyReports} from '../frontend/web/local/review-weekly.mjs';
import {renderReportReview} from '../frontend/web/pages/review-ai.mjs';

const id = '20000000-0000-4000-8000-000000000001';
const time = Date.parse('2026-11-18T04:00:00Z');
const post = body => ({method:'POST', body});

test('website-only features report that they need internet before using local storage', async () => {
  const api = createLocalApi({db:{transaction() { throw new Error('No local access expected'); }}});
  for (const [path, options] of [
    ['/daily-scores?date=2026-11-18'],
    ['/daily-scores/2026-11-18', {method:'PUT', body:{score:9, version:0, save_id:id}}],
    ['/body-summary'],
    ['/body-summary', post({week:'current'})],
    ['/review/ai/tags?account=合成'],
    ['/review/ai/titles', post({account:'合成'})],
    ['/review/articles/' + id + '/diagnosis'],
    ['/openai-review/config'],
  ]) {
    await assert.rejects(api(path, options), error =>
      error.code === 'LOCAL_NOT_IMPLEMENTED' && error.status === 501 && error.localNotSaved && /需联网/.test(error.message));
  }
});

test('future-todo timing is committed with the item and its receipt, then read after reopening', async () => {
  const db = createMemoryDB();
  const open = () => createLocalApi({db, now:() => time});
  const api = open();
  const body = {id, text:'每周检查合成资料', period:'2026-W47', recurrence:'week', due_date:'2026-11-19'};
  const path = '/unscheduled-todos';
  await assert.rejects(api(path, post({...body, period:'2026-11'})), {status:400});
  assert.deepEqual((await api(path)).items, []);
  assert.deepEqual(await db.transaction(['meta'], 'readonly', tx => tx.getAll('meta')), []);
  await assert.rejects(api(path, {...post(body), localDraftCommit() { throw new Error('synthetic journal failure'); }}),
    {code:'LOCAL_STORAGE_FAILURE'});
  assert.deepEqual((await api(path)).items, []);
  assert.deepEqual(await db.transaction(['meta'], 'readonly', tx => tx.getAll('meta')), []);

  const created = await api(path, post(body));
  assert.equal(created.version, 1);
  for (const [field, value] of Object.entries(body)) assert.equal(created[field], value);
  const reopened = open();
  assert.deepEqual((await reopened(path)).items, [created]);
  assert.deepEqual(await reopened(path, post(body)), created);
  await assert.rejects(reopened(path, post({...body, due_date:'2026-11-20'})), {code:'IDEMPOTENCY_CONFLICT'});
  assert.deepEqual((await reopened(path)).items, [created]);
});

test('historical weekly panel renders only stored weekly reports of the selected local account', async () => {
  const db = createMemoryDB(), api = createLocalApi({db, now:() => time});
  const kind = 'review:reports', account = '合成账号';
  await db.transaction(['entities'], 'readwrite', async tx => {
    for (const row of [
      {id:'week-1', account, period_type:'weekly', summary_md:'较早的合成周报',
        period_start:'2026-11-02', period_end:'2026-11-08'},
      {id:'week-2', account, period_type:'weekly', summary_md:'较新的合成周报 <img src="https://example.invalid/synthetic">',
        period_start:'2026-11-09', period_end:'2026-11-15'},
      {id:'month', account, period_type:'monthly', summary_md:'合成月报'},
      {id:'other', account:'另一合成账号', period_type:'weekly', summary_md:'另一账号的合成周报'},
    ]) await tx.put('entities', {key:JSON.stringify([LOCAL_SCOPE, kind, row.id]), scope:LOCAL_SCOPE, kind, id:row.id, value:row});
  });
  const calls = [];
  const weekly = await readLocalWeeklyReports(path => { calls.push(path); return api(path); }, account);
  assert.deepEqual(calls, ['/review/reports?account=' + encodeURIComponent(account) + '&offset=0']);
  assert.deepEqual(weekly.map(row => row.id), ['week-2', 'week-1']);
  const data = {weekly};
  const result = renderReportReview(data, {account, ai:{status:'ready', data}});
  assert.match(result, /历史周报[\s\S]+较新的合成周报[\s\S]+较早的合成周报/);
  assert.doesNotMatch(result, /合成月报|另一账号的合成周报|data-ai-action|<img/);
  assert.equal(await readLocalWeeklyReports(api, account, () => false), null);
});
