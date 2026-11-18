import {openOfflineDB} from '../frontend/web/offline/db.mjs';
import {createPublicWorkbenchPrototype} from './public-workspace.mjs';
import {readDatedTodoSnapshot} from './dated-todo-snapshot.mjs';

const bridge = window.chrome.webview;
const pending = new Map();
const date = document.querySelector('#sync-date');
const status = document.querySelector('#sync-status');
const items = document.querySelector('#sync-items');
const recent = document.querySelector('#sync-recent');
const history = document.querySelector('#sync-history');
const view = document.querySelector('#sync-view');
const review = document.querySelector('#sync-review');
const controls = [date, recent, history, view, review];
const db = openOfflineDB({name: 'haoduoyu-website-readonly-v1'});
void db.catch(() => {});
// This origin and database are exclusive to the read-only window. No local
// business database, recovery directory, or native write bridge is shared.
const profileId = '3b50e011-f628-4301-9ce5-61cc135ab4d1';
let sequence = 0, online = false, runtime, running = false;
date.value = new Date(Date.now() + 8 * 3600000).toISOString().slice(0, 10);

const offline = () => Object.assign(new Error('离线'), {code: 'NETWORK_UNAVAILABLE'});
bridge.addEventListener('message', ({data}) => {
  const finish = pending.get(data?.id);
  if (finish) finish(data.response);
});
function request(path, input = {}) {
  input.signal?.throwIfAborted();
  if (!online) return Promise.reject(offline());
  if (input.method && input.method !== 'GET' || input.body !== undefined)
    return Promise.reject(Object.assign(new Error('只读同步'), {code: 'DESKTOP_SYNC_ROUTE_DENIED'}));
  return new Promise((resolve, reject) => {
    const id = ++sequence;
    const finish = response => {
      if (!pending.delete(id)) return;
      clearTimeout(timer);
      input.signal?.removeEventListener('abort', abort);
      if (!response || response.error) reject(Object.assign(new Error(response?.error?.code || 'NETWORK_UNAVAILABLE'),
        response?.error || {code: 'NETWORK_UNAVAILABLE'}));
      else resolve(response.value);
    };
    const abort = () => finish(null);
    const timer = setTimeout(abort, path === '/desktop/download-v-review' ? 250000 : 30000);
    pending.set(id, finish);
    input.signal?.addEventListener('abort', abort, {once: true});
    try { bridge.postMessage({id, path}); } catch { abort(); }
  });
}

async function openRuntime() {
  if (runtime) return runtime;
  const instance = await createPublicWorkbenchPrototype({
    db: await db, request, profileId, windowedSnapshot: true, online: () => online,
  });
  // All downloads here are started by a user command.
  const inert = {addEventListener() {}, removeEventListener() {}};
  instance.start({window: inert, document: {...inert, visibilityState: 'hidden'}, BroadcastChannel: null});
  instance.stop();
  runtime = instance;
  return instance;
}

async function showDay(workbench, day) {
  const result = await readDatedTodoSnapshot({db: await db, workspace: workbench.workspace,
    date: day, now: Date.now, windowedSnapshot: true});
  items.replaceChildren(...(result?.items ?? []).map(item => {
    const row = document.createElement('li');
    row.textContent = (item.completed ? '已完成　' : '') + item.text + (item.note ? '\n' + item.note : '');
    return row;
  }));
  if (!result) return '所选日期尚无完整缓存。';
  return result.items.length ? `所选日期有 ${result.items.length} 条已缓存待办。` : '所选日期已核对，没有待办。';
}

function explain(error) {
  if (error?.code === 'REVIEW_PRIMARY_ONLY') return '请从主工作区的设置下载复盘。';
  if (error?.code === 'REVIEW_TOO_LARGE') return '网站复盘资料超过此版本的完整下载上限。';
  if (error?.code === 'REVIEW_INVALID' || error?.code === 'REVIEW_CACHE_INVALID') return '网站复盘资料未通过完整性核对。';
  if (error?.status === 409 || error?.code === 'REVIEW_CHANGED') return '网站复盘在下载期间更新了，请重试。';
  if (error?.status === 426 || error?.code === 'SNAPSHOT_UPGRADE_REQUIRED') return '网站已停用当前下载协议，请更新候选。';
  if (error?.status === 429 || error?.code === 'SNAPSHOT_RATE_LIMIT') return '网站暂时限流，请稍后再试。';
  if (error?.code === 'OFFLINE_SCOPE_CHANGED') return '网站工作区已变化。';
  if (error?.code === 'NETWORK_UNAVAILABLE' || error?.code === 'OFFLINE_NETWORK') return '暂时无法连接网站。';
  return '本次未能完成。';
}

async function run(action) {
  if (running || (action === 'view' || action === 'history') && !date.reportValidity()) return;
  running = true;
  const day = date.value;
  controls.forEach(control => {control.disabled = true;});
  status.textContent = action === 'view' ? '正在核对缓存…' : '正在下载…';
  status.dataset.state = 'busy';
  items.replaceChildren();
  online = action !== 'view';
  try {
    if (action === 'review') {
      const result = await request('/desktop/download-v-review');
      status.textContent = `「V字」复盘下载完成，共 ${result.rows} 条。关闭此窗口，在左侧打开「内容复盘」查看。`;
      status.dataset.state = 'done';
      return;
    }
    const workbench = await openRuntime();
    if (action === 'view') {
      let identity;
      try { identity = await workbench.call('/auth/me'); } catch (error) {
        if (error.code !== 'NETWORK_UNAVAILABLE') throw error;
      }
      status.textContent = identity ? await showDay(workbench, day) : '所选日期尚无完整缓存。';
    } else {
      if (!workbench.state.scope) await workbench.call('/auth/me');
      if (action === 'history') {
        const result = await workbench.downloadDate(day);
        status.textContent = result.status === 'synced' ? '指定日期下载完成。' : '下载暂缓，已保存缓存仍可查看。';
        status.textContent += await showDay(workbench, day);
      } else {
        const state = await workbench.sync({rerun: true});
        if (state.error || state.snapshotUpgradeRequired)
          throw Object.assign(new Error(state.error || ''), {code: state.snapshotUpgradeRequired ? 'SNAPSHOT_UPGRADE_REQUIRED' : state.snapshotErrorCode});
        status.textContent = state.snapshotPullStatus === 'synced' ? '最近 60 天下载完成。' : '下载暂缓，已保存缓存仍可查看。';
        status.textContent += await showDay(workbench, day);
      }
    }
    status.dataset.state = 'done';
  } catch (error) {
    status.textContent = error?.code === 'IMPORT_STATE_UNKNOWN' ? '缓存保存结果待核对，请重新打开主工作区的「内容复盘」查看。' :
      action === 'view' && error?.code === 'NETWORK_UNAVAILABLE' ?
      '所选日期尚无完整缓存。' : explain(error) + ' 已保存的缓存保留。';
    status.dataset.state = 'error';
  } finally {
    online = false;
    controls.forEach(control => {control.disabled = false;});
    running = false;
  }
}

recent.addEventListener('click', () => void run('recent'));
history.addEventListener('click', () => void run('history'));
view.addEventListener('click', () => void run('view'));
review.addEventListener('click', () => void run('review'));
