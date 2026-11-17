import {OFFLINE_STORES, entityKey, assertOfflineData} from '../frontend/web/offline/db.mjs';
import {openPublicWorkspace, PUBLIC_WORKSPACE_KEY, PUBLIC_WORKSPACE_ORIGIN} from './public-workspace.mjs';
import {retryUntil} from '../frontend/web/core/retry-after.mjs';

// Development adapter only: no provider, credentials, database creation, fetch,
// timer-driven replay, or web/native bridge. All data use the existing 4 stores.
export const SAVED_AI_REPORT_ADAPTER = 'haoduoyu-desktop-saved-ai-reports-v1';
export const SAVED_AI_REPORT_LIMITS = Object.freeze({maxRows: 4000, maxPages: 40, maxPasses: 3,
  maxPageBytes: 2 * 1024 * 1024, maxTotalBytes: 32 * 1024 * 1024, maxWrites: 20, maxRequests: 128});
const INDEX = '/workbench-snapshot/index?version=2';
const UUID = /^[a-f0-9]{8}-[a-f0-9]{4}-[1-8][a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/;
const HASH = /^[a-f0-9]{64}$/;
const TYPE = 'saved_ai_report', PROTOCOL = 1001;
const statuses = new Set(['queued', 'sending', 'unknown', 'acked', 'conflict', 'blocked']);
const encoder = new TextEncoder();
const stable = value => Array.isArray(value) ? value.map(stable) : value && typeof value === 'object' ?
  Object.fromEntries(Object.keys(value).sort().map(key => [key, stable(value[key])])) : value;
const canonical = value => JSON.stringify(stable(value));
const equal = (a, b) => canonical(a) === canonical(b);
const object = value => value && Object.getPrototypeOf(value) === Object.prototype;
const fail = (code, message) => Object.assign(new Error(message), {code});
const invalid = () => fail('DESKTOP_AI_REPORT_INVALID', '已保存汇报的内容或核对证据无效，原本机资料已保留。');
const scopeChanged = () => fail('OFFLINE_SCOPE_CHANGED', '公开资料归属已变化，停止同步并保留原记录及待同步正文。');
const exact = (value, keys) => object(value) && Object.keys(value).sort().join(',') === [...keys].sort().join(',');
function text(value, kind) {
  if (typeof value !== 'string' || !value.isWellFormed() || /[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]/.test(value)) throw invalid();
  value = value.replace(/\r\n?/g, '\n').trim();
  if (!value || kind === 'author' && (/[\n\t]/.test(value) || [...value].length > 120) ||
      kind === 'content' && encoder.encode(value).length > 16384) throw invalid();
  return value;
}
function body(input) {
  if (!exact(input, ['id', 'author', 'content']) || !UUID.test(input.id)) throw invalid();
  return {id: input.id, author: text(input.author, 'author'), content: text(input.content, 'content')};
}
function timestamp(value) {
  if (typeof value !== 'string' || !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/.test(value) ||
      !Number.isFinite(Date.parse(value)) || new Date(value).toISOString() !== value) throw invalid();
}

/** Inject the workspace/request returned by openPublicWorkspace, not a raw transport. */
export function createSavedAiReportsSync({db, workspace, request, now = Date.now,
  crypto = globalThis.crypto, timeoutMs = 20000, limits: requested = {}} = {}) {
  if (!db?.transaction || typeof request !== 'function' || !crypto?.subtle || !crypto?.randomUUID ||
      workspace?.origin !== PUBLIC_WORKSPACE_ORIGIN || !UUID.test(workspace?.profileId) || !HASH.test(workspace?.scopeId) ||
      !Number.isSafeInteger(timeoutMs) || timeoutMs < 1 || timeoutMs > 120000) throw new TypeError('Bound public workspace and existing durable adapter required');
  const limits = {...SAVED_AI_REPORT_LIMITS, ...requested};
  for (const [key, value] of Object.entries(limits)) if (!Object.hasOwn(SAVED_AI_REPORT_LIMITS, key) ||
      !Number.isSafeInteger(value) || value < (key === 'maxPasses' ? 2 : 1) || value > SAVED_AI_REPORT_LIMITS[key])
    throw new TypeError('Invalid saved report limit');
  const binding = Object.freeze({origin: workspace.origin, profileId: workspace.profileId, scopeId: workspace.scopeId});
  const scope = binding.scopeId, key = suffix => entityKey(scope, suffix);
  const entityId = id => 'saved-ai-report:' + id;
  const entityKeyFor = id => key(entityId(id));
  const operationKey = id => key('desktop-saved-ai-report-operation:' + id);
  const conflictKey = id => key('desktop-saved-ai-report-conflict:' + id);
  const metaKey = key('desktop-saved-ai-reports:pull');
  const cooldownKey = key('outbox-rate-limit');
  const own = row => row?.scope === scope && row.adapter === SAVED_AI_REPORT_ADAPTER;
  const state = {scope, phase: 'idle', pending: 0, queued: 0, unknown: 0, blocked: 0, conflicts: 0,
    unsupported: 0, error: null, rateLimitedUntil: 0};
  let requestUnits = 0;
  const at = () => {const value = now(); if (!Number.isSafeInteger(value) || value < 0) throw invalid(); return value;};
  async function hash(value) {
    const result = await crypto.subtle.digest('SHA-256', encoder.encode(canonical(value)));
    return [...new Uint8Array(result)].map(byte => byte.toString(16).padStart(2, '0')).join('');
  }
  async function stored(tx) {
    const current = await tx.get('meta', PUBLIC_WORKSPACE_KEY);
    if (!current || current.format !== 'haoduoyu-public-workspace-v1' || current.origin !== binding.origin ||
        current.profileId !== binding.profileId || current.scopeId !== scope) throw scopeChanged();
  }
  async function local(names, mode, work) {
    return db.transaction([...new Set(['meta', ...names])], mode, async tx => {await stored(tx); return work(tx);});
  }
  async function remote(path, options = {}) {
    const method = options.method || 'GET';
    // No external arbitrary-call API is exposed. Still check every internal route.
    if (!(method === 'GET' && (path === INDEX || /^\/ai-reports\?offset=(0|[1-9]\d*)$/.test(path)) ||
          method === 'PUT' && /^\/ai-reports\/[a-f0-9-]{36}$/.test(path) &&
          UUID.test(path.slice('/ai-reports/'.length)) && exact(options.body, ['author', 'content']))) throw invalid();
    await local([], 'readonly', async tx => {
      const cooldown = (await tx.get('meta', cooldownKey))?.until || 0;
      if (cooldown > at()) throw Object.assign(fail('DESKTOP_AI_RATE_LIMITED', '请等候服务端重试时间，原队列已保留。'),
        {status: 429, rateLimitedUntil: cooldown, retryAfterMs: cooldown - at()});
    });
    // The public guard performs two additional scope probes for an unscoped
    // GET and one for a PUT. Budget those actual transport requests as well.
    requestUnits += path === INDEX ? 1 : method === 'GET' ? 3 : 2;
    if (requestUnits > limits.maxRequests) throw fail('DESKTOP_AI_REQUEST_LIMIT', '本次同步请求达到预算，未继续访问服务端。');
    const controller = new AbortController(); let timer;
    try {
      return await Promise.race([Promise.resolve().then(() => request(path, {...options, method, signal: controller.signal})),
        new Promise((_, reject) => {timer = setTimeout(() => {controller.abort(); reject(fail('DESKTOP_AI_TIMEOUT', '请求未确认，保留原正文等待核对。'));}, timeoutMs);})]);
    } catch (error) {
      if (error.status === 429) await local([], 'readwrite', async tx => {
        const old = await tx.get('meta', cooldownKey), until = retryUntil(at(), error.retryAfterMs);
        await tx.put('meta', {key: cooldownKey, until: Math.max(Number.isSafeInteger(old?.until) ? old.until : 0, until)});
      });
      throw error;
    } finally {clearTimeout(timer);}
  }
  async function verifyScope() {
    const value = await remote(INDEX);
    if (value?.scope_id !== scope || value.complete !== true || value.snapshot_format !== 'haoduoyu-workbench-snapshot-v2') throw scopeChanged();
  }
  async function report(value, requireHash = true) {
    if (!exact(value, requireHash ? ['id', 'author', 'content', 'created_at', 'content_hash'] : ['id', 'author', 'content', 'created_at'])) throw invalid();
    const normalized = body({id: value.id, author: value.author, content: value.content});
    if (normalized.author !== value.author || normalized.content !== value.content) throw invalid();
    timestamp(value.created_at);
    const content = {...normalized, created_at: value.created_at}, content_hash = await hash(content);
    if (requireHash && value.content_hash !== content_hash) throw invalid();
    return {...content, content_hash};
  }
  async function checkedOperation(value) {
    if (!own(value) || value.entity_type !== TYPE || value.protocol !== PROTOCOL || !UUID.test(value.source_id) ||
        value.entity_id !== entityId(value.source_id) || value.key !== operationKey(value.source_id) ||
        value.id !== value.source_id || value.method !== 'PUT' || value.path !== '/ai-reports/' + value.source_id ||
        !statuses.has(value.status) || !exact(value.body, ['author', 'content']) || !Number.isSafeInteger(value.attempts) ||
        value.attempts < 0 || value.attempts >= Number.MAX_SAFE_INTEGER) throw invalid();
    const normalized = body({id: value.source_id, ...value.body});
    if (!equal(value.body, {author: normalized.author, content: normalized.content}) || value.request_hash !== await hash(normalized)) throw invalid();
    return value;
  }
  async function checkedEntity(value, id) {
    if (!value) return;
    if (!UUID.test(id) || !own(value) || value.key !== entityKeyFor(id) || value.entity_type !== TYPE || value.entity_id !== entityId(id)) throw invalid();
    if (value.server) {if (value.server.id !== id) throw invalid(); await report(value.server);}
    if (value.local && (value.local.id !== id || !equal(body(value.local), value.local))) throw invalid();
  }
  let initialized;
  function initialize() {
    if (!initialized) initialized = local(['outbox'], 'readwrite', async tx => {
      for (const row of await tx.getAll('outbox')) if (own(row)) {
        await checkedOperation(row);
        if (row.status === 'sending') await tx.put('outbox', {...row, status: 'unknown',
          error: '上次退出时请求未确认，只核对原 UUID，不自动重发。'});
      }
    }).catch(error => {initialized = null; throw error;});
    return initialized;
  }
  let tail = Promise.resolve();
  const serial = work => {
    const result = tail.then(async () => {
      await initialize(); requestUnits = 0; state.error = null;
      try {return await work();} catch (error) {state.error = error.code || 'DESKTOP_AI_SYNC_FAILED'; throw error;}
    });
    tail = result.catch(() => {}); return result;
  };
  async function conflict(tx, operation, entity, id, server, reason) {
    const row = {key: conflictKey(id), adapter: SAVED_AI_REPORT_ADAPTER, scope, entity_id: entityId(id),
      operation: operation || null, local: operation ? {id, ...operation.body} : entity?.local || null,
      remote: server, reason, created_at: at(), resolved_at: null};
    const old = await tx.get('conflicts', row.key);
    if (old && !own(old)) throw invalid();
    await tx.put('conflicts', row);
    if (operation) await tx.put('outbox', {...operation, status: 'conflict', error: reason});
    if (entity) await tx.put('entities', {...entity, dirty: Boolean(entity.local), conflict: row.key});
  }
  async function accept(tx, operation, server, kind) {
    const id = server.id, previous = await tx.get('entities', entityKeyFor(id));
    await checkedEntity(previous, id);
    if (previous?.server && !equal(previous.server, server)) {
      await conflict(tx, operation, previous, id, server, '已确认的不可变汇报发生变化，保留两份内容核对。'); return false;
    }
    if (operation && !equal(operation.body, {author: server.author, content: server.content})) {
      await conflict(tx, operation, previous, id, server, '同一 UUID 已用于不同汇报，原正文保留。'); return false;
    }
    if (operation && ['conflict', 'blocked'].includes(operation.status)) return false;
    await tx.put('entities', {...previous, key: entityKeyFor(id), adapter: SAVED_AI_REPORT_ADAPTER,
      scope, entity_type: TYPE, entity_id: entityId(id), server, local: null, dirty: false, synced_at: at(), conflict: null});
    if (operation && operation.status !== 'acked') await tx.put('outbox', {...operation, status: 'acked', error: null,
      confirmation: {kind, at: at(), content_hash: server.content_hash, created_at: server.created_at}});
    return true;
  }
  async function scan(budget) {
    await verifyScope();
    const rows = [], ids = new Set(); let previous = null;
    for (let page = 0; page < limits.maxPages; page++) {
      const value = await remote('/ai-reports?offset=' + page * 100);
      if (!exact(value, ['items', 'has_more']) || !Array.isArray(value.items) || typeof value.has_more !== 'boolean' ||
          value.items.length > 100 || value.has_more && value.items.length !== 100) throw invalid();
      const bytes = encoder.encode(JSON.stringify(value)).length; budget.bytes += bytes;
      if (bytes > limits.maxPageBytes || budget.bytes > limits.maxTotalBytes) throw fail('DESKTOP_AI_REPORT_LIMIT', '汇报完整读取超过预算，未提交部分结果。');
      for (const item of value.items) {
        const row = await report(item);
        if (ids.has(row.id) || previous && (previous.created_at < row.created_at || previous.created_at === row.created_at && previous.id <= row.id))
          throw fail('DESKTOP_AI_PAGINATION_CHANGED', '汇报分页发生位移，重新核对完整清单。');
        rows.push(row); ids.add(row.id); previous = row;
        if (rows.length > limits.maxRows) throw fail('DESKTOP_AI_REPORT_LIMIT', '汇报数量超过完整读取预算。');
      }
      if (!value.has_more) {await verifyScope(); return rows;}
    }
    throw fail('DESKTOP_AI_REPORT_LIMIT', '汇报分页超过完整读取预算。');
  }
  async function pullInternal() {
    const budget = {bytes: 0}; let previous = null;
    for (let pass = 1; pass <= limits.maxPasses; pass++) {
      let rows;
      try {rows = await scan(budget);} catch (error) {
        if (error.code !== 'DESKTOP_AI_PAGINATION_CHANGED') throw error;
        previous = null; continue;
      }
      if (previous && equal(previous, rows)) return local(['entities', 'outbox', 'conflicts'], 'readwrite', async tx => {
        const retained = new Set((await tx.getAll('entities')).filter(own).map(row => row.entity_id));
        for (const row of rows) retained.add(entityId(row.id));
        if (retained.size > limits.maxRows) throw fail('DESKTOP_AI_REPORT_LIMIT', '汇报历史保留量达到预算，没有删除旧记录或提交部分清单。');
        let accepted = 0;
        for (const server of rows) {
          const operation = await tx.get('outbox', operationKey(server.id));
          if (operation) await checkedOperation(operation);
          if (await accept(tx, operation, server, 'matching-immutable-readback')) accepted++;
        }
        const result = {observed: rows.length, accepted, passes: pass, pagination: 'two-matching-scans-no-server-revision',
          snapshot_consistent: false, missing_records_deleted: false, request_budget_units: requestUnits, checked_at: at()};
        await tx.put('meta', {key: metaKey, adapter: SAVED_AI_REPORT_ADAPTER, scope, value: result});
        return result;
      });
      previous = rows;
    }
    throw fail('DESKTOP_AI_PAGINATION_UNSTABLE', '汇报分页未稳定，保留已有资料；没有提交部分结果或按缺失删除。');
  }
  async function readInternal() {
    return local(OFFLINE_STORES, 'readonly', async tx => {
      const operations = (await tx.getAll('outbox')).filter(own);
      for (const row of operations) await checkedOperation(row);
      const entities = (await tx.getAll('entities')).filter(own);
      for (const row of entities) await checkedEntity(row, row.entity_id?.slice('saved-ai-report:'.length));
      const conflicts = (await tx.getAll('conflicts')).filter(own);
      Object.assign(state, {pending: operations.filter(row => row.status !== 'acked').length,
        queued: operations.filter(row => row.status === 'queued').length,
        unknown: operations.filter(row => ['unknown', 'sending'].includes(row.status)).length,
        blocked: operations.filter(row => row.status === 'blocked').length,
        conflicts: conflicts.filter(row => row.resolved_at === null).length,
        rateLimitedUntil: (await tx.get('meta', cooldownKey))?.until || 0});
      state.phase = state.rateLimitedUntil > at() ? 'rate-limited' : state.conflicts ? 'conflict' : state.unknown ? 'unknown' :
        state.blocked ? 'blocked' : state.queued ? 'pending' : 'idle';
      return {workspace: {...binding}, reports: entities, operations, conflicts,
        lastPull: (await tx.get('meta', metaKey))?.value || null};
    });
  }
  async function append(input) {
    const value = body(input), request_hash = await hash(value); await initialize();
    const result = await local(['entities', 'outbox'], 'readwrite', async tx => {
      const previous = await tx.get('outbox', operationKey(value.id));
      if (previous) {
        await checkedOperation(previous);
        if (previous.request_hash !== request_hash) throw fail('IDEMPOTENCY_CONFLICT', '同一 UUID 只能对应同一份已保存汇报。');
        return previous;
      }
      const entity = await tx.get('entities', entityKeyFor(value.id)); await checkedEntity(entity, value.id);
      if (entity?.server && !equal(value, {id: entity.server.id, author: entity.server.author, content: entity.server.content}))
        throw fail('IDEMPOTENCY_CONFLICT', '此 UUID 已有另一份汇报，原记录未改变。');
      if ((await tx.getAll('outbox')).filter(own).length >= limits.maxRows) throw fail('DESKTOP_AI_REPORT_LIMIT', '本机汇报队列达到预算。');
      if (!entity && (await tx.getAll('entities')).filter(own).length >= limits.maxRows) throw fail('DESKTOP_AI_REPORT_LIMIT', '本机汇报保留量达到预算，原资料未删除。');
      const operation = {key: operationKey(value.id), adapter: SAVED_AI_REPORT_ADAPTER, scope, protocol: PROTOCOL,
        id: value.id, entity_type: TYPE, entity_id: entityId(value.id), source_id: value.id, method: 'PUT', path: '/ai-reports/' + value.id,
        body: {author: value.author, content: value.content}, request_hash, status: entity?.server ? 'acked' : 'queued',
        attempts: 0, seq: at(), created_at: at(), error: null};
      assertOfflineData(operation);
      await tx.put('outbox', operation);
      if (!entity?.server) await tx.put('entities', {key: entityKeyFor(value.id), adapter: SAVED_AI_REPORT_ADAPTER,
        scope, entity_type: TYPE, entity_id: entityId(value.id), server: null, local: value, dirty: true, saved_at: at()});
      return operation;
    });
    await readInternal(); return result;
  }
  async function send(operation) {
    // Reserve the guarded PUT and its final scope probe before marking Sending.
    // A local budget refusal is known not to have sent anything.
    if (requestUnits + 3 > limits.maxRequests) throw fail('DESKTOP_AI_REQUEST_LIMIT', '请求预算不足，原汇报仍在待发送队列。');
    const claimed = await local(['outbox'], 'readwrite', async tx => {
      const current = await checkedOperation(await tx.get('outbox', operation.key));
      if (current.status !== 'queued') return null;
      const value = {...current, status: 'sending', attempt_id: crypto.randomUUID(), attempts: current.attempts + 1};
      await tx.put('outbox', value); return value;
    });
    if (!claimed) return;
    let server, error;
    try {
      server = await report(await remote(claimed.path, {method: 'PUT', body: claimed.body}), false);
      if (server.id !== claimed.source_id || !equal(claimed.body, {author: server.author, content: server.content})) throw invalid();
      await verifyScope();
    } catch (failure) {error = failure;}
    // Failure of this commit intentionally leaves durable 'sending'. Reopening
    // turns it into Unknown; it never makes a second PUT to guess the outcome.
    await local(['entities', 'outbox', 'conflicts'], 'readwrite', async tx => {
      const current = await checkedOperation(await tx.get('outbox', operation.key));
      if (current.attempt_id !== claimed.attempt_id || !['sending', 'unknown'].includes(current.status)) return;
      if (!error) {await accept(tx, current, server, 'validated-put-response'); return;}
      if (error.status === 409) {
        await conflict(tx, current, await tx.get('entities', entityKeyFor(current.source_id)), current.source_id, null,
          '服务端拒绝同一 UUID 的保存，保留原正文等待核对。'); return;
      }
      const status = Number.isInteger(error.status) && error.status >= 400 && error.status < 500 ? 'blocked' : 'unknown';
      await tx.put('outbox', {...current, status, error: status === 'unknown' ? '保存结果未确认，仅核对原 UUID，不自动重发。' : '服务端拒绝保存，原正文保留。'});
    });
    if (error?.code === 'OFFLINE_SCOPE_CHANGED') throw error;
  }
  function canDispatch(operation) {
    try {
      return Boolean(own(operation) && operation.protocol === PROTOCOL && operation.entity_type === TYPE && UUID.test(operation.source_id) &&
        operation.key === operationKey(operation.source_id) && operation.entity_id === entityId(operation.source_id) &&
        operation.method === 'PUT' && operation.path === '/ai-reports/' + operation.source_id && HASH.test(operation.request_hash) &&
        exact(operation.body, ['author','content']) && equal(body({id: operation.source_id, ...operation.body}), {id: operation.source_id, ...operation.body}));
    } catch {return false;}
  }
  return {workspace: binding, get state() {return {...state};}, canDispatch, append, read: () => serial(readInternal),
    refresh: () => serial(async () => {await readInternal(); return {...state};}),
    queue: () => serial(async () => {const value = await readInternal(); return {operations: value.operations.filter(row => row.status !== 'acked'),
      conflicts: value.conflicts.filter(row => row.resolved_at === null)};}),
    pull: () => serial(async () => {const value = await pullInternal(); await readInternal(); return value;}),
    sync: () => serial(async () => {
      await pullInternal();
      const queued = (await readInternal()).operations.filter(row => row.status === 'queued').slice(0, limits.maxWrites);
      for (const row of queued) {
        await send(row);
        // Stop this pass on an uncertain/rejected write. Later sync only reads
        // that UUID; it cannot turn Unknown/Blocked into Queued.
        const current = (await readInternal()).operations.find(item => item.key === row.key);
        if (current.status !== 'acked') break;
      }
      return readInternal();
    })};
}

export async function openSavedAiReports(options) {
  const session = await openPublicWorkspace(options);
  return createSavedAiReportsSync({...options, ...session});
}
