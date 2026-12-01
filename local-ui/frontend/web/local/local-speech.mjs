// Windows dictation for the voice buttons: hypotheses stream into the field while the user speaks.
// The website recorder keeps running so the same clip can be sent to the website (cloud) on request.
//
// Rules that keep the user's own text safe:
// - A session only rewrites its own region. Every edit made since the last write is located by
//   comparing values; an edit that touches the region hands that text to the user (the region is
//   detached) and new speech continues at the caret. Ambiguous edits are treated as touching.
// - Nothing is written while an IME composition is open, and focus is never taken.
// - Every write fires `input`, so drafts and the close snapshot always see what is on screen.
// - Stopping, cancelling, hiding to the tray or closing keeps the text that is on screen.
import { toast } from '../ui/toast.mjs';

export const SPEECH_MODE_KEY = 'haoduoyu.desktop.speechMode';
const SETTING_ID = 'desktop-speech-mode';
const READY_TIMEOUT = 6000;
const END_TIMEOUT = 2500;
const RETRY_VISIBLE_MS = 60000;
const EDITABLE = 'textarea,input:not([type]),input[type=text],input[type=search],[contenteditable=true]';

/** Chinese prompts and the system page (ms-settings:) that fixes each unavailable reason. */
export const SPEECH_HINTS = Object.freeze({
  'language-pack': {message:'本机还没有安装中文（简体，中国）语音包，已改用网站云端识别。', settings:'speech', label:'打开语音设置'},
  'speech-privacy': {message:'Windows 的“联机语音识别”已关闭，本机听写无法使用，已改用网站云端识别。', settings:'speech-privacy', label:'打开语音隐私设置'},
  // Windows dictation could not use the microphone although the page recorder could: the clip goes to the website.
  'microphone-privacy': {message:'Windows 听写没有获得麦克风权限，已改用网站云端识别。', settings:'microphone-privacy', label:'打开麦克风权限'},
  microphone: {message:'Windows 听写找不到可用的麦克风，已改用网站云端识别。', settings:'sound', label:'打开声音设置'},
  // The page recorder itself could not start: nothing was recorded or sent.
  'record-microphone-privacy': {message:'没有麦克风权限，无法录音。请在 Windows 隐私设置中允许桌面应用使用麦克风，然后重试。', settings:'microphone-privacy', label:'打开麦克风权限'},
  'record-microphone': {message:'没有检测到可用的麦克风，无法录音。请连接或启用麦克风后重试。', settings:'sound', label:'打开声音设置'},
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
 * The range of `oldValue` that changed in `newValue`, widened to every single-edit explanation
 * (repeated characters make the exact position ambiguous). Several edits are covered as one.
 */
export function editRange(oldValue, newValue) {
  const shorter = Math.min(oldValue.length, newValue.length);
  let prefix = 0;
  while (prefix < shorter && oldValue[prefix] === newValue[prefix]) prefix++;
  let suffix = 0;
  while (suffix < shorter && oldValue[oldValue.length - 1 - suffix] === newValue[newValue.length - 1 - suffix]) suffix++;
  const start = Math.min(prefix, shorter - suffix);
  const oldEnd = oldValue.length - Math.min(suffix, shorter - prefix);
  return {start, oldEnd, delta: newValue.length - oldValue.length};
}

/**
 * Brings an anchor ({start, written, lastValue}) up to date with `value`. Edits before the region shift
 * it; edits after it leave it alone; an edit touching a written region detaches it and records in
 * `after` where text following both the region and the edit now starts. An empty region (the insertion
 * point) moves after text typed exactly there. Returns false when detached.
 */
export function syncAnchor(anchor, value) {
  if (anchor.detached) return false;
  if (value === anchor.lastValue) return true;
  const edit = editRange(anchor.lastValue, value);
  const end = anchor.start + anchor.written.length;
  anchor.lastValue = value;
  if (edit.oldEnd < anchor.start || (!anchor.written && edit.oldEnd === anchor.start && edit.start < anchor.start)) {
    anchor.start += edit.delta;
  } else if (edit.start > end) {
    // Unchanged.
  } else if (!anchor.written) {
    anchor.start = Math.min(value.length, edit.oldEnd + edit.delta);
  } else {
    anchor.detached = true;
    anchor.after = Math.min(value.length, Math.max(end, edit.oldEnd) + edit.delta);
    return false;
  }
  return true;
}

/**
 * Replaces the anchor's region in `value` with `text`. The anchor must be in sync. A selection
 * outside the region is kept; a bare caret at the insertion point or after the region follows the text.
 */
export function writeSpeech(value, anchor, text, {selectionStart = null, selectionEnd = null, maxLength = null, isTodo = false} = {}) {
  const {start, written} = anchor;
  const before = value.slice(0, start);
  const after = value.slice(start + written.length);
  let spoken = String(text ?? '');
  if (isTodo) spoken = spoken.replace(/。+$/, '');
  if (spoken && before && /[A-Za-z0-9]$/.test(before) && /^[A-Za-z0-9]/.test(spoken)) spoken = ' ' + spoken;
  if (Number.isInteger(maxLength) && maxLength > 0) {
    const budget = Math.max(0, maxLength - before.length - after.length);
    if (spoken.length > budget) spoken = spoken.slice(0, budget);
  }
  const end = start + written.length;
  const delta = spoken.length - written.length;
  const followsText = selectionStart === selectionEnd && !written.length;
  const move = position => {
    if (position < start) return position;
    if (position === start) return followsText ? start + spoken.length : position;
    if (position < end) return start + spoken.length;
    return position + delta;
  };
  const known = Number.isInteger(selectionStart) && Number.isInteger(selectionEnd);
  return {
    value: before + spoken + after,
    written: spoken,
    selectionStart: known ? move(selectionStart) : start + spoken.length,
    selectionEnd: known ? move(selectionEnd) : start + spoken.length,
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

const usable = target => Boolean(target?.isConnected && !target.disabled && !target.readOnly);
const maxLengthFor = (session, target) => target.maxLength > 0 ? target.maxLength : session.targetType === 'todo' ? 500 : null;

/** Writes `text` into the anchor's region of the session's field, keeping the user's caret and selection. */
function writeRegion(session, anchor, text) {
  const target = session.targetEl;
  const result = writeSpeech(target.value, anchor, text, {
    selectionStart: target.selectionStart, selectionEnd: target.selectionEnd,
    maxLength: maxLengthFor(session, target), isTodo: session.targetType === 'todo',
  });
  anchor.written = result.written;
  if (target.value === result.value) return;
  target.value = result.value;
  try { target.setSelectionRange(result.selectionStart, result.selectionEnd); } catch {}
  anchor.lastValue = target.value;
  target.dispatchEvent(new Event('input', {bubbles:true}));
  // Input handlers may normalize the value; edits they make are the user's side from now on.
  anchor.lastValue = target.value;
}

function paint(session) {
  const local = session.local;
  const target = session.targetEl;
  if (!usable(target)) return;
  if (local.composing) { local.paintPending = true; return; }
  if (!syncAnchor(local, target.value)) {
    // The user changed recognized text: it is theirs now. Phrases not yet on screen and the
    // current hypothesis continue right after the edited text.
    local.committed = local.committed.slice(local.shownCommitted);
    local.shownCommitted = 0;
    local.detached = false;
    local.written = '';
    local.start = local.after;
    local.lastValue = target.value;
  }
  writeRegion(session, local, local.committed + local.interim);
  local.shownCommitted = local.committed.length;
  markInterim(session, Boolean(local.interim) && local.state === 'listening');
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

let currentNotice = null;
function dismissNotice() {
  currentNotice?.remove();
  currentNotice = null;
}

function noticeButton(label, onclick) {
  const button = document.createElement('button');
  button.type = 'button';
  button.className = 'btn text';
  button.textContent = label;
  button.onclick = onclick;
  return button;
}

function showNotice(anchorButton, message, actions) {
  const anchor = anchorButton?.closest?.('form, .note-entry') || anchorButton?.parentElement;
  if (!anchor?.isConnected || typeof document === 'undefined') return null;
  dismissNotice();
  const notice = currentNotice = document.createElement('div');
  notice.className = 'voice-speech-notice';
  notice.setAttribute('role', 'alert');
  const text = document.createElement('span');
  text.textContent = message;
  notice.append(text, ...actions, noticeButton('知道了', () => { if (currentNotice === notice) dismissNotice(); else notice.remove(); }));
  anchor.append(notice);
  return notice;
}

/** Shows a hint with a button that opens the matching Windows settings page. */
export function showSpeechNotice(session, reason) {
  const hint = SPEECH_HINTS[reason] || SPEECH_HINTS.error;
  const notice = hint.settings && showNotice(session.button, hint.message, [noticeButton(hint.label, () => {
    try { bridge()?.postMessage(['haoduoyu:speech-settings', hint.settings]); } catch {}
  })]);
  if (!notice) toast(hint.message, true);
  return notice || null;
}

/** The page recorder could not start (before any dictation). Returns false when the website toast fits better. */
export function showMicrophoneProblem(button, error) {
  if (!bridge()) return false;
  const name = error?.name || '';
  const reason = name === 'NotAllowedError' || name === 'PermissionDeniedError' || name === 'SecurityError' ? 'record-microphone-privacy'
    : name === 'NotFoundError' || name === 'DevicesNotFoundError' || name === 'OverconstrainedError' ? 'record-microphone' : null;
  if (!reason) return false;
  installStyle();
  showSpeechNotice({button}, reason);
  return true;
}

/** Releases everything a session holds on the page. Safe to call more than once. */
function teardown(session) {
  const local = session.local;
  if (!local) return;
  clearTimeout(local.readyTimer);
  for (const release of local.releases.splice(0)) {
    try { release(); } catch {}
  }
  session.targetEl?.classList.remove('voice-listening');
  local.badge?.remove();
  local.badge = null;
}

function listen(local, target, type, handler, options) {
  target.addEventListener(type, handler, options);
  local.releases.push(() => target.removeEventListener(type, handler, options));
}

/** Keeps everything on screen: an unfinished hypothesis becomes part of the text. */
function keepVisible(session) {
  const local = session.local;
  local.composing = false;
  local.committed += local.interim;
  local.interim = '';
  paint(session);
}

function onMessage(session, {data}) {
  const local = session.local;
  if (data?.type !== 'haoduoyu:speech' || data.id !== local.id || local.state !== 'starting' && local.state !== 'listening') return;
  if (data.event === 'ready') {
    local.state = 'listening';
    markInterim(session, false);
  } else if (data.event === 'hypothesis' && typeof data.text === 'string') {
    local.state = 'listening';
    local.interim = data.text;
    paint(session);
  } else if (data.event === 'result' && typeof data.text === 'string') {
    local.committed += data.text;
    local.interim = '';
    local.phrases++;
    paint(session);
  } else if (data.event === 'end') {
    const shown = Boolean(local.committed || local.interim);
    const abnormal = ['network', 'microphone', 'error'].includes(data.reason);
    local.state = abnormal && !shown ? 'failed' : 'ended';
    if (local.state === 'failed') local.reason = data.reason;
    keepVisible(session);
    teardown(session);
    if (abnormal && shown) {
      // Interrupted after some text: keep it and say so; the same clip can still go to the website.
      const why = data.reason === 'network' ? '网络中断' : data.reason === 'microphone' ? '麦克风断开' : '出错';
      toast(`Windows 听写${why}，已保留识别出的文字。可以点“用云端重新识别”。`, true);
    }
    local.settle();
    // Silence timeout or an interruption: stop the recorder too, as if the user clicked stop.
    if (!session.stopping && !session.cancelled) hooks?.finishRecording(session);
  } else if (data.event === 'unavailable') {
    local.state = 'failed';
    local.reason = typeof data.reason === 'string' ? data.reason : 'error';
    teardown(session);
    local.settle();
    // Tell the user now; the recorder keeps going and the clip goes to the website when they stop.
    local.noticeShown = true;
    showSpeechNotice(session, local.reason);
  }
}

/**
 * Called for every desktop recording. Tracks where speech goes in the field (also for the website
 * path) and, in the local mode, starts Windows dictation.
 */
export function startLocalSpeech(session) {
  const host = bridge();
  const target = session?.targetEl;
  if (!host || !session.abort || !target) return false;
  installStyle();
  dismissCloudRetry();
  dismissNotice();
  let settle;
  const settled = new Promise(resolve => { settle = resolve; });
  const local = session.local = {
    id: crypto.randomUUID(), state: speechMode() === 'local' ? 'starting' : 'off',
    committed: '', interim: '', shownCommitted: 0, phrases: 0,
    // Speech goes after the caret or selection; text the user typed or selected is never replaced.
    start: Number.isInteger(session.selectionEnd) ? session.selectionEnd : target.value.length,
    written: '', lastValue: target.value, detached: false, after: 0,
    composing: false, paintPending: false,
    reason: null, badge: null, releases: [], settled, settle: () => settle(),
  };
  // Cancelling (page change, tray hide, closing) keeps what is on screen and releases everything.
  listen(local, session.abort.signal, 'abort', () => {
    if (local.state === 'starting' || local.state === 'listening') {
      try { host.postMessage(['haoduoyu:speech-cancel', local.id]); } catch {}
      local.state = 'ended';
      keepVisible(session);
    }
    teardown(session);
    local.settle();
  }, {once:true});
  if (local.state === 'off') return true;

  listen(local, host, 'message', event => onMessage(session, event));
  // Never write into an open IME composition; catch up when it is committed.
  listen(local, target, 'compositionstart', () => { local.composing = true; });
  listen(local, target, 'compositionend', () => {
    local.composing = false;
    setTimeout(() => {
      if (!local.paintPending || local.composing) return;
      local.paintPending = false;
      if (local.state === 'starting' || local.state === 'listening') paint(session);
    }, 0);
  });
  // Moving to another text field ends dictation instead of writing into a field the user left.
  if (typeof document !== 'undefined' && document.addEventListener) listen(local, document, 'focusin', event => {
    const field = event.target;
    if (field !== target && field?.matches?.(EDITABLE) && !session.stopping && !session.cancelled) hooks?.finishRecording(session);
  }, true);
  local.readyTimer = setTimeout(() => {
    if (local.state !== 'starting') return;
    local.state = 'failed';
    local.reason = 'error';
    try { host.postMessage(['haoduoyu:speech-cancel', local.id]); } catch {}
    teardown(session);
    local.settle();
  }, READY_TIMEOUT);
  try { host.postMessage(['haoduoyu:speech-start', local.id]); }
  catch { local.state = 'failed'; local.reason = 'error'; teardown(session); local.settle(); }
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
  if (local.state === 'starting' || local.state === 'listening') {
    try { bridge()?.postMessage(['haoduoyu:speech-stop', local.id]); } catch {}
    await wait(local.settled, END_TIMEOUT);
    if (local.state === 'starting' || local.state === 'listening') {
      // The host did not confirm in time: keep what is on screen.
      try { bridge()?.postMessage(['haoduoyu:speech-cancel', local.id]); } catch {}
      local.state = local.committed || local.interim ? 'ended' : 'failed';
      local.reason ??= 'error';
      keepVisible(session);
    }
  }
  teardown(session);
  if (session.cancelled) return true;
  if (local.state === 'off') return false;
  if (local.state === 'failed') {
    if (!local.noticeShown) showSpeechNotice(session, local.reason);
    return false;
  }
  if (!local.written.trim()) toast('没有听清说话内容，可以点“用云端重新识别”。', true);
  if (blob?.size) offerCloudRetry(session, blob);
  return true;
}

/**
 * Applies a website (cloud) transcript for a desktop recording. The anchor is checked against every
 * edit made while the clip was uploading; if the text it would replace was changed, the user's text
 * stays and the transcript is offered instead. Focus is never taken. Returns false outside the desktop.
 */
export function applyCloudText(session, target, spoken) {
  const anchor = session.cloudAnchor || session.local;
  if (!anchor || !bridge()) return false;
  const text = String(spoken ?? '').trim();
  if (session.targetType === 'todo' ? !text.replace(/。+$/, '') : !text) {
    toast('没有听清说话内容，请重试。', true);
    return true;
  }
  if (!syncAnchor(anchor, target.value)) {
    showNotice(session.button, `云端识别结果：${text}（原文已改动，未替换）`, [noticeButton('插入到光标处', () => {
      dismissNotice();
      if (!usable(target)) return;
      const caret = Number.isInteger(target.selectionEnd) ? target.selectionEnd : target.value.length;
      writeRegion(session, {start: caret, written: '', lastValue: target.value}, text);
      toast('已填入语音文字');
    })]) || toast('原文已改动，云端结果没有替换原文。', true);
    return true;
  }
  writeRegion(session, anchor, text);
  toast('已填入语音文字');
  return true;
}

let pendingRetry = null;
let inflightCloud = null;
/** Removes the “用云端重新识别” button, e.g. when a new recording starts. */
export function dismissCloudRetry() {
  if (!pendingRetry) return;
  clearTimeout(pendingRetry.timer);
  pendingRetry.button.remove();
  pendingRetry = null;
}

/** Page change or host stop: cancel an in-flight cloud retry and drop the retry offer. */
export function cancelCloudWork() {
  inflightCloud?.abort();
  inflightCloud = null;
  dismissCloudRetry();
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
    if (!usable(target) || inflightCloud) return;
    // Track the local result from now on; the transcript replaces it only if it is still untouched.
    const local = session.local;
    const anchor = {start: local.start, written: local.written, lastValue: local.lastValue, detached: local.detached};
    syncAnchor(anchor, target.value);
    const abort = new AbortController();
    inflightCloud = abort;
    const retrySession = {...session, cancelled: false, abort, cloudAnchor: anchor};
    button.dataset.voiceIdleHtml = button.innerHTML;
    try { await hooks.transcribeAndApply(retrySession, blob); }
    finally {
      if (inflightCloud === abort) inflightCloud = null;
      hooks.restoreButton(retrySession);
    }
  };
  button.after(retry);
  return retry;
}
