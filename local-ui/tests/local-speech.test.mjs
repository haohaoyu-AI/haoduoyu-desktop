// Windows dictation is simulated: CI has no microphone, so the host's haoduoyu:speech events are scripted.
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import test from 'node:test';
import {voiceTransforms} from '../scripts/voice-transforms.mjs';
import {applyEdit, editRange, exactEdit, syncAnchor, writeSpeech, SPEECH_HINTS} from '../frontend/web/local/local-speech.mjs';

const tick = () => new Promise(resolve => setImmediate(resolve));
const later = () => new Promise(resolve => setTimeout(resolve, 5));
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
  listeners = 0;
  addEventListener(type, ...rest) { if (type === 'message') this.listeners++; super.addEventListener(type, ...rest); }
  removeEventListener(type, ...rest) { if (type === 'message') this.listeners--; super.removeEventListener(type, ...rest); }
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

/** A text field with the parts of HTMLTextAreaElement the voice code uses. */
class FakeField extends EventTarget {
  constructor(document, value, selection) {
    super();
    Object.assign(this, {value, selectionStart:selection[0], selectionEnd:selection[1], maxLength:500, disabled:false,
      readOnly:false, isConnected:true, ownerDocument:document, inputs:0, focused:0});
    this.classList = new FakeElement('textarea').classList;
  }
  focus() { this.focused++; }
  setSelectionRange(start, end) { this.selectionStart = start; this.selectionEnd = end; }
  matches() { return true; }
  dispatchEvent(event) {
    if (event.type === 'input') this.inputs++;
    return super.dispatchEvent(event);
  }
  /** The user types: replaces [start, end) with beforeinput/input like a browser, caret after the new text. */
  type(text, start = this.selectionStart, end = this.selectionEnd, inputType = 'insertText') {
    this.setSelectionRange(start, end);
    this.dispatchEvent(Object.assign(new Event('beforeinput'), {inputType}));
    this.value = this.value.slice(0, start) + text + this.value.slice(end);
    this.setSelectionRange(start + text.length, start + text.length);
    this.dispatchEvent(Object.assign(new Event('input'), {inputType}));
  }
}

class FakeDocument extends EventTarget {
  head = new FakeElement('head');
  activeElement = null;
  createElement(tag) { return new FakeElement(tag); }
  /** Dispatches focusin as if `field` received focus. */
  focus(field) {
    const event = new Event('focusin');
    Object.defineProperty(event, 'target', {value:field});
    this.dispatchEvent(event);
  }
}

let loads = 0;
/** Loads a fresh copy of the website recorder with the desktop transforms, as the build does. */
async function setup(t, {value = '原稿', selection = [value.length, value.length], type = 'todo', mode = null, microphone = null} = {}) {
  const bridge = new FakeBridge();
  const storage = new Map(mode ? [['haoduoyu.desktop.speechMode', mode]] : []);
  const document = new FakeDocument();
  document.head.root = true;
  const page = new FakeElement('form');
  page.root = true;
  const button = new FakeElement('button');
  button.dataset.voiceTarget = type;
  button.innerHTML = '<svg></svg>';
  page.append(button);
  const target = new FakeField(document, value, selection);
  page.querySelector = () => target;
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
    async getUserMedia() {
      if (microphone) throw Object.assign(new Error(microphone), {name:microphone});
      return {getTracks:() => [{stop() { fixture.releases++; }}]};
    },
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
  const speechUrl = 'data:text/javascript;base64,' + Buffer.from(speechSource).toString('base64');
  const speech = await import(speechUrl);
  let source = await readFile(new URL('../frontend/web/core/voice-input.mjs', import.meta.url), 'utf8');
  for (const [name, before, after] of voiceTransforms)
    if (name === 'core/voice-input.mjs') source = source.replace(before, after);
  source = source
    .replace("import { $ } from './dom.mjs';", "const $ = () => globalThis.voiceFixture.target;")
    .replace("import { state } from './state.mjs';", "const state = {me:{}};")
    .replace("import { toast } from '../ui/toast.mjs';", toastStub)
    .replace('../local/voice-bridge.mjs', new URL('../frontend/web/local/voice-bridge.mjs', import.meta.url).href)
    .replace('../local/local-speech.mjs', speechUrl) + tag;
  const voice = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
  t.after(() => { voice.stopActiveVoiceRecording(); speech.cancelCloudWork(); });
  const baseline = bridge.listeners;
  const start = async () => {
    await voice.toggleVoiceInput(button);
    const message = bridge.messages.find(([kind]) => kind === 'haoduoyu:speech-start');
    return message?.[1];
  };
  /** The host stops capture (page change, hiding to the tray, closing) with haoduoyu:voice-stop. */
  const hostStop = () => bridge.dispatchEvent(new MessageEvent('message', {data:{type:'haoduoyu:voice-stop'}}));
  const upload = async () => {
    await tick();
    return bridge.messages.findLast(([kind]) => kind === 'haoduoyu:voice-send');
  };
  return {bridge, button, page, target, fixture, voice, start, hostStop, upload, document, leaked:() => bridge.listeners - baseline};
}

