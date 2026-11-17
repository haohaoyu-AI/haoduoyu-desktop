import assert from 'node:assert/strict';
import test from 'node:test';
import {installStickyTodoRefresh} from '../frontend/web/local/sticky-refresh.mjs';

function fixture(refresh) {
  const timers = [];
  const window = Object.assign(new EventTarget(), {setTimeout: callback => timers.push(callback)});
  const document = Object.assign(new EventTarget(), {visibilityState: 'visible', activeElement: null});
  const stop = installStickyTodoRefresh({window, document, refresh});
  return {document, stop, commit: () => window.dispatchEvent(new Event('haoduoyu:native-todo-committed')),
    async flush() {while (timers.length) await timers.shift()();}};
}

test('native commits coalesce and wait until the todo composer loses focus', async () => {
  let reads = 0;
  const f = fixture(async () => { reads++; });
  f.document.activeElement = {id: 'todo-text', value: '合成草稿'};
  f.commit(); f.commit();
  await f.flush();
  assert.equal(reads, 0);
  assert.equal(f.document.activeElement.value, '合成草稿');
  f.document.dispatchEvent(new Event('focusout'));
  f.document.activeElement = null;
  await f.flush();
  assert.equal(reads, 1);
  f.stop(); f.commit(); await f.flush();
  assert.equal(reads, 1);
});

test('a composer focused during the read defers paint and preserves the invalidation', async () => {
  let reads = 0, painted = 0;
  const f = fixture(async canPaint => {
    reads++;
    if (reads === 1) f.document.activeElement = {id: 'todo-text', value: '合成输入'};
    if (!canPaint()) return false;
    painted++;
  });
  f.commit(); await f.flush();
  assert.equal(reads, 1);
  assert.equal(painted, 0);
  f.document.dispatchEvent(new Event('focusout'));
  f.document.activeElement = null;
  await f.flush();
  assert.equal(reads, 2);
  assert.equal(painted, 1);
  f.stop();
});
