// Windows dictation for the voice buttons: hypotheses stream into the field while the user speaks.
// The website recorder keeps running so the same clip can be sent to the website (cloud) on request.
import { toast } from '../ui/toast.mjs';

export const SPEECH_MODE_KEY = 'haoduoyu.desktop.speechMode';
const SETTING_ID = 'desktop-speech-mode';
const READY_TIMEOUT = 6000;
const END_TIMEOUT = 2500;
const RETRY_VISIBLE_MS = 60000;

/** Chinese prompts and the system page (ms-settings:) that fixes each unavailable reason. */
export const SPEECH_HINTS = Object.freeze({
  'language-pack': {message:'本机还没有安装中文（简体，中国）语音包，已改用网站云端识别。', settings:'speech', label:'打开语音设置'},
  'speech-privacy': {message:'Windows 的“联机语音识别”已关闭，本机听写无法使用，已改用网站云端识别。', settings:'speech-privacy', label:'打开语音隐私设置'},
  'microphone-privacy': {message:'Windows 不允许桌面应用使用麦克风，请在隐私设置中打开。', settings:'microphone-privacy', label:'打开麦克风权限'},
  microphone: {message:'没有检测到可用的麦克风，请连接或启用麦克风。', settings:'sound', label:'打开声音设置'},
  network: {message:'Windows 听写需要联网，当前连不上微软语音服务，已改用网站云端识别。', settings:null, label:''},
  busy: {message:'另一段语音识别还在进行，已改用网站云端识别。', settings:null, label:''},
  error: {message:'Windows 听写暂时不可用，已改用网站云端识别。', settings:null, label:''},
});

const bridge = () => globalThis.__haoduoyuDesktopLocalSpeech === true &&
  typeof globalThis.chrome?.webview?.postMessage === 'function' ? globalThis.chrome.webview : null;

export function localSpeechAvailable() { return Boolean(bridge()); }

export function speechMode() {
  try { return localStorage.getItem(SPEECH_MODE_KEY) === 'cloud' ? 'cloud' : 'local'; }
  catch { return 'local'; }
}

export function setSpeechMode(mode) {
  try {
    if (mode === 'cloud') localStorage.setItem(SPEECH_MODE_KEY, 'cloud');
    else localStorage.removeItem(SPEECH_MODE_KEY);
    return true;
  } catch { return false; }
}

export function desktopSpeechSetting() {
  if (!bridge()) return '';
  const mode = speechMode();
  const option = (value, label) => '<label><input type="radio" name="' + SETTING_ID + '" value="' + value + '"' +
    (mode === value ? ' checked' : '') + '> ' + label + '</label>';
  return '<section class="card panel settings-offline-card" aria-label="语音识别方式" id="' + SETTING_ID + '">' +
    '<h2>语音识别方式</h2>' +
    option('local', '本地（默认）：Windows 听写，边说边出字') + option('cloud', '云端：录完后发到好多鱼网站，由 Google 识别') +
    '<p class="hint">本地方式由 Windows 处理录音（需开启“联机语音识别”，音频发往微软语音服务，不经过好多鱼网站）。' +
    '云端方式会把整段录音发到 haoduoyu.xyz。本地识别后也可以点“用云端重新识别”。</p>' +
    '<p id="' + SETTING_ID + '-status" class="hint" role="status"></p></section>';
}

if (typeof document !== 'undefined') document.addEventListener('change', event => {
  const input = event.target;
  if (!event.isTrusted || !bridge() || input?.name !== SETTING_ID || input.type !== 'radio') return;
  const status = document.getElementById(SETTING_ID + '-status');
  const saved = setSpeechMode(input.value);
  if (status) status.textContent = saved ? (input.value === 'cloud' ? '已改为云端识别。' : '已改为本地识别。') : '设置未保存，请重试。';
});

/**
 * Locates the text this session last wrote. Returns null when the user changed it,
 * in which case the session stops replacing that text.
 */
export function locateRegion(value, start, written) {
  if (start > value.length) return written ? null : value.length;
  if (value.slice(start, start + written.length) === written) return start;
  if (!written) return null;
  let best = null;
  for (let at = value.indexOf(written); at >= 0; at = value.indexOf(written, at + 1))
    if (best === null || Math.abs(at - start) < Math.abs(best - start)) best = at;
  return best;
}