test('edits are located conservatively and only a touched region is detached', () => {
  assert.deepEqual(editRange('原稿你好', 'X原稿你好'), {start:0, oldEnd:0, delta:1, exact:false});
  assert.deepEqual(editRange('甲', '甲甲'), {start:0, oldEnd:1, delta:1, exact:false}, 'a repeated character widens the range');
  let anchor = {start:2, written:'你好', lastValue:'前文你好后文'};
  assert.ok(syncAnchor(anchor, 'X前文你好后文'));
  assert.equal(anchor.start, 3, 'typing before the phrase shifts it');
  assert.ok(syncAnchor(anchor, 'X前文你好后文Y'));
  assert.equal(anchor.start, 3, 'typing after it leaves it');
  assert.equal(syncAnchor(anchor, 'X前文您好后文Y'), false, 'changing it detaches it');
  assert.equal(anchor.after, 5, 'speech continues after the changed phrase');
  anchor = {start:1, written:'甲', lastValue:'甲甲'};
  assert.equal(syncAnchor(anchor, '甲乙'), false, 'the recognized copy of a repeated word is detached, not the original');
  anchor = {start:1, written:'甲', lastValue:'甲甲'};
  assert.equal(syncAnchor(anchor, '乙甲'), false, 'an ambiguous neighbouring edit is treated as touching');
  anchor = {start:2, written:'', lastValue:'原稿'};
  assert.ok(syncAnchor(anchor, '原稿X'));
  assert.equal(anchor.start, 3, 'an empty insertion point moves after text typed there');

  // Exact ranges from beforeinput.
  const typed = exactEdit('牛', '牛！', {start:1, end:1, inputType:'insertText'});
  assert.deepEqual(typed, {start:1, oldEnd:1, delta:1, exact:true});
  anchor = {start:0, written:'牛', lastValue:'牛'};
  assert.ok(applyEdit(anchor, typed, '牛！'), 'typing right after the phrase stays after it');
  assert.equal(anchor.start, 0);
  anchor = {start:1, written:'牛', lastValue:'！牛'};
  assert.ok(applyEdit(anchor, exactEdit('！牛', '！！牛', {start:1, end:1}), '！！牛'), 'typing right before the phrase stays before it');
  assert.equal(anchor.start, 2);
  assert.deepEqual(exactEdit('甲', '', {start:0, end:1, inputType:'deleteContentBackward'}), {start:0, oldEnd:1, delta:-1, exact:true});
  assert.deepEqual(exactEdit('ab', 'a', {start:2, end:2, inputType:'deleteContentBackward'}), {start:1, oldEnd:2, delta:-1, exact:true});
  assert.equal(exactEdit('原稿ni', '原稿你', {start:4, end:4, inputType:'insertCompositionText'}), null, 'a selection that does not explain the change falls back');
  anchor = {start:0, written:'甲', lastValue:'甲'};
  assert.equal(applyEdit(anchor, exactEdit('甲', '甲', {start:0, end:1, inputType:'insertText'}), '甲'), false,
    'retyping the same character over the phrase still counts as an edit');

  let result = writeSpeech('前文后文', {start:2, written:''}, '你好', {selectionStart:2, selectionEnd:2});
  assert.deepEqual([result.value, result.selectionStart], ['前文你好后文', 4]);
  result = writeSpeech('前文你好后文', {start:2, written:'你好'}, '你好啊', {selectionStart:5, selectionEnd:6});
  assert.deepEqual([result.value, result.selectionStart, result.selectionEnd], ['前文你好啊后文', 6, 7]);
  result = writeSpeech('前文你好后文', {start:2, written:'你好'}, '你好啊', {selectionStart:0, selectionEnd:1});
  assert.deepEqual([result.selectionStart, result.selectionEnd], [0, 1], 'a selection before the phrase is untouched');
  assert.equal(writeSpeech('甲', {start:1, written:''}, '买菜。', {isTodo:true}).value, '甲买菜');
  assert.equal(writeSpeech('abc', {start:3, written:''}, 'OK', {}).value, 'abc OK');
  assert.equal(writeSpeech('12345', {start:5, written:''}, '六七八', {maxLength:6}).value, '12345六');
  for (const reason of ['language-pack', 'speech-privacy', 'microphone-privacy', 'microphone', 'record-microphone-privacy', 'record-microphone'])
    assert.ok(SPEECH_HINTS[reason].settings && /[一-鿿]/.test(SPEECH_HINTS[reason].message), reason);
});

