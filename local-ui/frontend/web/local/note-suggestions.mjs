import {LOCAL_SCOPE} from './common.mjs';
import {periodFits, RECURRENCES, validPeriod} from '../../shared/todo-period.mjs';

const preferenceKey = LOCAL_SCOPE + ':website-note-suggestions';
const settingId = 'desktop-website-note-suggestions';
const unavailable = Object.freeze({needs_model:false, off:true});
const periods = new Set(['none','day','deadline','this_week','next_week','this_month','next_month','every_week','every_month']);
const bridge = () => globalThis.__haoduoyuDesktopNoteSuggestions === true ? globalThis.chrome?.webview : null;

export function desktopNoteSuggestionsEnabled() {
  try { return Boolean(bridge()) && localStorage.getItem(preferenceKey) === 'enabled'; }
  catch { return false; }
}

export function desktopNoteSuggestionSetting() {
  if (!bridge()) return '';
  return '<section class="card panel settings-offline-card" aria-label="网站 AI 建议">' +
    '<h2>网站 AI 建议</h2><label for="' + settingId + '"><input type="checkbox" id="' + settingId + '"' +
    (desktopNoteSuggestionsEnabled() ? ' checked' : '') + '> 同意使用网站 AI 建议</label>' +
    '<p class="hint">开启后，保存碎碎念会把该条正文、可用标签名和已贴标签发到 haoduoyu.xyz，交由网站配置的模型处理。' +
    '使用「转成待办」会发送当前想法或碎碎念的正文。建议由你确认后保存。</p>' +
    '<p id="' + settingId + '-status" class="hint" role="status"></p></section>';
}

if (typeof document !== 'undefined') document.addEventListener('change', event => {
  const input = event.target;
  if (!event.isTrusted || !bridge() || input?.id !== settingId || input.type !== 'checkbox') return;
  const status = document.getElementById(settingId + '-status');
  try {
    if (input.checked) localStorage.setItem(preferenceKey, 'enabled');
    else localStorage.removeItem(preferenceKey);
    if (status) status.textContent = input.checked ? '网站 AI 建议已开启。' : '网站 AI 建议已关闭。';
  } catch {
    input.checked = desktopNoteSuggestionsEnabled();
    if (status) status.textContent = '设置未保存，请重试。';
  }
});

const labelList = values => Array.isArray(values) ? [...new Set(values.filter(value => typeof value === 'string' &&
  value.trim() && value.length <= 40 && [...value].length <= 32 && value.isWellFormed() && !/[\p{Cc}]/u.test(value)))].slice(0,40) : [];
function validDate(value) {
  if (typeof value !== 'string' || !/^(?!0000)\d{4}-\d{2}-\d{2}$/.test(value)) return false;
  const date = new Date(value + 'T00:00:00Z');
  return Number.isFinite(date.getTime()) && date.toISOString().slice(0,10) === value;
}
function projectTodo(value) {
  if (typeof value?.text !== 'string' || !value.text.trim() || value.text.length > 500 || !value.text.isWellFormed() ||
      /[\p{Cc}]/u.test(value.text) ||
      !periods.has(value.when) || value.when === 'day' && !validDate(value.date) ||
      value.when === 'deadline' && !validDate(value.due_date)) return null;
  const period = validPeriod(value.period) ? value.period : null;
  const recurrence = RECURRENCES.includes(value.recurrence) && periodFits(period, value.recurrence) ? value.recurrence : null;
  return {text:value.text.trim(), when:value.when, inferred:value.inferred === true,
    date:validDate(value.date) ? value.date : null, due_date:validDate(value.due_date) ? value.due_date : null,
    ...(period ? {period} : {}), ...(recurrence ? {recurrence} : {})};
}

function projectResult(value, request, idea) {
  if (value?.needs_model !== true) return unavailable;
  const todos = (Array.isArray(value.todos) ? value.todos : [value.todo]).slice(0,8).map(projectTodo).filter(Boolean);
  if (idea) return todos[0] ? {needs_model:true, todo:todos[0].text} : unavailable;
  const labels = labelList(value.labels).filter(label => request.labels.includes(label) && !request.current.includes(label)).slice(0,3);
  return {needs_model:true, todo:todos[0] ?? null, todos, labels};
}

export async function requestDesktopNoteSuggestion(input, {idea = false, signal} = {}) {
  const webview = bridge(), text = typeof input?.text === 'string' ? input.text.trim() : '';
  if (!desktopNoteSuggestionsEnabled() || signal?.aborted || !text.isWellFormed() ||
      text.length > 4000 || [...text].length < 4 ||
      /[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f-\u009f]/.test(text)) return unavailable;
  const body = {text, labels:idea ? [] : labelList(input.labels), current:idea ? [] : labelList(input.current)};
  if (new TextEncoder().encode(JSON.stringify(body)).length > 16 * 1024) return unavailable;
  const id = crypto.randomUUID();
  return new Promise(resolve => {
    const finish = (data, cancel = false) => {
      clearTimeout(timeout);
      signal?.removeEventListener('abort', aborted);
      webview.removeEventListener('message', receive);
      if (cancel) {
        try { webview.postMessage(['haoduoyu:note-suggestion-cancel', id]); } catch { /* Host may have closed. */ }
      }
      resolve(data);
    };
    const aborted = () => finish(unavailable, true);
    const receive = ({data}) => {
      if (data?.type === 'haoduoyu:note-suggestion-result' && data.id === id) {
        finish(desktopNoteSuggestionsEnabled() ? projectResult(data.data, body, idea) : unavailable);
      }
    };
    const timeout = setTimeout(aborted, 27000);
    signal?.addEventListener('abort', aborted, {once:true});
    webview.addEventListener('message', receive);
    try { webview.postMessage(['haoduoyu:note-suggestion-send', id, body]); }
    catch { finish(unavailable); }
  });
}
