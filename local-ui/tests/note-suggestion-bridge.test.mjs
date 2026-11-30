import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {desktopNoteSuggestionSetting, requestDesktopNoteSuggestion} from '../frontend/web/local/note-suggestions.mjs';
import {parityTransforms} from '../scripts/november-parity-transforms.mjs';

class FakeBridge extends EventTarget {
  messages = [];
  postMessage(message) { this.messages.push(message); }
  reply(id, data) {
    this.dispatchEvent(new MessageEvent('message', {data:{type:'haoduoyu:note-suggestion-result',id,data}}));
  }
}

function setup(t) {
  const bridge = new FakeBridge(), preference = new Map();
  const fields = {chrome:{webview:bridge}, __haoduoyuDesktopNoteSuggestions:true,
    localStorage:{getItem:key => preference.get(key)}};
  for (const [key,value] of Object.entries(fields)) {
    const previous = Object.getOwnPropertyDescriptor(globalThis,key);
    Object.defineProperty(globalThis,key,{configurable:true,writable:true,value});
    t.after(() => previous ? Object.defineProperty(globalThis,key,previous) : delete globalThis[key]);
  }
  return {bridge, allow:() => preference.set('local:v1:00000000-0000-4000-8000-000000000001:website-note-suggestions','enabled')};
}

test('note inference requires an opt-in and projects only relevant read-only model suggestions',async t => {
  const {bridge,allow} = setup(t), emojiLabel = '🐠'.repeat(20);
  const input = {text:'纯合成的碎碎念', labels:['测试',emojiLabel], current:['已贴']};
  assert.match(desktopNoteSuggestionSetting(), /haoduoyu\.xyz/);
  assert.doesNotMatch(desktopNoteSuggestionSetting(), / checked/);
  assert.equal((await requestDesktopNoteSuggestion(input)).off,true);
  assert.equal(bridge.messages.length,0);
  allow();
  assert.match(desktopNoteSuggestionSetting(), / checked/);
  const read = requestDesktopNoteSuggestion(input);
  const [[action,id,body]] = bridge.messages;
  assert.equal(action,'haoduoyu:note-suggestion-send');
  assert.deepEqual(body,input);
  bridge.reply(crypto.randomUUID(),{needs_model:false});
  const todo = {text:'可确认的合成待办',when:'day',date:'2026-11-30'};
  const repeat = {text:'可确认的定期待办',when:'every_week',period:'2026-W49',recurrence:'week'};
  bridge.reply(id,{needs_model:true,todos:[todo,repeat,{text:'错误日期',when:'day',date:'2026-02-31'}],
    labels:['猜到的标签','测试','测试'],extra:'ignored'});
  assert.deepEqual(await read,{needs_model:true,todo:{...todo,inferred:false,due_date:null},
    todos:[{...todo,inferred:false,due_date:null},{...repeat,inferred:false,date:null,due_date:null}],labels:['测试']});
});

test('idea requests omit labels, late responses are ignored, and oversized bodies stay local',async t => {
  const {bridge,allow} = setup(t);
  allow();
  const input = {text:'纯合成的想法正文',labels:['不发送这个标签'],current:['也不发送']};
  const cancel = new AbortController(), cancelled = requestDesktopNoteSuggestion(input,{idea:true,signal:cancel.signal});
  const [[,id,body]] = bridge.messages;
  assert.deepEqual(body,{text:input.text,labels:[],current:[]});
  cancel.abort();
  bridge.reply(id,{needs_model:true,todos:[{text:'过期结果',when:'none'}]});
  assert.equal((await cancelled).off,true);
  assert.deepEqual(bridge.messages[1],['haoduoyu:note-suggestion-cancel',id]);
  const idea = requestDesktopNoteSuggestion(input,{idea:true});
  bridge.reply(bridge.messages[2][1],{needs_model:true,todos:[{text:'合成想法待办',when:'none'}]});
  assert.deepEqual(await idea,{needs_model:true,todo:'合成想法待办'});
  const labels=Array.from({length:40},(_,index)=>'一个很长的标签用于验证本地请求限额继续增加长度为了占位'+index);
  assert.equal((await requestDesktopNoteSuggestion({text:'长'.repeat(4000),labels,current:labels})).off,true);
  assert.equal(bridge.messages.length,3);
});

test('all desktop parity transforms apply once with settings beside the offline settings entry',async () => {
  const files = new Map();
  for (const [name,before,after] of parityTransforms) {
    const code = files.get(name) ?? await readFile(new URL('../frontend/web/' + name,import.meta.url),'utf8');
    assert.equal(code.split(before).length,2,name + ' ' + before.split('\n')[0]);
    files.set(name,code.replace(before,after));
  }
  assert.match(files.get('controller.mjs'),/offline-settings-entry[^\n]+desktopNoteSuggestionSetting\(\)/);
  assert.match(files.get('pages/ideas.mjs'),/form\(\) !== activeForm/);
});