test('hypotheses stream into the field, a result finalizes it, and stop keeps the clip for a cloud pass', async (t) => {
  const {bridge, button, page, target, fixture, start, upload, leaked} = await setup(t);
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
  assert.equal(target.inputs, 2, 'every write fires input so drafts and the close snapshot see it');
  bridge.speech(id, 'result', {text:'今天下午开会。'});
  assert.equal(target.value, '原稿今天下午开会');
  assert.equal(page.find('voice-interim-badge'), null);

  await start();
  assert.equal(bridge.kinds().at(-1), 'haoduoyu:speech-stop');
  bridge.speech(id, 'end', {reason:'stopped'});
  await fixture.finished;
  assert.equal(fixture.releases, 1);
  assert.ok(!bridge.kinds().includes('haoduoyu:voice-send'), 'local recognition sends nothing to the website');
  assert.ok(!target.classList.contains('voice-listening'));
  assert.deepEqual(fixture.toasts, []);
  assert.equal(leaked(), 0, 'the session listener is removed');

  const retry = page.find('voice-cloud-retry');
  assert.equal(retry.textContent, '用云端重新识别');
  const cloud = retry.onclick();
  const send = await upload();
  assert.equal(Buffer.from(send[3], 'base64').toString(), 'synthetic fixture', 'the same clip goes to the website');
  bridge.reply(send[1], 200, '今天下午三点开会。');
  await cloud;
  assert.equal(target.value, '原稿今天下午三点开会', 'the cloud text replaces the untouched local phrase');
  assert.equal(target.focused, 0, 'focus is never taken');
  assert.equal(page.find('voice-cloud-retry'), null);
  assert.equal(button.disabled, false);
});

test('typing during dictation is never overwritten', async (t) => {
  const {bridge, target, start} = await setup(t, {value:'前文后文', selection:[2, 2], type:'note'});
  const id = await start();
  bridge.speech(id, 'hypothesis', {text:'你好'});
  assert.equal(target.value, '前文你好后文');
  target.type('X', 0, 0);
  bridge.speech(id, 'hypothesis', {text:'你好啊'});
  assert.equal(target.value, 'X前文你好啊后文');
  assert.deepEqual([target.selectionStart, target.selectionEnd], [1, 1], 'the caret stays where the user typed');
  target.setSelectionRange(6, 8);
  bridge.speech(id, 'result', {text:'你好啊。'});
  assert.equal(target.value, 'X前文你好啊。后文');
  assert.deepEqual([target.selectionStart, target.selectionEnd], [7, 9], 'the user selection still covers 后文');
  target.type('您', 3, 4);
  target.setSelectionRange(7, 7);
  bridge.speech(id, 'hypothesis', {text:'再见'});
  assert.equal(target.value, 'X前文您好啊。再见后文', 'the corrected phrase is kept and new speech continues after it');
});

