import {applicableScopes, scopeOf} from '../core/review-rule-scopes.mjs';
import {assertOfflineData, openOfflineDB} from '../offline/db.mjs';
import {digest, queryOnly} from './common.mjs';
import {REVIEW_COLLECTIONS, REVIEW_READ_LIMITS} from './review.mjs';

const account = 'V字';
const scopes = applicableScopes(account);
const databaseName = 'haoduoyu-website-review-readonly-v1';
const cacheKey = 'https://haoduoyu.xyz/review/V字';
const reviewProjection = 2;
const invalid = () => Object.assign(new Error('网站复盘资料未通过校验。'), {code:'REVIEW_CACHE_INVALID'});

async function openCache(readOnly) {
  if (globalThis.location?.origin !== 'https://haoduoyu.original-ui.invalid') {
    if (readOnly) return null;
    throw invalid();
  }
  if (readOnly && globalThis.indexedDB.databases) {
    const databases = await globalThis.indexedDB.databases();
    if (!databases.some(database => database.name === databaseName)) return null;
  }
  return openOfflineDB({name:databaseName});
}

function prepare(snapshot) {
  if (snapshot?.account !== account || typeof snapshot.sourceScope !== 'string' || !/^[0-9a-f]{64}$/.test(snapshot.sourceScope) ||
      typeof snapshot.revision !== 'string' || !/^(0|[1-9]\d*)$/.test(snapshot.revision) ||
      !Number.isSafeInteger(Number(snapshot.revision)) || !snapshot.collections ||
      Object.keys(snapshot.collections).length !== REVIEW_COLLECTIONS.length) throw invalid();
  const collections = {}, ids = {};
  let rows = 0;
  for (const resource of REVIEW_COLLECTIONS) {
    const items = snapshot.collections[resource];
    if (!Array.isArray(items)) throw invalid();
    rows += items.length;
    if (rows > REVIEW_READ_LIMITS.totalRows) throw invalid();
    ids[resource] = new Set();
    collections[resource] = items.map(row => {
      if (!row || typeof row.id !== 'string' || !row.id || ids[resource].has(row.id) ||
          row.deleted_at || row.deleted === true) throw invalid();
      ids[resource].add(row.id);
      if (resource === 'prompts/current') {
        if (row.status !== 'active' || !scopes.includes(row.scope)) throw invalid();
      } else if (resource === 'playbooks') {
        if (!scopes.includes(scopeOf(row.account)) || !Array.isArray(row.rules ?? [])) throw invalid();
        const rules = (row.rules ?? []).filter(rule => {
          if (!rule || typeof rule !== 'object' || Array.isArray(rule)) throw invalid();
          return scopes.includes(scopeOf(rule.scope ?? row.account));
        });
        return {...row, rules};
      } else if (resource === 'snapshots') {
        if (Object.hasOwn(row,'account') && row.account !== account) throw invalid();
      } else if (row.account !== account) throw invalid();
      return row;
    });
  }
  if (collections.snapshots.some(row => !ids.articles.has(row.article_id)) ||
      collections['benchmark-articles'].some(row => !ids['benchmark-accounts'].has(row.benchmark_account_id))) throw invalid();
  // The website returns references from every account for each benchmark. Keep
  // only the backreferences that belong to the downloaded account.
  collections['benchmark-articles'] = collections['benchmark-articles'].map(row => {
    if (!Array.isArray(row.used_by_article_ids ?? []) || row.used_by_article_ids?.some(id => typeof id !== 'string')) throw invalid();
    return {...row, used_by_article_ids:(row.used_by_article_ids ?? []).filter(id => ids.articles.has(id))};
  });
  if (new TextEncoder().encode(JSON.stringify(collections)).length > REVIEW_READ_LIMITS.totalBytes) throw invalid();
  try { assertOfflineData(collections); } catch { throw invalid(); }
  return {key:cacheKey, account, sourceScope:snapshot.sourceScope, revision:snapshot.revision,
    projection:reviewProjection, rows, collections};
}

export async function saveWebsiteReview(snapshot, openDatabase = openCache) {
  const record = prepare(snapshot);
  record.hash = await digest(record.collections);
  const db = await openDatabase(false);
  try {
    return await db.transaction(['meta'], 'readwrite', async tx => {
      const old = await tx.get('meta', cacheKey);
      if (old && old.sourceScope !== record.sourceScope) {
        throw Object.assign(new Error('网站工作区已变化。'), {code:'OFFLINE_SCOPE_CHANGED'});
      }
      // The server started attaching read-only playbook timestamps without
      // incrementing the data revision. Accept only that additive change for
      // a cache written by an earlier Windows release.
      let upgraded = false;
      if (old && old.projection === undefined && old.revision === record.revision && old.hash !== record.hash &&
          Array.isArray(old.collections?.playbooks)) {
        const previousBooks = new Map(old.collections.playbooks.map(book => [book.id, book]));
        const legacy = {...record.collections, playbooks:record.collections.playbooks.map(book => {
          if (Object.hasOwn(previousBooks.get(book.id) ?? {}, 'updated_at')) return book;
          const {updated_at, ...fields} = book;
          return fields;
        })};
        upgraded = await digest(legacy) === old.hash;
      }
      if (old && (Number(old.revision) > Number(record.revision) ||
          old.revision === record.revision && old.hash !== record.hash && !upgraded)) {
        throw Object.assign(new Error('已保留原网站复盘缓存。'), {code:'REVIEW_CHANGED'});
      }
      if (!old || old.revision !== record.revision || upgraded) await tx.put('meta', record);
      return {rows:record.rows, revision:record.revision};
    });
  } finally { db.close(); }
}

// Capture one immutable copy per screen load. A concurrent refresh cannot
// combine an old articles page with new snapshots or playbooks.
export async function websiteReviewReader(selectedAccount, openDatabase = openCache) {
  if (selectedAccount !== account) return null;
  const db = await openDatabase(true);
  if (!db) return null;
  let record;
  try {
    record = await db.transaction(['meta'], 'readonly', tx => tx.get('meta', cacheKey));
  } finally { db.close(); }
  if (!record) return null;
  return path => {
    const url = new URL(path, 'https://local.invalid');
    const resource = url.pathname.slice('/review/'.length);
    if (!url.pathname.startsWith('/review/') || !REVIEW_COLLECTIONS.includes(resource) ||
        url.origin !== 'https://local.invalid' || url.hash) throw invalid();
    const q = url.searchParams;
    queryOnly(q, ['account','offset','read_revision']);
    if (resource === 'playbooks' ? q.has('account') :
        (resource !== 'reports' || q.has('account')) && q.get('account') !== account) throw invalid();
    if (q.has('read_revision') && q.get('read_revision') !== record.revision) {
      throw Object.assign(new Error('请重新读取网站复盘缓存。'), {code:'READ_REVISION_CHANGED'});
    }
    const start = q.get('offset') ?? '0', offset = Number(start);
    if (!/^(0|[1-9]\d*)$/.test(start) || !Number.isSafeInteger(offset)) throw invalid();
    const items = record.collections[resource], end = offset + REVIEW_READ_LIMITS.page;
    return {items:structuredClone(items.slice(offset,end)), has_more:items.length > end, read_revision:record.revision};
  };
}