/**
 * Replaces the session's region with `text`. Text outside the region and a selection outside
 * it are kept; a caret inside or right after the region follows the new text.
 */
export function writeSpeech(value, region, text, {selectionStart = null, selectionEnd = null, maxLength = null, isTodo = false} = {}) {
  let start = locateRegion(value, region.start, region.written);
  let written = region.written;
  let detached = false;
  if (start === null) {
    // The user edited the recognized text: keep their edit and continue at their caret.
    detached = true;
    written = '';
    start = Number.isInteger(selectionEnd) && selectionEnd <= value.length ? selectionEnd : value.length;
  }
  const before = value.slice(0, start);
  const after = value.slice(start + written.length);
  let spoken = String(text ?? '');
  if (isTodo) spoken = spoken.replace(/。+$/, '');
  if (spoken && before && /[A-Za-z0-9]$/.test(before) && /^[A-Za-z0-9]/.test(spoken)) spoken = ' ' + spoken;
  if (Number.isInteger(maxLength) && maxLength > 0) {
    const budget = Math.max(0, maxLength - before.length - after.length);
    if (spoken.length > budget) spoken = spoken.slice(0, budget);
  }
  const next = before + spoken + after;
  const end = start + written.length;
  const delta = spoken.length - written.length;
  // A bare caret at the insertion point follows the dictated text; a selection ending there stays put.
  const followsText = selectionStart === selectionEnd && !written.length;
  const move = position => {
    if (position < start) return position;
    if (position === start) return followsText ? start + spoken.length : position;
    if (position < end) return start + spoken.length;
    return position + delta;
  };
  const keepSelection = Number.isInteger(selectionStart) && Number.isInteger(selectionEnd) && !detached;
  return {
    value: next,
    region: {start, written: spoken},
    selectionStart: keepSelection ? move(selectionStart) : start + spoken.length,
    selectionEnd: keepSelection ? move(selectionEnd) : start + spoken.length,
    detached,
  };
}

let hooks = null;
/** Called once from voice-input.mjs with its private helpers. */
export function installLocalSpeech(value) { hooks = value; }

let styleInstalled = false;
function installStyle() {
  if (styleInstalled || typeof document === 'undefined') return;
  styleInstalled = true;
  const style = document.createElement('style');
  style.dataset.desktopLocalSpeech = '';
  style.textContent =
    '.voice-listening{outline:2px dashed var(--color-base-primary);outline-offset:2px}' +
    '.voice-interim-badge{display:inline-block;margin-inline-start:8px;font-size:12px;color:var(--color-base-text-secondary)}' +
    '.voice-speech-notice{display:flex;flex-wrap:wrap;gap:8px;align-items:center;margin-top:6px;font-size:13px;color:var(--color-base-text-secondary)}';
  document.head.append(style);
}

function maxLengthFor(session, target) {
  return target.maxLength > 0 ? target.maxLength : session.targetType === 'todo' ? 500 : null;
}

function paint(session, final) {
  const local = session.local;
  const target = session.targetEl;
  if (!target?.isConnected || target.disabled || target.readOnly) return;
  // A textarea keeps its caret and selection while the voice button has focus, so both are always kept.
  const caretAt = Number.isInteger(target.selectionEnd) ? target.selectionEnd : target.value.length;
  if (locateRegion(target.value, local.region.start, local.region.written) === null) {
    // The user edited the recognized text: earlier phrases now belong to their edit,
    // and new speech continues at their caret.
    local.committed = '';
    local.region = {start: caretAt, written: ''};
  }
  const text = local.committed + local.interim;
  if (text === local.region.written && !final) return;
  const result = writeSpeech(target.value, local.region, text, {
    selectionStart: target.selectionStart,
    selectionEnd: target.selectionEnd,
    maxLength: maxLengthFor(session, target),
    isTodo: session.targetType === 'todo',
  });
  local.region = result.region;
  if (target.value !== result.value) {
    target.value = result.value;
    local.dirty = true;
  }
  try { target.setSelectionRange(result.selectionStart, result.selectionEnd); } catch {}
  // Drafts are saved for finished phrases only, not for every hypothesis.
  if (final && local.dirty) {
    local.dirty = false;
    target.dispatchEvent(new Event('input', {bubbles:true}));
  }
  markInterim(session, Boolean(local.interim) && !final);
}

