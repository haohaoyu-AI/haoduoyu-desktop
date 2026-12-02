import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import test from 'node:test';
import {voiceTransforms} from '../scripts/voice-transforms.mjs';
import {transcribeDesktopVoice} from '../frontend/web/local/voice-bridge.mjs';

const audio = new Blob(['synthetic fixture'], {type:'audio/webm'});
function mockGlobal(t, name, value) {
  const previous = Object.getOwnPropertyDescriptor(globalThis, name);
  Object.defineProperty(globalThis, name, {value, writable:true, configurable:true});
  t.after(() => {
    if (previous) Object.defineProperty(globalThis, name, previous);
    else delete globalThis[name];
  });
}
class FakeBridge extends EventTarget {
  messages = [];
  postMessage(message) { this.messages.push(message); }
  reply(id, status, text) {
    this.dispatchEvent(new MessageEvent('message', {data:{type:'haoduoyu:voice-result',id,status,text}}));
  }
}
class SyntheticFileReader {
  readAsDataURL() {
    this.result = 'data:audio/webm;base64,' + Buffer.from('synthetic fixture').toString('base64');
    queueMicrotask(() => this.onload());
  }
}

test('desktop bridge is capability-gated and matches the single explicit upload response', async (t) => {
  const bridge = new FakeBridge();
  mockGlobal(t, 'chrome', {webview:bridge});
  mockGlobal(t, 'FileReader', SyntheticFileReader);
  mockGlobal(t, '__haoduoyuDesktopVoice', false);
  const cancel = new AbortController();
  assert.deepEqual(await transcribeDesktopVoice(audio, audio.type, cancel.signal), {status:499});
  assert.equal(bridge.messages.length, 0);
  globalThis.__haoduoyuDesktopVoice = true;
  const request = transcribeDesktopVoice(audio, audio.type, cancel.signal);
  await new Promise(resolve => setImmediate(resolve));
  const [[type, id, mime, encoded]] = bridge.messages;
  assert.equal(type, 'haoduoyu:voice-send');
  assert.match(id, /^[a-f0-9-]{36}$/);
  assert.equal(mime, 'audio/webm');
  assert.equal(Buffer.from(encoded, 'base64').toString(), 'synthetic fixture');
  bridge.reply(crypto.randomUUID(), 200, 'wrong request');
  bridge.reply(id, 200, '合成测试');
  assert.deepEqual(await request, {status:200,text:'合成测试'});
});

test('a cancelled recording cannot apply a late host response', async (t) => {
  const bridge = new FakeBridge();
  mockGlobal(t, 'chrome', {webview:bridge});
  mockGlobal(t, 'FileReader', SyntheticFileReader);
  mockGlobal(t, '__haoduoyuDesktopVoice', true);
  const cancel = new AbortController();
  const request = transcribeDesktopVoice(audio, audio.type, cancel.signal);
  await new Promise(resolve => setImmediate(resolve));
  const id = bridge.messages[0][1];
  cancel.abort();
  bridge.reply(id, 200, 'late response');
  assert.deepEqual(await request, {status:499});
  assert.deepEqual(bridge.messages[1], ['haoduoyu:voice-cancel', id]);
  const large = new Blob([new Uint8Array(5 * 1024 * 1024 + 1)]);
  assert.deepEqual(await transcribeDesktopVoice(large, audio.type, new AbortController().signal), {status:413});
  assert.equal(bridge.messages.length, 2);
});

test('all voice adapter anchors still match and the renderer has no browser transport', async () => {
  const files = new Map();
  for (const [name,before,after] of voiceTransforms) {
    const code = files.get(name) ?? await readFile(new URL('../frontend/web/' + name, import.meta.url), 'utf8');
    assert.equal(code.split(before).length, 2, name + ' ' + before.split('\n')[0]);
    files.set(name, code.replace(before,after));
  }
  const voice = files.get('core/voice-input.mjs');
  assert.match(voice, /navigator\.userActivation\?\.isActive === false/);
  assert.match(voice, /transcribeDesktopVoice\(blob/);
  assert.doesNotMatch(voice, /\bfetch\s*\(/);
});

test('synthetic recording inserts only a confirmed transcript and never submits the draft', async (t) => {
  const bridge = new FakeBridge();
  mockGlobal(t, 'chrome', {webview:bridge});
  mockGlobal(t, 'FileReader', SyntheticFileReader);
  mockGlobal(t, '__haoduoyuDesktopVoice', true);
  let recordings = 0, releases = 0, inputEvents = 0, finished;
  const activation = {isActive:false};
  mockGlobal(t, 'navigator', {userActivation:activation, mediaDevices:{
    async getUserMedia(wants) {
      assert.deepEqual(wants,{audio:true});
      recordings++;
      return {getTracks:() => [{stop() { releases++; }}]};
    },
  }});
  mockGlobal(t, 'MediaRecorder', class {
    static isTypeSupported() { return true; }
    mimeType = 'audio/webm';
    start() { this.state = 'recording'; }
    stop() {
      this.state = 'inactive';
      this.ondataavailable({data:audio});
      finished = this.onstop();
    }
  });
  const target = {
    isConnected:true, value:'原稿', selectionStart:2, selectionEnd:2, maxLength:500,
    focus() {}, setSelectionRange() {},
    dispatchEvent(event) {
      assert.equal(event.type, 'input');
      inputEvents++;
    },
  };
  const toasts = [];
  mockGlobal(t, 'voiceFixture', {target, toasts});
  const button = {
    isConnected:true, dataset:{voiceTarget:'todo'}, classList:{add() {}, remove() {}},
    setAttribute() {}, removeAttribute() {},
  };
  let source = await readFile(new URL('../frontend/web/core/voice-input.mjs',import.meta.url),'utf8');
  for (const [name,before,after] of voiceTransforms)
    if (name === 'core/voice-input.mjs') source = source.replace(before,after);
  const voiceBridge = new URL('../frontend/web/local/voice-bridge.mjs',import.meta.url).href;
  source = source
    .replace("import { $ } from './dom.mjs';", "const $ = () => globalThis.voiceFixture.target;")
    .replace("import { state } from './state.mjs';", "const state = {me:{}};")
    .replace("import { toast } from '../ui/toast.mjs';", "const toast = (...args) => globalThis.voiceFixture.toasts.push(args);")
    .replace('../local/voice-bridge.mjs', voiceBridge)
    .replace('../local/local-speech.mjs', new URL('../frontend/web/local/local-speech.mjs',import.meta.url).href);
  const {toggleVoiceInput} = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
  await toggleVoiceInput(button);
  assert.equal(recordings,0);
  activation.isActive = true;
  await toggleVoiceInput(button);
  assert.equal(recordings,1);
  assert.equal(bridge.messages.length,0);
  await toggleVoiceInput(button);
  await new Promise(resolve => setImmediate(resolve));
  const id = bridge.messages[0][1];
  bridge.reply(id, 200, '合成验证。');
  await finished;
  assert.equal(releases,1);
  assert.equal(target.value,'原稿合成验证');
  assert.equal(inputEvents,1);
  assert.deepEqual(toasts,[['已填入语音文字']]);

  await toggleVoiceInput(button);
  assert.equal(recordings,2);
  bridge.dispatchEvent(new MessageEvent('message', {data:{type:'haoduoyu:voice-stop'}}));
  await finished;
  assert.ok(releases >= 2, 'close or route stop releases the microphone');
  assert.equal(bridge.messages.length,1, 'stopped capture does not submit audio');
  assert.equal(inputEvents,1, 'stopped capture does not modify the draft');
});
