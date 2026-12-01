// Windows dictation is simulated: CI has no microphone, so the host's haoduoyu:speech events are scripted.
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import test from 'node:test';
import {voiceTransforms} from '../scripts/voice-transforms.mjs';
import {locateRegion, writeSpeech, SPEECH_HINTS} from '../frontend/web/local/local-speech.mjs';

const tick = () => new Promise(resolve => setImmediate(resolve));
const audio = new Blob(['synthetic fixture'], {type:'audio/webm'});

function mockGlobal(t, name, value) {
  const previous = Object.getOwnPropertyDescriptor(globalThis, name);
  Object.defineProperty(globalThis, name, {value, writable:true, configurable:true});
  t.after(() => {
    if (previous) Object.defineProperty(globalThis, name, previous);
    else delete globalThis[name];
  });
}

class FakeElement {
  constructor(tag) {
    this.tagName = tag; this.children = []; this.parent = null; this.dataset = {}; this.attributes = {};
    this.textContent = ''; this.className = ''; this.innerHTML = ''; this.disabled = false; this.title = '';
    const classes = this.classes = new Set();
    this.classList = {
      add: (...names) => names.forEach(name => classes.add(name)),
      remove: (...names) => names.forEach(name => classes.delete(name)),
      toggle: (name, on) => { if (on) classes.add(name); else classes.delete(name); return on; },
      contains: name => classes.has(name),
    };
  }
  get isConnected() { return this.parent ? this.parent.isConnected : this.root === true; }
  get parentElement() { return this.parent; }
  setAttribute(name, value) { this.attributes[name] = value; }
  removeAttribute(name) { delete this.attributes[name]; }
  append(...nodes) { for (const node of nodes) { node.remove?.(); node.parent = this; this.children.push(node); } }
  after(node) {
    node.remove?.();
    node.parent = this.parent;
    this.parent.children.splice(this.parent.children.indexOf(this) + 1, 0, node);
  }
  remove() {
    if (!this.parent) return;
    this.parent.children.splice(this.parent.children.indexOf(this), 1);
    this.parent = null;
  }
  closest() { return this.parent; }
  querySelector() { return null; }
  find(className) {
    for (const child of this.children) {
      if (child.className.split(' ').includes(className)) return child;
      const nested = child.find?.(className);
      if (nested) return nested;
    }
    return null;
  }
}

class FakeBridge extends EventTarget {
  messages = [];
  postMessage(message) { this.messages.push(message); }
  kinds() { return this.messages.map(message => Array.isArray(message) ? message[0] : message); }
  speech(id, event, extra = {}) {
    this.dispatchEvent(new MessageEvent('message', {data:{type:'haoduoyu:speech', id, event, ...extra}}));
  }
  reply(id, status, text) {
    this.dispatchEvent(new MessageEvent('message', {data:{type:'haoduoyu:voice-result', id, status, text}}));
  }
}

class SyntheticFileReader {
  readAsDataURL() {
    this.result = 'data:audio/webm;base64,' + Buffer.from('synthetic fixture').toString('base64');
    queueMicrotask(() => this.onload());
  }
}