test('a repeated word is never confused with the user text', async (t) => {
  const {bridge, target, start} = await setup(t, {value:'甲', type:'note'});
  const id = await start();
  bridge.speech(id, 'result', {text:'甲'});
  assert.equal(target.value, '甲甲');
  target.type('乙', 1, 2);
  bridge.speech(id, 'hypothesis', {text:'丙'});
  assert.equal(target.value, '甲乙丙', 'the original 甲 and the correction both survive');
});

test('a final result after the user edited the hypothesis is kept', async (t) => {
  const {bridge, target, start} = await setup(t, {type:'note'});
  const id = await start();
  bridge.speech(id, 'hypothesis', {text:'你好'});
  target.type('您', 2, 3);
  bridge.speech(id, 'result', {text:'你好啊。'});
  assert.equal(target.value, '原稿您好你好啊。', 'the edit stays and the finalized phrase follows it instead of being dropped');
});

test('a selection made before speaking is kept, not replaced', async (t) => {
  const {bridge, target, start} = await setup(t, {value:'买牛奶和面包', selection:[3, 6], type:'note'});
  const id = await start();
  bridge.speech(id, 'result', {text:'鸡蛋'});
  assert.equal(target.value, '买牛奶和面包鸡蛋');
  assert.deepEqual([target.selectionStart, target.selectionEnd], [3, 6], 'the selected 和面包 is still selected');
});

test('nothing is written into an open IME composition', async (t) => {
  const {bridge, target, start} = await setup(t, {type:'note'});
  const id = await start();
  target.dispatchEvent(new Event('compositionstart'));
  target.type('ni');
  bridge.speech(id, 'hypothesis', {text:'你好'});
  assert.equal(target.value, '原稿ni', 'the composition is left alone');
  target.type('你', 2, 4);
  target.dispatchEvent(new Event('compositionend'));
  await later();
  assert.equal(target.value, '原稿你你好', 'after commit, speech continues after the committed character');
});

test('moving to another text field ends dictation', async (t) => {
  const {bridge, document, start} = await setup(t, {type:'note'});
  await start();
  document.focus(new FakeField(document, '', [0, 0]));
  assert.equal(bridge.kinds().at(-1), 'haoduoyu:speech-stop');
});

test('a host stop (page change, tray hide, close) keeps the text on screen and releases everything', async (t) => {
  const {bridge, target, fixture, start, hostStop, leaked} = await setup(t, {type:'note'});
  const id = await start();
  bridge.speech(id, 'result', {text:'保留。'});
  bridge.speech(id, 'hypothesis', {text:'也保留'});
  assert.equal(target.value, '原稿保留。也保留');
  const inputs = target.inputs;
  hostStop();
  assert.equal(target.value, '原稿保留。也保留', 'the last hypothesis on screen is not dropped');
  assert.equal(target.inputs, inputs, 'nothing changed, so the earlier input event already reported this text');
  assert.deepEqual(bridge.messages.at(-1), ['haoduoyu:speech-cancel', id]);
  assert.ok(!target.classList.contains('voice-listening'));
  bridge.speech(id, 'hypothesis', {text:'迟到的结果'});
  assert.equal(target.value, '原稿保留。也保留', 'late events after cancel are ignored');
  assert.equal(fixture.recorder.state, 'inactive');
  assert.ok(fixture.releases >= 1, 'the page microphone is released');
  await fixture.finished;
  assert.ok(!bridge.kinds().includes('haoduoyu:voice-send'));
  assert.equal(leaked(), 0);
});

test('a host stop while dictation is still starting cancels it and ignores a late ready', async (t) => {
  const {bridge, target, start, hostStop, leaked} = await setup(t);
  const id = await start();
  hostStop();
  assert.deepEqual(bridge.messages.at(-1), ['haoduoyu:speech-cancel', id]);
  bridge.speech(id, 'ready');
  bridge.speech(id, 'hypothesis', {text:'迟到'});
  assert.equal(target.value, '原稿');
  assert.ok(!target.classList.contains('voice-listening'));
  assert.equal(leaked(), 0);
});

