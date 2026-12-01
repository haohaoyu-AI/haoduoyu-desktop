import test from 'node:test';
import assert from 'node:assert/strict';
import {trackDesktopEdits} from '../frontend/web/local/desktop-close.mjs';

function fixture() {
  const listeners = new Map(), messages = [];
  const doc = {title:'合成工作台', addEventListener:(name, fn) => listeners.set(name,fn), querySelector:() => null};
  const win = {MutationObserver:class {observe() {}}, setTimeout:fn => fn()};
  const api = trackDesktopEdits(win,doc,{postMessage:message => messages.push(message)});
  function field(id, text, dataset = {}) {
    return {id, dataset, isConnected:true, value:text, defaultValue:'', form:{dataset:{date:'2026-12-01'}},
      matches:selector => selector.startsWith('textarea'), closest:() => null, getAttribute:() => null};
  }
  function type(target, value) {
    listeners.get('beforeinput')({target});
    target.value = value;
    listeners.get('input')({target});
  }
  return {api, field, type, messages};
}
test('预填的复盘和队列数据无需确认，改后恢复原值也可直接关闭', () => {
  const {api,field,type}=fixture(), score=field('metric','42');
  assert.deepEqual(api.snapshot(),[]);
  type(score,'43');
  assert.deepEqual(api.snapshot(),[{label:'metric',text:'43',page:'合成工作台',journaled:false}]);
  type(score,'42');
  assert.deepEqual(api.snapshot(),[]);
});
test('待办本机事务成功才清除对应编辑，提交期间后输入的同文草稿仍保留', () => {
  const {api,field,type,messages}=fixture(), todo=field('todo-text','');
  const request={method:'POST',body:{date:'2026-12-01',text:'合成事项'}};
  type(todo,'合成事项');
  const earlier=api.captureCommit('/todos',request);
  type(todo,'新内容');type(todo,'合成事项');
  earlier();
  assert.equal(api.snapshot().length,1);
  api.captureCommit('/todos',request)();
  assert.deepEqual(api.snapshot(),[]);
  assert.deepEqual(messages.at(-1),['app-edit-state',[]]);
});
test('碎碎念只确认对应编号和文本，未提交的删除也能找回', () => {
  const {api,field,type}=fixture(), note=field('entry-test','旧文字',{noteEntryEditor:'synthetic'});
  type(note,'');
  assert.equal(api.snapshot()[0].text,'');
  api.captureCommit('/note-entries/other',{method:'PUT',body:{text:''}})();
  assert.equal(api.snapshot().length,1);
  api.captureCommit('/note-entries/synthetic',{method:'PUT',body:{text:''}})();
  assert.deepEqual(api.snapshot(),[]);
});
