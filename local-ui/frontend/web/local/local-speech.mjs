// Windows dictation for the voice buttons: hypotheses stream into the field while the user speaks.
// The website recorder keeps running so the same clip can be sent to the website (cloud) on request.
//
// Rules that keep the user's own text safe:
// - A session only rewrites its own region. From the start of recording until the website (cloud)
//   result is placed, every user edit is consumed from beforeinput/input as it happens (exact range
//   from the selection, value comparison only as a fallback). An edit inside the region gives that
//   text to the user for good; new speech continues after it. Ambiguous edits count as touching.
// - Nothing is written while an IME composition is open: writes wait for compositionend.
//   Focus is never taken.
// - Every write fires `input`, so drafts and the close snapshot always see what is on screen.
// - Cancelling (page change, hiding to the tray, closing) keeps exactly the text already on screen.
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
  // The window was hidden or is closing: the page drops this recording (handled before hints are shown).
  hidden: {message:'窗口已隐藏，录音已停止。', settings:null, label:''},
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
  return {start, oldEnd, delta: newValue.length - oldValue.length, exact: false};
}

/**
 * The exact range of one edit from the selection captured at beforeinput, or null when that
 * selection does not explain the change (then editRange is used).
 */
export function exactEdit(oldValue, newValue, {start, end, inputType = ''}) {
  if (!Number.isInteger(start) || !Number.isInteger(end) || start < 0 || start > end || end > oldValue.length) return null;
  let from = start, to = end;
  if (from === to && inputType.startsWith('delete')) {
    const removed = oldValue.length - newValue.length;
    if (removed <= 0) return null;
    if (inputType.includes('Backward')) from -= removed;
    else to += removed;
    if (from < 0 || to > oldValue.length) return null;
  }
  const inserted = newValue.length - (oldValue.length - (to - from));
  if (inserted < 0 || oldValue.slice(0, from) !== newValue.slice(0, from) || oldValue.slice(to) !== newValue.slice(from + inserted)) return null;
  return {start: from, oldEnd: to, delta: newValue.length - oldValue.length, exact: true};
}

/**
 * Moves an anchor ({start, written, lastValue}) through one edit of its field. Edits before the
 * region shift it and edits after it leave it; with an exact range, an insertion at either edge stays
 * outside. An empty region (the insertion point) moves after text put exactly there. An edit inside a
 * written region detaches it (`after` = where text following the region and the edit now starts) and
 * calls `onDetach` once. Returns false when the anchor is detached.
 */
export function applyEdit(anchor, edit, value) {
  anchor.lastValue = value;
  if (anchor.detached) return false;
  const {start: from, oldEnd: to, delta, exact} = edit;
  const regionStart = anchor.start, regionEnd = regionStart + anchor.written.length;
  if (!anchor.written) {
    if (to < regionStart || (to === regionStart && from < regionStart)) anchor.start += delta;
    else if (from <= regionStart) anchor.start = Math.min(value.length, to + delta);
    return true;
  }
  const before = exact ? to <= regionStart : to < regionStart;
  const after = exact ? from >= regionEnd : from > regionEnd;
  if (before) anchor.start += delta;
  else if (!after) {
    anchor.detached = true;
    anchor.everDetached = true;
    anchor.after = Math.min(value.length, Math.max(regionEnd, to) + delta);
    anchor.onDetach?.();
    return !anchor.detached;
  }
  return true;
}

