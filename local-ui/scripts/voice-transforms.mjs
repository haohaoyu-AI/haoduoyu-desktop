// Keep the website's recorder, controls and text insertion. Desktop supplies the consented native transport
// and, by default, Windows dictation that streams text into the field while the recorder keeps the clip
// for an optional website (cloud) pass. See local/local-speech.mjs.
export const voiceTransforms = [
  ["core/voice-input.mjs",
    "import { toast } from '../ui/toast.mjs';",
    `import { toast } from '../ui/toast.mjs';
import { desktopVoiceAvailable, transcribeDesktopVoice } from '../local/voice-bridge.mjs';`],
  ["core/voice-input.mjs",
    "let activeSession = null;",
     `let activeSession = null;
let recordingRequest = null;
if (desktopVoiceAvailable()) globalThis.chrome.webview.addEventListener('message', ({data}) => {
  if (data?.type === 'haoduoyu:voice-stop') stopActiveVoiceRecording();
});`],
  ["core/voice-input.mjs",
    `export function stopActiveVoiceRecording() {
  const session = activeSession;`,
    `export function stopActiveVoiceRecording() {
  recordingRequest = null;
  const session = activeSession;`],
  ["core/voice-input.mjs",
    `  session.cancelled = true;
  clearTimers(session);`,
    `  session.cancelled = true;
  session.abort.abort();
  clearTimers(session);`],
  ["core/voice-input.mjs",
    `  const csrf = state.me?.csrfToken;
  const isPublic = Boolean(state.me?.publicBusiness);
  if (!csrf && !isPublic) {
    toast('请刷新页面后再试。', true);
    return;
  }
  const authHeaders = isPublic ? { 'X-Public-Business': '1' } : { 'X-CSRF-Token': csrf };
  let res;
  try {
    res = await fetch('/api/v1/speech/transcribe', {
      method: 'POST',
      credentials: 'same-origin',
      headers: {
        Accept: 'application/json',
        'Content-Type': blob.type || session.mimeType || 'audio/webm',
        ...authHeaders,
      },
      body: blob,
    });
  } catch {
    toast('暂时无法连接网站，请检查网络后重试。', true);
    return;
  }
  let payload = null;
  try { payload = await res.json(); } catch {}
  if (session.cancelled) return;
  if (!res.ok) {
    const fallback = res.status === 401 || res.status === 403
      ? '没有权限使用语音，请刷新页面后再试。'
      : res.status === 503
        ? '语音转文字服务尚未配置密钥。'
        : '语音识别失败，请稍后重试。';
    toast(payload?.error?.message || fallback, true);
    return;
  }
  const spoken = payload?.data?.text || '';`,
    `  if (!session.targetEl?.isConnected || !session.button?.isConnected) return;
  let resultFromHost;
  try {
    resultFromHost = await transcribeDesktopVoice(blob, blob.type || session.mimeType || 'audio/webm', session.abort.signal);
  } catch {
    toast('暂时无法连接网站，请检查网络后重试。', true);
    return;
  }
  const {status, text: spoken = ''} = resultFromHost;
  if (session.cancelled || status === 499) return;
  if (status !== 200) {
    const messages = {
      401: '网站当前未开放免登录语音输入。',
      403: '网站当前未开放免登录语音输入。',
      413: '录音文件过大，请缩短录音后重试。',
      503: '网站语音服务暂不可用。',
    };
    toast(messages[status] || '语音识别失败，请检查网络后重试。', true);
    return;
  }`],
  ["core/voice-input.mjs",
    "  const target = session.targetEl?.isConnected ? session.targetEl : resolveVoiceTarget(session.button, session.targetType);",
    "  const target = session.targetEl?.isConnected ? session.targetEl : null;"],
  ["core/voice-input.mjs",
    `  if (!button) return;
  if (!state.me || (!state.me.publicBusiness && !state.me.csrfToken)) {`,
    `  if (!button || !desktopVoiceAvailable() || recordingRequest || navigator.userActivation?.isActive === false) return;
  if (!state.me) {`],
  ["core/voice-input.mjs",
    `  let stream;
  try {
    stream = await navigator.mediaDevices.getUserMedia({ audio: true });
  } catch (error) {
    toast(micErrorMessage(error), true);
    return;
  }`,
    `  const request = {};
  recordingRequest = request;
  let stream;
  try {
    stream = await navigator.mediaDevices.getUserMedia({ audio: true });
  } catch (error) {
    if (recordingRequest === request) {
      recordingRequest = null;
      toast(micErrorMessage(error), true);
    }
    return;
  }
  if (recordingRequest !== request) {
    stopTracks(stream);
    return;
  }
  recordingRequest = null;
  if (!targetEl.isConnected || !button.isConnected) {
    stopTracks(stream);
    return;
  }`],
  ["core/voice-input.mjs",
    `    cancelled: false,
  };`,
    `    cancelled: false,
    abort: new AbortController(),
  };`],
  ["pages/todos.mjs",
    "  const canVoice = Boolean(state.me);",
    "  const canVoice = Boolean(state.me) && globalThis.__haoduoyuDesktopVoice === true;"],
  ["pages/daily-notes.mjs",
    `    '<button class="btn text voice-btn" type="button" data-action="voice-toggle" data-voice-target="note" aria-label="语音转文字" title="点击说话，自动转文字">' +
      icon('mic', 16) + '<span>语音</span></button>' +`,
    `    (globalThis.__haoduoyuDesktopVoice === true ?
      '<button class="btn text voice-btn" type="button" data-action="voice-toggle" data-voice-target="note" aria-label="语音转文字" title="点击说话，自动转文字">' +
      icon('mic', 16) + '<span>语音</span></button>' : '') +`],
  ["core/voice-input.mjs",
    "import { desktopVoiceAvailable, transcribeDesktopVoice } from '../local/voice-bridge.mjs';",
    `import { desktopVoiceAvailable, transcribeDesktopVoice } from '../local/voice-bridge.mjs';
import { applyCloudText, cancelCloudWork, finishLocalSpeech, installLocalSpeech, releaseSpeechAnchor, showMicrophoneProblem, startLocalSpeech } from '../local/local-speech.mjs';`],
  ["core/voice-input.mjs",
    "let recordingRequest = null;",
    `let recordingRequest = null;
installLocalSpeech({ transcribeAndApply, restoreButton, finishRecording, stopActiveVoiceRecording });`],
  ["core/voice-input.mjs",
    "        await transcribeAndApply(session, blob);",
    `        if (!(await finishLocalSpeech(session, blob))) {
          try { await transcribeAndApply(session, blob); } finally { releaseSpeechAnchor(session); }
        }`],
  ["core/voice-input.mjs",
    `  paintRecordingButton(session);
  bindRecorderSession(session);
}`,
    `  paintRecordingButton(session);
  bindRecorderSession(session);
  if (activeSession === session) startLocalSpeech(session);
}`],
  // Page change, tray hide or close also cancels an in-flight cloud retry.
  ["core/voice-input.mjs",
    `  recordingRequest = null;
  const session = activeSession;`,
    `  recordingRequest = null;
  cancelCloudWork();
  const session = activeSession;`],
  // The page recorder could not start: say why and link the Windows settings page.
  ["core/voice-input.mjs",
    `      recordingRequest = null;
      toast(micErrorMessage(error), true);`,
    `      recordingRequest = null;
      if (!showMicrophoneProblem(button, error)) toast(micErrorMessage(error), true);`],
  // Website transcripts are placed by the edit-tracking anchor: no stale offsets, no replaced selection, no focus grab.
  ["core/voice-input.mjs",
    "  const maxLength = target.maxLength > 0 ? target.maxLength : session.targetType === 'todo' ? 500 : null;",
    `  if (applyCloudText(session, target, spoken)) return;
  const maxLength = target.maxLength > 0 ? target.maxLength : session.targetType === 'todo' ? 500 : null;`],
  ["local/desktop-workspace.mjs",
    "import {desktopNoteSuggestionSetting} from './note-suggestions.mjs';",
    `import {desktopNoteSuggestionSetting} from './note-suggestions.mjs';
import {desktopSpeechSetting} from './local-speech.mjs';`],
  ["local/desktop-workspace.mjs",
    'host.insertAdjacentHTML("beforeend",desktopNoteSuggestionSetting());',
    'host.insertAdjacentHTML("beforeend",desktopNoteSuggestionSetting()+desktopSpeechSetting());'],
];