function markInterim(session, interim) {
  const target = session.targetEl;
  const local = session.local;
  if (!target) return;
  target.classList.toggle('voice-listening', local.state === 'listening');
  if (interim && !local.badge?.isConnected && session.button?.isConnected) {
    local.badge = document.createElement('span');
    local.badge.className = 'voice-interim-badge';
    local.badge.setAttribute('role', 'status');
    local.badge.textContent = '识别中…';
    session.button.after(local.badge);
  } else if (!interim && local.badge) {
    local.badge.remove();
    local.badge = null;
  }
}

function clearMarks(session) {
  session.targetEl?.classList.remove('voice-listening');
  session.local?.badge?.remove();
  if (session.local) session.local.badge = null;
}

let currentNotice = null;
/** Shows a hint with a button that opens the matching Windows settings page. */
export function showSpeechNotice(session, reason) {
  const hint = SPEECH_HINTS[reason] || SPEECH_HINTS.error;
  const anchor = session.button?.closest?.('form, .note-entry') || session.button?.parentElement;
  if (!hint.settings || !anchor?.isConnected) {
    toast(hint.message, true);
    return null;
  }
  currentNotice?.remove();
  const notice = currentNotice = document.createElement('div');
  notice.className = 'voice-speech-notice';
  notice.setAttribute('role', 'alert');
  const text = document.createElement('span');
  text.textContent = hint.message;
  const open = document.createElement('button');
  open.type = 'button';
  open.className = 'btn text';
  open.textContent = hint.label;
  open.onclick = () => { try { bridge()?.postMessage(['haoduoyu:speech-settings', hint.settings]); } catch {} };
  const close = document.createElement('button');
  close.type = 'button';
  close.className = 'btn text';
  close.textContent = '知道了';
  close.onclick = () => { notice.remove(); if (currentNotice === notice) currentNotice = null; };
  notice.append(text, open, close);
  anchor.append(notice);
  return notice;
}

function onMessage(session, {data}) {
  const local = session.local;
  if (data?.type !== 'haoduoyu:speech' || data.id !== local.id || local.state === 'ended' || local.state === 'failed') return;
  if (data.event === 'ready') {
    local.state = 'listening';
    markInterim(session, false);
  } else if (data.event === 'hypothesis' && typeof data.text === 'string') {
    if (local.state === 'starting') local.state = 'listening';
    local.interim = data.text;
    paint(session, false);
  } else if (data.event === 'result' && typeof data.text === 'string') {
    local.committed += data.text;
    local.interim = '';
    local.phrases++;
    paint(session, true);
  } else if (data.event === 'end') {
    local.endReason = data.reason;
    local.interim = '';
    const failed = local.phrases === 0 && ['network', 'microphone', 'error'].includes(data.reason);
    local.state = failed ? 'failed' : 'ended';
    if (failed) local.reason = data.reason;
    paint(session, true);
    clearMarks(session);
    local.settle();
    // Silence timeout: stop the recorder too, which finishes the session as if the user clicked stop.
    if (!session.stopping && !session.cancelled) hooks?.finishRecording(session);
  } else if (data.event === 'unavailable') {
    local.state = 'failed';
    local.reason = typeof data.reason === 'string' ? data.reason : 'error';
    clearMarks(session);
    local.settle();
    // Tell the user now; the recorder keeps going and the clip goes to the website when they stop.
    local.noticeShown = true;
    showSpeechNotice(session, local.reason);
  }
}