let loads = 0;
/** Loads a fresh copy of the website recorder with the desktop transforms, as the build does. */
async function setup(t, {value = '原稿', selection = [value.length, value.length], type = 'todo', mode = null} = {}) {
  const bridge = new FakeBridge();
  const storage = new Map(mode ? [['haoduoyu.desktop.speechMode', mode]] : []);
  const document = {head:new FakeElement('head'), createElement:tag => new FakeElement(tag), activeElement:null, addEventListener() {}};
  document.head.root = true;
  const page = new FakeElement('form');
  page.root = true;
  const button = new FakeElement('button');
  button.dataset.voiceTarget = type;
  button.innerHTML = '<svg></svg>';
  page.append(button);
  let inputEvents = 0;
  const target = {
    value, selectionStart:selection[0], selectionEnd:selection[1], maxLength:500, disabled:false, readOnly:false,
    isConnected:true, ownerDocument:document, classList:new FakeElement('textarea').classList,
    focus() { document.activeElement = target; },
    setSelectionRange(start, end) { target.selectionStart = start; target.selectionEnd = end; },
    dispatchEvent(event) { assert.equal(event.type, 'input'); inputEvents++; },
  };
  page.querySelector = () => target;
  document.activeElement = target;
  const fixture = {target, toasts:[], recorder:null, finished:null, releases:0};
  mockGlobal(t, 'chrome', {webview:bridge});
  mockGlobal(t, 'FileReader', SyntheticFileReader);
  mockGlobal(t, 'document', document);
  mockGlobal(t, 'localStorage', {
    getItem:key => storage.get(key) ?? null, setItem:(key, item) => storage.set(key, String(item)), removeItem:key => storage.delete(key),
  });
  mockGlobal(t, '__haoduoyuDesktopVoice', true);
  mockGlobal(t, '__haoduoyuDesktopLocalSpeech', true);
  mockGlobal(t, 'voiceFixture', fixture);
  mockGlobal(t, 'navigator', {userActivation:{isActive:true}, mediaDevices:{
    async getUserMedia() { return {getTracks:() => [{stop() { fixture.releases++; }}]}; },
  }});
  mockGlobal(t, 'MediaRecorder', class {
    static isTypeSupported() { return true; }
    mimeType = 'audio/webm';
    constructor() { fixture.recorder = this; }
    start() { this.state = 'recording'; }
    stop() {
      this.state = 'inactive';
      this.ondataavailable({data:audio});
      fixture.finished = this.onstop();
    }
  });

  const tag = `\n// load ${++loads}\n`;
  const toastStub = "const toast = (...args) => globalThis.voiceFixture.toasts.push(args);";
  const speechSource = (await readFile(new URL('../frontend/web/local/local-speech.mjs', import.meta.url), 'utf8'))
    .replace("import { toast } from '../ui/toast.mjs';", toastStub) + tag;
  const speech = await import('data:text/javascript;base64,' + Buffer.from(speechSource).toString('base64'));
  let source = await readFile(new URL('../frontend/web/core/voice-input.mjs', import.meta.url), 'utf8');
  for (const [name, before, after] of voiceTransforms)
    if (name === 'core/voice-input.mjs') source = source.replace(before, after);
  source = source
    .replace("import { $ } from './dom.mjs';", "const $ = () => globalThis.voiceFixture.target;")
    .replace("import { state } from './state.mjs';", "const state = {me:{}};")
    .replace("import { toast } from '../ui/toast.mjs';", toastStub)
    .replace('../local/voice-bridge.mjs', new URL('../frontend/web/local/voice-bridge.mjs', import.meta.url).href)
    .replace('../local/local-speech.mjs', 'data:text/javascript;base64,' + Buffer.from(speechSource).toString('base64')) + tag;
  const voice = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
  t.after(() => { voice.stopActiveVoiceRecording(); speech.dismissCloudRetry(); });
  const start = async () => {
    await voice.toggleVoiceInput(button);
    const message = bridge.messages.find(([kind]) => kind === 'haoduoyu:speech-start');
    return message?.[1];
  };
  return {bridge, button, page, target, fixture, voice, start, inputs:() => inputEvents};
}

test('the region writer keeps text and selections outside the recognized phrase', () => {
  let state = writeSpeech('前文后文', {start:2, written:''}, '你好', {selectionStart:2, selectionEnd:2});
  assert.deepEqual([state.value, state.selectionStart], ['前文你好后文', 4]);
  state = writeSpeech('前文你好后文', state.region, '你好啊', {selectionStart:5, selectionEnd:6});
  assert.equal(state.value, '前文你好啊后文');
  assert.deepEqual([state.selectionStart, state.selectionEnd], [6, 7], 'a selection after the phrase shifts with it');
  state = writeSpeech('X前文你好啊后文', state.region, '你好啊。', {selectionStart:0, selectionEnd:1});
  assert.equal(state.value, 'X前文你好啊。后文', 'text typed before the phrase is located and kept');
  assert.deepEqual([state.selectionStart, state.selectionEnd], [0, 1], 'a selection before the phrase is untouched');
  assert.equal(locateRegion('X前文您好啊。后文', state.region.start, state.region.written), null, 'a user edit detaches the phrase');
  assert.equal(writeSpeech('甲', {start:1, written:''}, '买菜。', {isTodo:true}).value, '甲买菜');
  assert.equal(writeSpeech('abc', {start:3, written:''}, 'OK', {}).value, 'abc OK');
  assert.equal(writeSpeech('12345', {start:5, written:''}, '六七八', {maxLength:6}).value, '12345六');
  for (const reason of ['language-pack', 'speech-privacy', 'microphone-privacy', 'microphone'])
    assert.ok(SPEECH_HINTS[reason].settings && /[一-鿿]/.test(SPEECH_HINTS[reason].message), reason);
});