test('deleting dictated text and typing the same text again is never overwritten', async (t) => {
  const {bridge, target, start} = await setup(t, {value:'', type:'note'});
  const id = await start();
  bridge.speech(id, 'hypothesis', {text:'甲'});
  assert.equal(target.value, '甲');
  target.type('', 0, 1, 'deleteContentBackward');
  target.type('甲');
  assert.equal(target.value, '甲', 'the field looks exactly as before');
  bridge.speech(id, 'hypothesis', {text:'甲乙'});
  assert.equal(target.value, '甲甲乙', 'the retyped 甲 is the user\'s; dictation continues after it');
});

test('deleting and retyping the same text during a cloud retry keeps the user text', async (t) => {
  const {bridge, page, target, fixture, start, upload} = await setup(t, {value:'', type:'note'});
  const id = await start();
  bridge.speech(id, 'result', {text:'甲'});
  await start();
  bridge.speech(id, 'end', {reason:'stopped'});
  await fixture.finished;
  const cloud = page.find('voice-cloud-retry').onclick();
  const send = await upload();
  target.type('', 0, 1, 'deleteContentBackward');
  target.type('甲');
  bridge.reply(send[1], 200, '乙');
  await cloud;
  assert.equal(target.value, '甲', 'the cloud text does not replace the retyped 甲');
  assert.match(page.find('voice-speech-notice').children[0].textContent, /云端识别结果：乙/);
});

test('text typed right after the dictated phrase stays after it', async (t) => {
  const {bridge, target, start} = await setup(t, {value:'', type:'note'});
  const id = await start();
  bridge.speech(id, 'hypothesis', {text:'牛'});
  target.type('！');
  bridge.speech(id, 'hypothesis', {text:'牛奶'});
  assert.equal(target.value, '牛奶！');
  assert.deepEqual([target.selectionStart, target.selectionEnd], [3, 3], 'the caret stays after ！');
});

test('a silence end during an IME composition waits for compositionend', async (t) => {
  const {bridge, target, fixture, start} = await setup(t, {type:'note'});
  const id = await start();
  bridge.speech(id, 'ready');
  bridge.speech(id, 'hypothesis', {text:'你好'});
  assert.equal(target.value, '原稿你好');
  target.dispatchEvent(new Event('compositionstart'));
  target.type('ni', 4, 4, 'insertCompositionText');
  bridge.speech(id, 'result', {text:'你好啊'});
  bridge.speech(id, 'end', {reason:'silence'});
  await fixture.finished;
  assert.equal(target.value, '原稿你好ni', 'nothing is written while the candidate window is open');
  target.type('呢', 4, 6, 'insertCompositionText');
  target.dispatchEvent(new Event('compositionend'));
  await later();
  assert.equal(target.value, '原稿你好啊呢', 'the final phrase is written after the composition, in front of it');
});

test('a host stop during an IME composition writes nothing more', async (t) => {
  const {bridge, target, start, hostStop, leaked} = await setup(t, {type:'note'});
  const id = await start();
  bridge.speech(id, 'hypothesis', {text:'你好'});
  target.dispatchEvent(new Event('compositionstart'));
  target.type('ni', 4, 4, 'insertCompositionText');
  bridge.speech(id, 'hypothesis', {text:'你好啊'});
  hostStop();
  target.type('呢', 4, 6, 'insertCompositionText');
  target.dispatchEvent(new Event('compositionend'));
  await later();
  assert.equal(target.value, '原稿你好呢', 'only text that was already on screen is kept');
  assert.equal(leaked(), 0);
});

test('a cloud result during an IME composition waits for compositionend', async (t) => {
  const {bridge, target, fixture, start, upload} = await setup(t, {mode:'cloud'});
  await start();
  await start();
  const send = await upload();
  target.dispatchEvent(new Event('compositionstart'));
  target.type('ni', 2, 2, 'insertCompositionText');
  bridge.reply(send[1], 200, '云端');
  await fixture.finished;
  assert.equal(target.value, '原稿ni', 'the reply does not touch the composition');
  target.type('你', 2, 4, 'insertCompositionText');
  target.dispatchEvent(new Event('compositionend'));
  await later();
  assert.equal(target.value, '原稿你云端');
  assert.deepEqual(fixture.toasts, [['已填入语音文字']]);
});

