const MAX_AUDIO_BYTES = 5 * 1024 * 1024;
const VOICE_TIMEOUT = 55000;

export function desktopVoiceAvailable() {
  return globalThis.__haoduoyuDesktopVoice === true &&
    typeof globalThis.chrome?.webview?.postMessage === 'function';
}

function encodeAudio(blob) {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).split(',', 2)[1]);
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(blob);
  });
}

export async function transcribeDesktopVoice(blob, mimeType, signal) {
  if (!desktopVoiceAvailable() || signal.aborted) return {status:499};
  if (blob.size > MAX_AUDIO_BYTES) return {status:413};
  const audio = await encodeAudio(blob);
  if (signal.aborted) return {status:499};
  const bridge = globalThis.chrome.webview;
  const id = crypto.randomUUID();
  return new Promise((resolve, reject) => {
    function cleanup() {
      clearTimeout(timer);
      bridge.removeEventListener('message', receive);
      signal.removeEventListener('abort', cancel);
    }
    function receive({data}) {
      if (data?.type !== 'haoduoyu:voice-result' || data.id !== id) return;
      cleanup();
      resolve({status:data.status, text:data.text});
    }
    function cancel() {
      cleanup();
      try { bridge.postMessage(['haoduoyu:voice-cancel', id]); } catch {}
      resolve({status:499});
    }
    const timer = setTimeout(cancel, VOICE_TIMEOUT);
    bridge.addEventListener('message', receive);
    signal.addEventListener('abort', cancel, {once:true});
    try { bridge.postMessage(['haoduoyu:voice-send', id, mimeType, audio]); }
    catch (error) { cleanup(); reject(error); }
  });
}
