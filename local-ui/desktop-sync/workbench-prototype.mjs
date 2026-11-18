import {createOfflineRuntime} from './engine/runtime.mjs';
import {offlineReadRoute} from '../frontend/web/offline/cache.mjs';
import {withReliableWake} from './lifecycle.mjs';
import {readDatedTodoSnapshot} from './dated-todo-snapshot.mjs';

// Isolated development composition, never installed in the frozen offline UI.
// No URL, network implementation, credential store or default database is supplied.
// The existing engine validates each body and owns outbox/receipts/conflicts.
export const WORKBENCH_SYNC_FEATURES = Object.freeze({
  todos: true, notes: true, memos: true, snapshotV2: true, labelsV1: true,
});
const id = '[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}';
const single = prefix => new RegExp('^/' + prefix + '/' + id + '$');
const todoItem = new RegExp('^/(todos|todo-templates|unscheduled-todos)/' + id + '$');
const todoRestore = new RegExp('^/(todos|unscheduled-todos)/' + id + '/restore$');
const noteItem = single('note-entries'), memoItem = new RegExp('^/memos/(notes|groups)/' + id + '$');
const receipt = new RegExp('^/(note-entries|memos)/operations/' + id + '$');
const allowedReadKinds = new Set(['todo', 'template', 'unscheduled_todo', 'note_entries', 'note_entry',
  'memos', 'memo_note', 'reminders', 'dates', 'legacy']);
const error = () => Object.assign(new Error('此独立原型只接受已验证的工作台读取与离线队列操作。'),
  {code: 'DESKTOP_SYNC_UNSUPPORTED'});
function allowed(path, method, transport) {
  if (method === 'GET') {
    const kind = offlineReadRoute(path)?.kind;
    if (path === '/auth/me' || allowedReadKinds.has(kind) &&
      (kind !== 'memo_note' || new RegExp('^/memos/notes/' + id + '$').test(path))) return true;
    return transport && (receipt.test(path) || path === '/workbench-snapshot/scope' ||
      /^\/workbench-snapshot\?window=(recent|date&date=\d{4}-\d{2}-\d{2})&version=2$/.test(path) ||
      /^\/workbench-snapshot\/index(?:\?version=2)?$/.test(path) ||
      /^\/workbench-snapshot\?date=\d{4}-\d{2}-\d{2}(?:&version=2)?(?:&manifest_hash=[a-f0-9]{64})?$/.test(path) ||
      new RegExp('^/unscheduled-todos/' + id + '$').test(path));
  }
  return method === 'POST' && (['/todos', '/todo-templates', '/unscheduled-todos'].includes(path) || todoRestore.test(path)) ||
    ['PATCH', 'DELETE'].includes(method) && todoItem.test(path) ||
    ['PUT', 'DELETE'].includes(method) && noteItem.test(path) || method === 'PUT' && memoItem.test(path);
}
function check(path, options = {}, transport = false) {
  if (typeof path !== 'string' || !path.startsWith('/') || path.startsWith('//') ||
      !allowed(path, (options.method || 'GET').toUpperCase(), transport)) throw error();
  // Public origin/header policy belongs to the transport, not caller input.
  // Reject options that could bypass that policy or the runtime content checks.
  const accepted = transport ? ['method', 'body', 'headers', 'signal', 'suppressAuthRedirect'] : ['method', 'body'];
  if (Object.keys(options).some(key => !accepted.includes(key))) throw error();
  if (transport && options.headers && Object.entries(options.headers).some(([key, value]) =>
    key.toLowerCase() !== 'x-note-labels-version' || value !== '1')) throw error();
  const method = (options.method || 'GET').toUpperCase();
  if (method === 'GET' && options.body !== undefined) throw error();
  return {...options, method};
}
export function createWorkbenchSyncPrototype(options) {
  if (!options?.db?.transaction || typeof options.request !== 'function')
    throw new TypeError('An explicit isolated database and transport are required');
  const runtime = createOfflineRuntime({...options, features: WORKBENCH_SYNC_FEATURES,
    request(path, requestOptions = {}) {return options.request(path, check(path, requestOptions, true));}});
  async function readWithSnapshot(path, checked) {
    const {date} = offlineReadRoute(path);
    let result, missing;
    try { result = await runtime.call(path, checked); }
    catch (error) {
      if (error.code !== 'OFFLINE_CACHE_MISS') throw error;
      missing = error;
    }
    const workspace = options.workspace;
    // The updated shared cache can now answer from snapshot evidence itself.
    // Keep the desktop projection's stricter verification and coverage marker.
    if ((options.windowedSnapshot || missing || result?.offline_partial === true || result?.snapshot_complete === true) &&
        runtime.state.online === false && runtime.state.scope === workspace.scopeId) {
      const projection = await readDatedTodoSnapshot({db: options.db, workspace, date,
        windowedSnapshot: options.windowedSnapshot, now: options.now ?? Date.now});
      if (projection && runtime.state.scope === workspace.scopeId && runtime.state.online === false) {
        runtime.state.partial = false;
        return projection;
      }
    }
    if (missing) throw missing;
    return result;
  }
  return {...withReliableWake(runtime), workspace: options.workspace, call(path, requestOptions = {}) {
    const checked = check(path, requestOptions);
    if (checked.method !== 'GET' || offlineReadRoute(path)?.kind !== 'todo' || !options.workspace?.key)
      return runtime.call(path, checked);
    return readWithSnapshot(path, checked);
  }};
}