test('hypotheses stream into the field, a result finalizes it, and stop keeps the clip for a cloud pass', async (t) => {
  const {bridge, button, page, target, fixture, start, inputs} = await setup(t);
  const id = await start();
  assert.match(id, /^[a-f0-9-]{36}$/);
  bridge.speech(id, 'ready');
  assert.ok(target.classList.contains('voice-listening'));
  bridge.speech(id, 'hypothesis', {text:'今天'});
  assert.equal(target.value, '原稿今天');
  assert.ok(page.find('voice-interim-badge'), 'unfinished text is marked as 识别中');
  bridge.speech(crypto.randomUUID(), 'hypothesis', {text:'别的会话'});
  bridge.speech(id, 'hypothesis', {text:'今天下午'});
  assert.equal(target.value, '原稿今天下午');
  assert.equal(inputs(), 0, 'hypotheses do not save drafts');
  bridge.speech(id, 'result', {text:'今天下午开会。'});
  assert.equal(target.value, '原稿今天下午开会');
  assert.equal(page.find('voice-interim-badge'), null);
  assert.equal(inputs(), 1);

  await start();
  assert.equal(bridge.kinds().at(-1), 'haoduoyu:speech-stop');
  bridge.speech(id, 'end', {reason:'stopped'});
  await fixture.finished;
  assert.equal(fixture.releases, 1);
  assert.ok(!bridge.kinds().includes('haoduoyu:voice-send'), 'local recognition sends nothing to the website');
  assert.ok(!target.classList.contains('voice-listening'));
  assert.deepEqual(fixture.toasts, []);

  const retry = page.find('voice-cloud-retry');
  assert.equal(retry.textContent, '用云端重新识别');
  const cloud = retry.onclick();
  await tick();
  const send = bridge.messages.find(([kind]) => kind === 'haoduoyu:voice-send');
  assert.equal(Buffer.from(send[3], 'base64').toString(), 'synthetic fixture', 'the same clip goes to the website');
  bridge.reply(send[1], 200, '今天下午三点开会。');
  await cloud;
  assert.equal(target.value, '原稿今天下午三点开会', 'the cloud text replaces the local phrase');
  assert.equal(page.find('voice-cloud-retry'), null);
  assert.equal(button.disabled, false);
});

test('typing during dictation is never overwritten', async (t) => {
  const {bridge, target, start} = await setup(t, {value:'前文后文', selection:[2, 2], type:'note'});
  const id = await start();
  bridge.speech(id, 'hypothesis', {text:'你好'});
  assert.equal(target.value, '前文你好后文');
  target.value = 'X' + target.value;
  target.setSelectionRange(1, 1);
  bridge.speech(id, 'hypothesis', {text:'你好啊'});
  assert.equal(target.value, 'X前文你好啊后文');
  assert.deepEqual([target.selectionStart, target.selectionEnd], [1, 1], 'the caret stays where the user typed');
  target.setSelectionRange(6, 8);
  bridge.speech(id, 'result', {text:'你好啊。'});
  assert.equal(target.value, 'X前文你好啊。后文');
  assert.deepEqual([target.selectionStart, target.selectionEnd], [7, 9], 'the user selection still covers 后文');
  target.value = 'X前文您好啊。后文';
  target.setSelectionRange(7, 7);
  bridge.speech(id, 'hypothesis', {text:'再见'});
  assert.equal(target.value, 'X前文您好啊。再见后文', 'the corrected phrase is kept and new speech continues at the caret');
});

test('a selection made before speaking is kept, not replaced', async (t) => {
  const {bridge, target, start} = await setup(t, {value:'买牛奶和面包', selection:[3, 6], type:'note'});
  const id = await start();
  bridge.speech(id, 'result', {text:'鸡蛋'});
  assert.equal(target.value, '买牛奶和面包鸡蛋');
  assert.deepEqual([target.selectionStart, target.selectionEnd], [3, 6], 'the selected 和面包 is still selected');
});

