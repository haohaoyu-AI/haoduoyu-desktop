import {OFFLINE_STORES} from '../frontend/web/offline/db.mjs';
import {createWorkbenchSyncPrototype} from './workbench-prototype.mjs';

// Development-only composition over the existing four stores. The host must
// supply an independent profile UUID and a fixed-origin public transport.
// This module opens no database/socket and is not in the frozen desktop bundle.
export const PUBLIC_WORKSPACE_ORIGIN = 'https://haoduoyu.xyz';
export const PUBLIC_WORKSPACE_KEY = JSON.stringify(['haoduoyu-desktop', 'public-workspace-v1']);
const UUID = /^[a-f0-9]{8}-[a-f0-9]{4}-[1-8][a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/;
const HASH = /^[a-f0-9]{64}$/;
const INDEX = '/workbench-snapshot/index?version=2';
export const WORKBENCH_SCOPE_PATH = '/workbench-snapshot/scope';
const fail = (code, message) => Object.assign(new Error(message), {code});
const changed = () => fail('OFFLINE_SCOPE_CHANGED', '网站资料归属与此桌面工作区不一致，已停止同步；原记录和待同步操作仍保留。');

function publicIdentity(value) {
  if (!value || value.publicBusiness !== true || value.id !== 'public-business' ||
      value.localOnly === true || typeof value.username !== 'string' || !value.username || value.username.length > 200)
    throw fail('DESKTOP_PUBLIC_IDENTITY_REQUIRED', '此工作区只连接网站的公开资料，不接受个人登录身份或本机占位身份。');
}

function indexScope(value, version = 2) {
  // This validates the scope envelope only. The unchanged snapshot engine still
  // validates every entity, manifest and content hash before replacing cache.
  if (!value || value.snapshot_format !== 'haoduoyu-workbench-snapshot-v' + version ||
      value.complete !== true || value.projection !== 'current' || value.timezone !== 'Asia/Shanghai' ||
      !HASH.test(value.scope_id) || !HASH.test(value.manifest_hash) || !HASH.test(value.global_content_hash) ||
      !Array.isArray(value.entities) || !Number.isFinite(Date.parse(value.generated_at)))
    throw fail('DESKTOP_PUBLIC_SCOPE_REQUIRED', '尚未取得完整公开资料范围，未绑定或发送修改。');
  return value.scope_id;
}

function scopeOnly(value) {
  if (!value || value.scope_only !== true || value.complete !== true || value.projection !== 'current' ||
      typeof value.scope_id !== 'string' || !HASH.test(value.scope_id) ||
      typeof value.generated_at !== 'string' || !Number.isFinite(Date.parse(value.generated_at)) ||
      Object.hasOwn(value, 'entities') || Object.hasOwn(value, 'dates'))
    throw fail('DESKTOP_PUBLIC_SCOPE_REQUIRED', '尚未取得有效的公开工作区归属，原资料和待同步操作已保留。');
  return value.scope_id;
}

function bindingRecord(value, profileId) {
  const keys = ['key', 'format', 'origin', 'profileId', 'scopeId'];
  if (!value || Object.keys(value).length !== keys.length || keys.some(key => !Object.hasOwn(value, key)) ||
      value.key !== PUBLIC_WORKSPACE_KEY || value.format !== 'haoduoyu-public-workspace-v1' ||
      value.origin !== PUBLIC_WORKSPACE_ORIGIN || !UUID.test(value.profileId) || !HASH.test(value.scopeId))
    throw fail('DESKTOP_WORKSPACE_BINDING_INVALID', '公开工作区绑定记录无效，原资料保留，请核对工作区。');
  if (value.profileId !== profileId)
    throw fail('DESKTOP_WORKSPACE_PROFILE_MISMATCH', '这是另一工作区的资料副本，尚未启用同步；恢复的待同步操作不会自动发送。');
  return value;
}

async function readInitial(db, profileId) {
  return db.transaction(OFFLINE_STORES, 'readonly', async tx => {
    const value = await tx.get('meta', PUBLIC_WORKSPACE_KEY);
    if (value) return bindingRecord(value, profileId);
    if ((await Promise.all(OFFLINE_STORES.map(name => tx.getAll(name)))).some(rows => rows.length))
      throw fail('DESKTOP_WORKSPACE_NOT_EMPTY', '首次连接需要独立的空工作区，已有本机资料不会自动转成网站资料。');
    return null;
  });
}

/** Binds once, before the runtime can cache an identity or enqueue any work. */
export async function openPublicWorkspace(options) {
  const {db, request, profileId, sendBoundWrite, windowedSnapshot = false, lightweightScope = windowedSnapshot} = options ?? {};
  if (windowedSnapshot && !lightweightScope) throw new TypeError('Windowed snapshots require the lightweight scope endpoint');
  if (!db?.transaction || typeof request !== 'function' || typeof profileId !== 'string' || !UUID.test(profileId))
    throw new TypeError('An explicit existing database adapter, transport and independent profile UUID are required');
  const scopePath = lightweightScope ? WORKBENCH_SCOPE_PATH : INDEX;
  const readScope = lightweightScope ? scopeOnly : indexScope;
  let binding = await readInitial(db, profileId);
  if (!binding) {
    publicIdentity(await request('/auth/me', {method: 'GET'}));
    const scopeId = readScope(await request(scopePath, {method: 'GET'}));
    const candidate = {key: PUBLIC_WORKSPACE_KEY, format: 'haoduoyu-public-workspace-v1',
      origin: PUBLIC_WORKSPACE_ORIGIN, profileId, scopeId};
    binding = await db.transaction(OFFLINE_STORES, 'readwrite', async tx => {
      const existing = await tx.get('meta', PUBLIC_WORKSPACE_KEY);
      if (existing) {
        const saved = bindingRecord(existing, profileId);
        if (saved.scopeId !== scopeId) throw changed();
        return saved;
      }
      // Check again in the commit transaction: a concurrent local save must
      // never become connected data merely because the network probe was slow.
      if ((await Promise.all(OFFLINE_STORES.map(name => tx.getAll(name)))).some(rows => rows.length))
        throw fail('DESKTOP_WORKSPACE_NOT_EMPTY', '核对期间本机工作区已有资料，未绑定网站。');
      await tx.put('meta', candidate);
      return candidate;
    });
  }
  const expected = Object.freeze({...binding});
  async function checkStored() {
    const current = await db.transaction(['meta'], 'readonly', tx => tx.get('meta', PUBLIC_WORKSPACE_KEY));
    const saved = bindingRecord(current, profileId);
    if (saved.scopeId !== expected.scopeId) throw changed();
  }
  async function checkRemote(signal) {
    const current = await request(scopePath, {method: 'GET', ...(signal ? {signal} : {})});
    if (readScope(current) !== expected.scopeId) throw changed();
    await checkStored();
    return current;
  }
  const guardedRequest = async (path, input = {}) => {
    await checkStored();
    const writing = (input.method || 'GET').toUpperCase() !== 'GET';
    if (writing && (windowedSnapshot || lightweightScope && !sendBoundWrite))
      throw Object.assign(fail('DESKTOP_SCOPE_GUARD_UNAVAILABLE',
        '写入需要提交时的工作区校验，待同步操作已保留。'), {status: 412});
    if (!writing && path === WORKBENCH_SCOPE_PATH && lightweightScope) return checkRemote(input.signal);
    const scopedRead = path === '/auth/me' || path === '/workbench-snapshot/index' || path === INDEX ||
      path.startsWith('/workbench-snapshot?');
    // Ordinary list responses have no scope field. Fence both sides before a
    // domain adapter can cache them under the persistent workspace identity.
    const unscopedRead = !writing && !scopedRead;
    const index = writing || unscopedRead ? await checkRemote(input.signal) : null;
    const result = writing && sendBoundWrite
      ? await sendBoundWrite({path, input, workspace: expected, index})
      : await request(path, input);
    if (path === '/auth/me') {
      publicIdentity(result);
      // Do not let a reopened engine adopt the new scope before it knows the
      // persistent binding. Public identity text alone is not an owner UUID.
      await checkRemote(input.signal);
    } else if (path === '/workbench-snapshot/index' || path === INDEX) {
      if (indexScope(result, path === INDEX ? 2 : 1) !== expected.scopeId) throw changed();
    } else if (path.startsWith('/workbench-snapshot?')) {
      const scope = path.startsWith('/workbench-snapshot?window=') ? result?.index?.scope_id : result?.scope_id;
      if (scope !== expected.scopeId) throw changed();
    }
    if (unscopedRead) await checkRemote(input.signal);
    await checkStored();
    return result;
  };
  // Internal adapter composition only. Every domain adapter and the fixed-origin
  // host transport must enforce their own reviewed route/body policy. This is
  // deliberately not a web-accessible arbitrary-request bridge.
  return {workspace: expected, request: guardedRequest};
}

export async function createPublicWorkbenchPrototype(options) {
  const session = await openPublicWorkspace(options);
  return createWorkbenchSyncPrototype({lightweightScope: options?.windowedSnapshot, ...options, ...session});
}

// A preflight and a business request are still two server requests. This binding
// prevents restart/recovery rebinding; it does not claim to close the server's
// missing atomic expected-scope precondition. No credentials are requested/saved.