/** Catches up with a change no input event reported (for example a form reset). */
export function syncAnchor(anchor, value) {
  if (value !== anchor.lastValue) applyEdit(anchor, editRange(anchor.lastValue, value), value);
  return !anchor.detached;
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

let writing = false;
/** Every anchor still tracking a field, including finished sessions whose last write waits for compositionend. */
const liveAnchors = new Set();
/**
 * Consumes every user edit of `target` into the anchor and tracks IME composition. Writes queued
 * with `whenIdle` run after compositionend. Released with releaseAnchor.
 */
function trackAnchor(anchor, target) {
  let snapshot = null;
  const listeners = [
    ['beforeinput', event => {
      if (!writing) snapshot = {value: target.value, start: target.selectionStart, end: target.selectionEnd, inputType: event.inputType || ''};
    }],
    ['input', () => {
      if (writing) return;
      const value = target.value, previous = anchor.lastValue;
      const exact = snapshot && snapshot.value === previous ? exactEdit(previous, value, snapshot) : null;
      snapshot = null;
      if (exact) applyEdit(anchor, exact, value);
      else syncAnchor(anchor, value);
    }],
    ['compositionstart', () => { anchor.composing = true; }],
    ['compositionend', () => {
      anchor.composing = false;
      setTimeout(() => { if (!anchor.composing) flushDeferred(anchor); }, 0);
    }],
  ];
  for (const [type, handler] of listeners) target.addEventListener(type, handler);
  anchor.composing = false;
  anchor.deferred = null;
  liveAnchors.add(anchor);
  anchor.untrack = () => {
    liveAnchors.delete(anchor);
    for (const [type, handler] of listeners) target.removeEventListener(type, handler);
  };
}

/** Runs `write` now, or after the open composition ends (the latest queued write wins). */
function whenIdle(anchor, write) {
  if (anchor.composing) anchor.deferred = write;
  else write();
}

function flushDeferred(anchor) {
  const write = anchor.deferred;
  anchor.deferred = null;
  write?.();
  if (anchor.releaseWhenIdle && !anchor.deferred) releaseAnchor(anchor);
}

/** Stops tracking; a write still waiting for compositionend runs first. */
function releaseAnchor(anchor, {drop = false} = {}) {
  if (!anchor?.untrack) return;
  if (drop) anchor.deferred = null;
  if (anchor.deferred) { anchor.releaseWhenIdle = true; return; }
  anchor.untrack();
  anchor.untrack = null;
}

/** The website path for this recording has finished (called from voice-input.mjs). */
export function releaseSpeechAnchor(session) { releaseAnchor(session?.local); }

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
  writing = true;
  try { target.dispatchEvent(new Event('input', {bubbles:true})); }
  finally { writing = false; }
  // Input handlers may normalize the value; changes they make are caught up like any other.
  syncAnchor(anchor, target.value);
}

/** Writes the session's current text, or queues it until an open composition ends. */
function paint(session) {
  const local = session.local;
  whenIdle(local, () => {
    const target = session.targetEl;
    if (!usable(target)) return;
    syncAnchor(local, target.value);
    if (local.detached) return;
    writeRegion(session, local, local.committed + local.interim);
    local.shownCommitted = local.committed.length;
    markInterim(session, Boolean(local.interim) && local.state === 'listening');
  });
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

/** Releases the host bridge and focus listeners. Safe to call more than once; edit tracking stays. */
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

/** Dictation ended normally: an unfinished hypothesis becomes part of the text (after any composition). */
function finalizeText(session) {
  const local = session.local;
  local.committed += local.interim;
  local.interim = '';
  paint(session);
}

/** Cancelled (page change, tray hide, closing): keep exactly what is on screen and stop tracking. */
function abandon(session) {
  const local = session.local;
  local.interim = '';
  teardown(session);
  releaseAnchor(local, {drop: true});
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
    finalizeText(session);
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
    if (local.reason === 'hidden') {
      // The window is hidden or closing: drop this recording entirely; nothing is sent.
      abandon(session);
      if (!session.cancelled) hooks?.stopActiveVoiceRecording();
      return;
    }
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
    written: '', lastValue: target.value, detached: false, everDetached: false, after: 0,
    reason: null, badge: null, releases: [], settled, settle: () => settle(),
  };
  // While dictating, a user edit of the recognized text makes it theirs: phrases not yet on screen and
  // the current hypothesis continue after it. A later website result will not replace anything then.
  local.onDetach = () => {
    local.committed = local.committed.slice(local.shownCommitted);
    local.shownCommitted = 0;
    local.detached = false;
    local.written = '';
    local.start = local.after;
  };
  trackAnchor(local, target);
  // Lives until finishLocalSpeech returns, so a cancel after "unavailable" still releases tracking.
  const onAbort = () => {
    if (local.state === 'starting' || local.state === 'listening') {
      try { host.postMessage(['haoduoyu:speech-cancel', local.id]); } catch {}
      local.state = 'ended';
    }
    abandon(session);
    local.settle();
  };
  session.abort.signal.addEventListener('abort', onAbort, {once:true});
  local.offAbort = () => session.abort.signal.removeEventListener('abort', onAbort);
  if (local.state === 'off') return true;

  listen(local, host, 'message', event => onMessage(session, event));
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
 * false means the caller should use the website (cloud) path, then call releaseSpeechAnchor.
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
      finalizeText(session);
    }
  }
  teardown(session);
  local.offAbort?.();
  if (session.cancelled) { releaseAnchor(local, {drop: true}); return true; }
  if (local.state === 'off') return false;
  if (local.state === 'failed') {
    if (!local.noticeShown) showSpeechNotice(session, local.reason);
    return false;
  }
  if (!local.committed.trim()) toast('没有听清说话内容，可以点“用云端重新识别”。', true);
  // Edit tracking continues while the retry is offered and while it uploads.
  if (!blob?.size || !offerCloudRetry(session, blob)) releaseAnchor(local);
  return true;
}