test('cancelling keeps finished phrases, drops the hypothesis and uploads nothing', async (t) => {
  const {bridge, target, fixture, start, inputs} = await setup(t, {type:'note'});
  const id = await start();
  bridge.speech(id, 'result', {text:'保留。'});
  bridge.speech(id, 'hypothesis', {text:'丢弃'});
  assert.equal(target.value, '原稿保留。丢弃');
  bridge.dispatchEvent(new MessageEvent('message', {data:{type:'haoduoyu:voice-stop'}}));
  assert.equal(target.value, '原稿保留。');
  assert.deepEqual(bridge.messages.at(-1), ['haoduoyu:speech-cancel', id]);
  assert.ok(!target.classList.contains('voice-listening'));
  bridge.speech(id, 'hypothesis', {text:'迟到的结果'});
  assert.equal(target.value, '原稿保留。', 'late events after cancel are ignored');
  await fixture.finished;
  assert.ok(!bridge.kinds().includes('haoduoyu:voice-send'));
  assert.equal(inputs(), 2);
});

test('a missing language pack shows a settings link and falls back to the website', async (t) => {
  const {bridge, page, target, fixture, start} = await setup(t);
  const id = await start();
  bridge.speech(id, 'unavailable', {reason:'language-pack'});
  const notice = page.find('voice-speech-notice');
  assert.match(notice.children[0].textContent, /中文.*语音包/);
  notice.children[1].onclick();
  assert.deepEqual(bridge.messages.at(-1), ['haoduoyu:speech-settings', 'speech']);
  await start();
  await tick();
  const send = bridge.messages.find(([kind]) => kind === 'haoduoyu:voice-send');
  assert.ok(send, 'the recording goes through the existing website flow');
  bridge.reply(send[1], 200, '云端结果。');
  await fixture.finished;
  assert.equal(target.value, '原稿云端结果');
  assert.deepEqual(fixture.toasts, [['已填入语音文字']]);
});

test('a network failure before any phrase also falls back to the website', async (t) => {
  const {bridge, fixture, start} = await setup(t);
  const id = await start();
  bridge.speech(id, 'ready');
  bridge.speech(id, 'end', {reason:'network'});
  assert.equal(fixture.recorder.state, 'inactive', 'the recorder stops with the failed session');
  await tick();
  assert.ok(bridge.messages.find(([kind]) => kind === 'haoduoyu:voice-send'));
  assert.match(fixture.toasts[0][0], /联网/);
});

test('silence ends the session and the recorder together', async (t) => {
  const {bridge, page, target, fixture, start} = await setup(t);
  const id = await start();
  bridge.speech(id, 'ready');
  bridge.speech(id, 'result', {text:'自动结束'});
  bridge.speech(id, 'end', {reason:'silence'});
  await fixture.finished;
  assert.equal(target.value, '原稿自动结束');
  assert.equal(fixture.releases, 1);
  assert.ok(page.find('voice-cloud-retry'));
  assert.ok(!bridge.kinds().includes('haoduoyu:speech-stop'), 'the host already ended the session');
});

test('the cloud setting keeps the original website flow', async (t) => {
  const {bridge, fixture, target, start} = await setup(t, {mode:'cloud'});
  assert.equal(await start(), undefined, 'no Windows dictation is started');
  await start();
  await tick();
  const send = bridge.messages.find(([kind]) => kind === 'haoduoyu:voice-send');
  bridge.reply(send[1], 200, '云端');
  await fixture.finished;
  assert.equal(target.value, '原稿云端');
});

test('the Windows settings dialog offers 本地（默认）and 云端', async (t) => {
  mockGlobal(t, 'chrome', {webview:new FakeBridge()});
  mockGlobal(t, 'localStorage', {getItem:() => null});
  const {desktopSpeechSetting} = await import('../frontend/web/local/local-speech.mjs');
  assert.equal(desktopSpeechSetting(), '', 'hidden outside the desktop host');
  mockGlobal(t, '__haoduoyuDesktopLocalSpeech', true);
  const html = desktopSpeechSetting();
  assert.match(html, /语音识别方式/);
  assert.match(html, /value="local" checked> 本地（默认）/);
  assert.match(html, /value="cloud"> 云端/);
  const workspace = voiceTransforms.filter(([name]) => name === 'local/desktop-workspace.mjs');
  assert.equal(workspace.length, 2);
  assert.match(workspace[1][2], /desktopNoteSuggestionSetting\(\)\+desktopSpeechSetting\(\)/);
});
