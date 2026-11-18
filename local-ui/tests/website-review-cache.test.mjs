import assert from 'node:assert/strict';
import test from 'node:test';
import {createMemoryDB} from '../frontend/web/offline/db.mjs';
import {REVIEW_COLLECTIONS} from '../frontend/web/local/review.mjs';
import {readContentReviewData} from '../frontend/web/review-controller.mjs';
import {saveWebsiteReview, websiteReviewReader} from '../frontend/web/local/website-review-cache.mjs';
import {createDesktopImportController} from '../import-planning/desktop-addon.mjs';

function snapshot(revision = '7', count = 1) {
  const collections = Object.fromEntries(REVIEW_COLLECTIONS.map(resource => [resource, []]));
  collections.articles = Array.from({length:count}, (_, n) => ({id:'a' + n, account:'V字', title:'合成文章' + n}));
  return {account:'V字', sourceScope:'f'.repeat(64), revision, collections};
}
const cache = () => {
  const db = createMemoryDB();
  return () => db;
};
async function job(controller, value) {
  const id = 'test';
  assert.equal(controller.start('cacheWebsiteReview',id,{snapshot:value}).state, 'pending');
  let result;
  do { await new Promise(resolve => setImmediate(resolve)); result = controller.poll(id); } while (result.state === 'pending');
  return result;
}
const path = '/review/articles?account=' + encodeURIComponent('V字');

test('desktop opt-in mirror feeds the original nine-collection loader and all offline pages', async () => {
  const open = cache(), value = snapshot('12', 201);
  value.collections.snapshots.push({id:'s', article_id:'a200', reads:0, snapshot_date:'2026-11-18'});
  value.collections['benchmark-accounts'].push({id:'bench',account:'V字'});
  value.collections['benchmark-articles'].push({id:'sample',account:'V字',benchmark_account_id:'bench',
    used_by_article_ids:['a200','article-of-other-account']});
  value.collections.playbooks.push({id:'global',account:'整体',rules:[{rule_id:'r1',scope:'global'},{rule_id:'r2',scope:'yujian'}]});
  value.collections['prompts/current'].push({id:'p',status:'active',scope:'vzi'});
  const controller = createDesktopImportController({allowSticky:true,allowWebsiteReview:true,
    openDatabase:() => assert.fail('must not open business data'),openWebsiteReviewDatabase:open});
  assert.deepEqual(await job(controller,value),{state:'ok',value:{rows:206,revision:'12'}});
  const read = await websiteReviewReader('V字',open);
  const data = await readContentReviewData(read,'V字');
  assert.equal(data.articles.length,201);
  assert.equal(data.snapshots[0].reads,0);
  assert.deepEqual(data.benchmarkArticles[0].used_by_article_ids,['a200']);
  assert.deepEqual(data.playbooks[0].rules.map(rule => rule.rule_id),['r1']);
  assert.deepEqual(data.prompts.map(row => row.id),['p']);
  assert.equal(read(path+'&offset=100&read_revision=12').items[0].id,'a100');
  assert.throws(() => read(path+'&read_revision=11'), {code:'READ_REVISION_CHANGED'});
  assert.throws(() => read('/review/articles?account=鱼见'), {code:'REVIEW_CACHE_INVALID'});
  assert.equal(await websiteReviewReader('鱼见',() => assert.fail('foreign account must use its own source')),null);
  assert.equal(await websiteReviewReader('V字',cache()),null);
});

test('a failed or stale refresh cannot replace a complete mirror; a newer empty mirror clears it atomically',async () => {
  const open = cache(), first = snapshot('4',2);
  assert.deepEqual(await saveWebsiteReview(first,open),{rows:2,revision:'4'});
  const oldRead = await websiteReviewReader('V字',open);
  assert.deepEqual(await saveWebsiteReview(first,open),{rows:2,revision:'4'});
  for (const [bad,code] of [[snapshot('3'),'REVIEW_CHANGED'],[snapshot('4'),'REVIEW_CHANGED'],
    [{...snapshot('5'),sourceScope:'b'.repeat(64)},'OFFLINE_SCOPE_CHANGED']]) {
    await assert.rejects(saveWebsiteReview(bad,open),{code});
  }
  const currentRead = await websiteReviewReader('V字',open);
  assert.equal(currentRead(path).items.length,2);
  const failedCommit = () => ({close() {},transaction(names,mode,callback) {
    return open().transaction(names,mode,async tx => { await callback(tx); throw new Error('synthetic quota'); });
  }});
  await assert.rejects(saveWebsiteReview(snapshot('5',0),failedCommit),/synthetic quota/);
  assert.equal((await websiteReviewReader('V字',open))(path).items.length,2);
  await saveWebsiteReview(snapshot('5',0),open);
  assert.equal(oldRead(path).items.length,2);
  assert.deepEqual((await websiteReviewReader('V字',open))(path),{items:[],has_more:false,read_revision:'5'});
});

test('reject duplicate rows, mixed accounts, foreign rules and prompts, missing collections and orphan references',async () => {
  const open = cache(); await saveWebsiteReview(snapshot('15'),open);
  for (const change of [
    v => v.collections.articles.push(v.collections.articles[0]),
    v => { v.collections.articles[0].account = '鱼见'; },
    v => v.collections.playbooks.push({id:'p',account:'鱼见',rules:[]}),
    v => v.collections['prompts/current'].push({id:'p',scope:'yujian',status:'active'}),
    v => { delete v.collections.snapshots; },
    v => v.collections.snapshots.push({id:'s',article_id:'absent'}),
    v => v.collections['benchmark-articles'].push({id:'b',account:'V字',benchmark_account_id:'absent'}),
    v => { v.revision='00015'; },
  ]) {
    const v=snapshot('16'); change(v);
    await assert.rejects(saveWebsiteReview(v,open),{code:'REVIEW_CACHE_INVALID'});
  }
  assert.equal((await websiteReviewReader('V字',open))(path).read_revision,'15');
});

test('website review mirror is unavailable to recovery, ordinary sticky-only and historical hosts', async () => {
  for (const flags of [{}, {allowSticky:true}, {allowWebsiteReview:true},
    {allowSticky:true,allowWebsiteReview:true,allowRestore:true}]) {
    const controller=createDesktopImportController({...flags,openDatabase:() => assert.fail('business DB'),
      openWebsiteReviewDatabase:() => assert.fail('review DB')});
    assert.deepEqual(await job(controller,snapshot()),{state:'error',code:'IMPORT_BAD_REQUEST'});
  }
});