test('a host stop after dictation ended but before compositionend discards the pending final phrase', async (t) => {
  const {bridge, page, target, fixture, start, hostStop} = await setup(t, {type:'note'});
  const id = await start();
  bridge.speech(id, 'ready');
  bridge.speech(id, 'hypothesis', {text:'你好'});
  target.dispatchEvent(new Event('compositionstart'));
  target.type('ni', 4, 4, 'insertCompositionText');
  bridge.speech(id, 'result', {text:'你好啊'});
  bridge.speech(id, 'end', {reason:'silence'});
  await fixture.finished;
  assert.ok(page.find('voice-cloud-retry'), 'the session has ended and is waiting for the composition');
  hostStop();
  assert.equal(page.find('voice-cloud-retry'), null);
  target.type('呢', 4, 6, 'insertCompositionText');
  target.dispatchEvent(new Event('compositionend'));
  await later();
  assert.equal(target.value, '原稿你好呢', 'the hidden window writes nothing that was not already shown');
});

test('a host stop after a website result but before compositionend discards that result', async (t) => {
  const {bridge, target, fixture, start, upload, hostStop} = await setup(t, {mode:'cloud'});
  await start();
  await start();
  const send = await upload();
  target.dispatchEvent(new Event('compositionstart'));
  target.type('ni', 2, 2, 'insertCompositionText');
  bridge.reply(send[1], 200, '云端');
  await fixture.finished;
  hostStop();
  target.type('你', 2, 4, 'insertCompositionText');
  target.dispatchEvent(new Event('compositionend'));
  await later();
  assert.equal(target.value, '原稿你');
  assert.deepEqual(fixture.toasts, [], 'no 已填入语音文字');
});

test('a host stop after a finished cloud retry but before compositionend discards that result', async (t) => {
  const {bridge, page, target, fixture, start, upload, hostStop} = await setup(t, {type:'note'});
  const id = await start();
  bridge.speech(id, 'result', {text:'本地'});
  await start();
  bridge.speech(id, 'end', {reason:'stopped'});
  await fixture.finished;
  const cloud = page.find('voice-cloud-retry').onclick();
  const send = await upload();
  target.dispatchEvent(new Event('compositionstart'));
  target.type('ni', 4, 4, 'insertCompositionText');
  bridge.reply(send[1], 200, '云端结果');
  await cloud;
  hostStop();
  target.type('呢', 4, 6, 'insertCompositionText');
  target.dispatchEvent(new Event('compositionend'));
  await later();
  assert.equal(target.value, '原稿本地呢', 'the local text on screen stays; the cloud text is not written');
  assert.deepEqual(fixture.toasts, []);
});

test('a start the host refuses because the window is hidden drops the recording', async (t) => {
  const {bridge, page, fixture, start, leaked} = await setup(t);
  const id = await start();
  bridge.speech(id, 'unavailable', {reason:'hidden'});
  assert.equal(fixture.recorder.state, 'inactive', 'the page recorder stops too');
  await fixture.finished;
  assert.ok(!bridge.kinds().includes('haoduoyu:voice-send'), 'nothing is uploaded');
  assert.deepEqual(fixture.toasts, []);
  assert.equal(page.find('voice-speech-notice'), null);
  assert.equal(leaked(), 0);
});

test('a missing language pack shows a settings link and falls back to the website after the selection', async (t) => {
  const {bridge, page, target, fixture, start, upload, hostStop, leaked} = await setup(t, {value:'买牛奶和面包', selection:[3, 6]});
  const id = await start();
  bridge.speech(id, 'unavailable', {reason:'language-pack'});
  assert.equal(leaked(), 0, 'the host listener is released at once');
  const notice = page.find('voice-speech-notice');
  assert.match(notice.children[0].textContent, /中文.*语音包/);
  notice.children[1].onclick();
  assert.deepEqual(bridge.messages.at(-1), ['haoduoyu:speech-settings', 'speech']);
  await start();
  const send = await upload();
  assert.ok(send, 'the recording goes through the existing website flow');
  target.type('X', 0, 0);
  bridge.reply(send[1], 200, '鸡蛋。');
  await fixture.finished;
  assert.equal(target.value, 'X买牛奶和面包鸡蛋', 'the selection is not replaced and typing during the upload is kept');
  assert.equal(target.focused, 0);
  assert.deepEqual(fixture.toasts, [['已填入语音文字']]);
  hostStop();
});

