import {createOfflineRuntime} from '../frontend/web/offline/runtime.mjs';
import {withReliableWake} from './lifecycle.mjs';

// Development-only composition. No network transport, credentials, default DB,
// frozen bundle integration, or automatic migration is supplied by this module.
export const TODO_SYNC_FEATURES = Object.freeze({
  todos: true, notes: false, memos: false, snapshotV2: false, labelsV1: false,
});
const id = '[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}';
const datedRead = /^\/todos\?date=\d{4}-\d{2}-\d{2}$/;
function allowed(path, method, transport, snapshotVersion) {
  if (method === 'GET') return path === '/auth/me' || datedRead.test(path) || transport &&
    (path === '/workbench-snapshot/scope' || path === '/workbench-snapshot/index' ||
      /^\/workbench-snapshot\?date=\d{4}-\d{2}-\d{2}(?:&manifest_hash=[a-f0-9]{64})?$/.test(path) ||
      snapshotVersion === 2 && (path === '/workbench-snapshot/index?version=2' ||
        /^\/workbench-snapshot\?date=\d{4}-\d{2}-\d{2}&version=2(?:&manifest_hash=[a-f0-9]{64})?$/.test(path)));
  return method === 'POST' && path === '/todos' ||
    ['PATCH', 'DELETE'].includes(method) && new RegExp('^/todos/' + id + '$').test(path) ||
    method === 'POST' && new RegExp('^/todos/' + id + '/restore$').test(path);
}
function requireRoute(path, options = {}, transport = false, snapshotVersion = 1) {
  if (typeof path !== 'string' || !allowed(path, (options.method || 'GET').toUpperCase(), transport, snapshotVersion))
    throw Object.assign(new Error('此开发原型仅允许日期待办操作及明确版本的工作台快照。'), {code: 'DESKTOP_SYNC_UNSUPPORTED'});
}
export function createTodoSyncPrototype(options) {
  if (!options?.db?.transaction || typeof options.request !== 'function')
    throw new TypeError('An explicit isolated database and transport are required');
  const snapshotVersion = options.snapshotVersion ?? 1;
  if (![1, 2].includes(snapshotVersion)) throw new TypeError('Unsupported explicit snapshot version');
  const runtime = createOfflineRuntime({...options, features: {...TODO_SYNC_FEATURES, snapshotV2: snapshotVersion === 2},
    request(path, requestOptions) {
      requireRoute(path, requestOptions, true, snapshotVersion);
      return options.request(path, requestOptions);
    }});
  return {...withReliableWake(runtime), call(path, requestOptions) {
    requireRoute(path, requestOptions);
    return runtime.call(path, requestOptions);
  }};
}