/**
 * Applies a website (cloud) transcript for a desktop recording. The anchor has followed every edit
 * since recording started; if the text it would replace was edited, the user's text stays and the
 * transcript is offered instead. Waits for an open composition. Focus is never taken.
 * Returns false outside the desktop.
 */
export function applyCloudText(session, target, spoken) {
  const anchor = session.local;
  if (!anchor || !bridge()) return false;
  const text = String(spoken ?? '').trim();
  if (session.targetType === 'todo' ? !text.replace(/。+$/, '') : !text) {
    toast('没有听清说话内容，请重试。', true);
    return true;
  }
  whenIdle(anchor, () => {
    if (!usable(target)) return;
    syncAnchor(anchor, target.value);
    if (anchor.everDetached || anchor.detached) {
      showNotice(session.button, `云端识别结果：${text}（原文已改动，未替换）`, [noticeButton('插入到光标处', () => {
        dismissNotice();
        if (!usable(target)) return;
        const caret = Number.isInteger(target.selectionEnd) ? target.selectionEnd : target.value.length;
        writeRegion(session, {start: caret, written: '', lastValue: target.value}, text);
        toast('已填入语音文字');
      })]) || toast('原文已改动，云端结果没有替换原文。', true);
      return;
    }
    writeRegion(session, anchor, text);
    toast('已填入语音文字');
  });
  return true;
}

let pendingRetry = null;
let inflightCloud = null;
/** Removes the “用云端重新识别” button, e.g. when a new recording starts. */
export function dismissCloudRetry() {
  if (!pendingRetry) return;
  const {timer, button, local} = pendingRetry;
  pendingRetry = null;
  clearTimeout(timer);
  button.remove();
  releaseAnchor(local);
}

/**
 * Page change or host stop (tray hide, closing): cancel an in-flight cloud retry, drop the retry offer
 * and discard every write not yet on screen, including a finished session's final phrase or a website
 * result still waiting for compositionend. Only text already shown is kept.
 */
export function cancelCloudWork() {
  inflightCloud?.abort.abort();
  inflightCloud = null;
  dismissCloudRetry();
  for (const anchor of [...liveAnchors]) releaseAnchor(anchor, {drop: true});
}

/** Adds a temporary “用云端重新识别” button that sends the same clip through the existing website flow. */
export function offerCloudRetry(session, blob) {
  const button = session.button;
  const local = session.local;
  if (!button?.isConnected || !hooks) return null;
  dismissCloudRetry();
  const retry = document.createElement('button');
  retry.type = 'button';
  retry.className = 'btn text voice-cloud-retry';
  retry.textContent = '用云端重新识别';
  retry.title = '把刚才这段录音发到好多鱼网站，由 Google 识别并替换本地结果';
  const current = pendingRetry = {button: retry, local, timer: setTimeout(() => { if (pendingRetry === current) dismissCloudRetry(); }, RETRY_VISIBLE_MS)};
  retry.onclick = async () => {
    if (pendingRetry !== current || inflightCloud) return;
    // Hand the tracked anchor from the offer to the upload without releasing it.
    pendingRetry = null;
    clearTimeout(current.timer);
    retry.remove();
    if (!usable(session.targetEl)) { releaseAnchor(local); return; }
    const flight = inflightCloud = {abort: new AbortController(), local};
    const retrySession = {...session, cancelled: false, abort: flight.abort};
    button.dataset.voiceIdleHtml = button.innerHTML;
    try { await hooks.transcribeAndApply(retrySession, blob); }
    finally {
      if (inflightCloud === flight) {
        inflightCloud = null;
        releaseAnchor(local);
      }
      hooks.restoreButton(retrySession);
    }
  };
  button.after(retry);
  return retry;
}