test('a cloud retry never replaces text the user changed while it was uploading', async (t) => {
  const {bridge, page, target, fixture, start, upload} = await setup(t, {type:'note'});
  const id = await start();
  bridge.speech(id, 'result', {text:'本地结果'});
  await start();
  bridge.speech(id, 'end', {reason:'stopped'});
  await fixture.finished;
  const cloud = page.find('voice-cloud-retry').onclick();
  const send = await upload();
  target.type('改', 2, 3);
  target.setSelectionRange(0, 0);
  bridge.reply(send[1], 200, '云端结果');
  await cloud;
  assert.equal(target.value, '原稿改地结果', 'the edited text is kept');
  const notice = page.find('voice-speech-notice');
  assert.match(notice.children[0].textContent, /云端识别结果：云端结果/);
  notice.children[1].onclick();
  assert.equal(target.value, '云端结果原稿改地结果', 'the user can insert it at the caret');
});

test('a page change cancels an in-flight cloud retry', async (t) => {
  const {bridge, page, target, fixture, start, upload, hostStop} = await setup(t);
  const id = await start();
  bridge.speech(id, 'result', {text:'本地'});
  await start();
  bridge.speech(id, 'end', {reason:'stopped'});
  await fixture.finished;
  const cloud = page.find('voice-cloud-retry').onclick();
  const send = await upload();
  hostStop();
  await cloud;
  assert.deepEqual(bridge.messages.at(-1), ['haoduoyu:voice-cancel', send[1]]);
  bridge.reply(send[1], 200, '迟到的云端结果');
  assert.equal(target.value, '原稿本地');
});

test('a network drop after some text keeps it and says so', async (t) => {
  const {bridge, page, target, fixture, start} = await setup(t);
  const id = await start();
  bridge.speech(id, 'ready');
  bridge.speech(id, 'result', {text:'第一句'});
  bridge.speech(id, 'hypothesis', {text:'第二'});
  bridge.speech(id, 'end', {reason:'network'});
  await fixture.finished;
  assert.equal(target.value, '原稿第一句第二');
  assert.match(fixture.toasts[0][0], /网络中断.*已保留/);
  assert.ok(page.find('voice-cloud-retry'));
  assert.ok(!bridge.kinds().includes('haoduoyu:voice-send'), 'nothing is uploaded without the user asking');
});

test('a network failure before any text falls back to the website', async (t) => {
  const {bridge, fixture, start, upload} = await setup(t);
  const id = await start();
  bridge.speech(id, 'ready');
  bridge.speech(id, 'end', {reason:'network'});
  assert.equal(fixture.recorder.state, 'inactive', 'the recorder stops with the failed session');
  assert.ok(await upload());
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

test('the cloud setting keeps the website flow and still protects typing', async (t) => {
  const {bridge, fixture, target, start, upload} = await setup(t, {mode:'cloud'});
  assert.equal(await start(), undefined, 'no Windows dictation is started');
  await start();
  const send = await upload();
  target.type('前', 0, 0);
  bridge.reply(send[1], 200, '云端');
  await fixture.finished;
  assert.equal(target.value, '前原稿云端');
});

test('a microphone the page cannot open shows the settings link and records nothing', async (t) => {
  const {bridge, page, start} = await setup(t, {microphone:'NotAllowedError'});
  assert.equal(await start(), undefined);
  const notice = page.find('voice-speech-notice');
  assert.match(notice.children[0].textContent, /没有麦克风权限/);
  notice.children[1].onclick();
  assert.deepEqual(bridge.messages, [['haoduoyu:speech-settings', 'microphone-privacy']]);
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