/** Starts Windows dictation for a recording session when the desktop host supports it. */
export function startLocalSpeech(session) {
  const host = bridge();
  if (!host || speechMode() !== 'local' || !session?.abort) return false;
  installStyle();
  dismissCloudRetry();
  currentNotice?.remove();
  currentNotice = null;
  let settle;
  const settled = new Promise(resolve => { settle = resolve; });
  const local = session.local = {
    id: crypto.randomUUID(), state: 'starting', committed: '', interim: '', phrases: 0,
    // Dictation goes after the caret or selection; text the user already typed or selected is never replaced.
    region: {start: Number.isInteger(session.selectionEnd) ? session.selectionEnd : session.targetEl.value.length, written: ''},
    reason: null, endReason: null, badge: null, settled, settle: () => settle(),
  };
  const receive = event => onMessage(session, event);
  host.addEventListener('message', receive);
  local.release = () => host.removeEventListener('message', receive);
  session.abort.signal.addEventListener('abort', () => {
    clearTimeout(local.readyTimer);
    if (local.state === 'ended' || local.state === 'failed') return;
    try { host.postMessage(['haoduoyu:speech-cancel', local.id]); } catch {}
    // Cancelling keeps finished phrases and drops the unfinished hypothesis.
    local.interim = '';
    local.state = 'ended';
    paint(session, true);
    clearMarks(session);
    local.release();
    local.settle();
  }, {once:true});
  local.readyTimer = setTimeout(() => {
    if (local.state !== 'starting') return;
    local.state = 'failed';
    local.reason = 'error';
    try { host.postMessage(['haoduoyu:speech-cancel', local.id]); } catch {}
    local.settle();
  }, READY_TIMEOUT);
  try { host.postMessage(['haoduoyu:speech-start', local.id]); }
  catch { local.state = 'failed'; local.reason = 'error'; local.settle(); }
  return true;
}

function wait(promise, ms) {
  let timer;
  return Promise.race([promise, new Promise(resolve => { timer = setTimeout(resolve, ms); })])
    .finally(() => clearTimeout(timer));
}

/**
 * Called when the recorder stops. Returns true when Windows dictation handled the clip;
 * false means the caller should use the website (cloud) path.
 */
export async function finishLocalSpeech(session, blob) {
  const local = session.local;
  if (!local) return false;
  clearTimeout(local.readyTimer);
  const host = bridge();
  if (local.state === 'starting' || local.state === 'listening') {
    try { host?.postMessage(['haoduoyu:speech-stop', local.id]); } catch {}
    await wait(local.settled, END_TIMEOUT);
    if (local.state === 'starting' || local.state === 'listening') {
      // The host did not confirm in time: keep what was finalized and drop the hypothesis.
      try { host?.postMessage(['haoduoyu:speech-cancel', local.id]); } catch {}
      local.interim = '';
      local.state = local.phrases ? 'ended' : 'failed';
      local.reason ??= 'error';
      paint(session, true);
    }
  }
  clearMarks(session);
  local.release?.();
  if (session.cancelled) return true;
  if (local.state === 'failed') {
    if (!local.noticeShown) showSpeechNotice(session, local.reason);
    return false;
  }
  const text = local.region.written;
  if (!text.trim()) toast('没有听清说话内容，可以点“用云端重新识别”。', true);
  if (blob?.size) offerCloudRetry(session, blob);
  return true;
}

let pendingRetry = null;
/** Removes the “用云端重新识别” button, e.g. when a new recording starts. */
export function dismissCloudRetry() {
  if (!pendingRetry) return;
  clearTimeout(pendingRetry.timer);
  pendingRetry.button.remove();
  pendingRetry = null;
}

/** Adds a temporary “用云端重新识别” button that sends the same clip through the existing website flow. */
export function offerCloudRetry(session, blob) {
  const button = session.button;
  if (!button?.isConnected || !hooks) return null;
  dismissCloudRetry();
  const retry = document.createElement('button');
  retry.type = 'button';
  retry.className = 'btn text voice-cloud-retry';
  retry.textContent = '用云端重新识别';
  retry.title = '把刚才这段录音发到好多鱼网站，由 Google 识别并替换本地结果';
  const current = pendingRetry = {button: retry, timer: setTimeout(() => dismissCloudRetry(), RETRY_VISIBLE_MS)};
  retry.onclick = async () => {
    if (pendingRetry === current) dismissCloudRetry();
    const target = session.targetEl;
    if (!target?.isConnected) return;
    // Replace the local result when it is still unchanged, otherwise insert at the caret.
    const written = session.local.region.written;
    const at = written ? locateRegion(target.value, session.local.region.start, written) : null;
    const retrySession = {
      ...session,
      cancelled: false,
      abort: new AbortController(),
      selectionStart: at ?? target.selectionStart,
      selectionEnd: at === null ? target.selectionEnd : at + written.length,
    };
    button.dataset.voiceIdleHtml = button.innerHTML;
    try { await hooks.transcribeAndApply(retrySession, blob); }
    finally { hooks.restoreButton(retrySession); }
  };
  button.after(retry);
  return retry;
}
