import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import assert from 'node:assert/strict';
// Synthetic DOM adapter exercises the actual readonly measurement script. This is
// deliberately not presented as a browser/WebView2 or native-input integration test.
const source = readFileSync(new URL('../../src/Host/HeaderlessPageGeometry.cs', import.meta.url), 'utf8').split('"""')[1];
const rect = (x, y, width, height) => ({ left: x, top: y, right: x + width, bottom: y + height, width, height });
const element = (bounds, kind, textRects = [], extra = {}) => ({
  getBoundingClientRect: () => bounds,
  matches: selectors => Boolean(kind && selectors.split(',').includes(kind)),
  childNodes: textRects.map(r => ({ nodeType: 3, textContent: 'synthetic text', rect: r })),
  style: { display: 'block', visibility: 'visible', opacity: '1', cursor: 'auto', backgroundImage: 'none', ...extra }
});
function run(elements, hostWidth = 400, options = {}) {
  let index = 0;
  const context = {
    innerWidth: options.width ?? 400, innerHeight: 600,
    visualViewport: { offsetLeft: 0, offsetTop: 0, scale: 1, ...options.visual },
    NodeFilter: { SHOW_ELEMENT: 1 }, Node: { TEXT_NODE: 3 },
    document: { body: {}, documentElement: { clientWidth: options.width ?? 400 }, createTreeWalker: () => ({ nextNode: () => elements[index++] }),
      createRange: () => { let selected; return { selectNodeContents: node => { selected = node; }, getClientRects: () => [selected.rect], detach() {} }; } },
    getComputedStyle: (node, pseudo) => pseudo ? { content: 'none' } : node.style,
  };
  return JSON.parse(JSON.stringify(vm.runInNewContext(`${source}(${hostWidth})`, context)));
}
const elements = [element(rect(16, 8, 120, 44), '', [rect(16, 20, 100, 20)]),
  element(rect(340, 8, 44, 44), 'button'), element(rect(200, 5, 20, 20), 'svg')];
assert.equal(run(elements).rects.length, 3);
assert.deepEqual(run([element(rect(10, 50, 44, 20), 'button')]).rects, []);
assert.equal(run([element(rect(10, 100, 44, 20), 'button')], 400, { width: 1600 }).rects.length, 1);
assert.deepEqual(run([element(rect(10, 5, 44, 20), 'button', [], { visibility: 'hidden' })]).rects, []);
assert.equal(run([], 400, { visual: { scale: 1.5 } }), null);
assert.equal(run([], NaN), null);
assert.equal(run(Array.from({ length: 2050 }, () => element(rect(0, 0, 5, 5), 'svg'))), null);
const drawer = '.review-drawer[role="dialog"]';
assert.equal(run([element(rect(96, 0, 304, 600), drawer)]).drawerLeft, 96);
assert.equal(run([element(rect(0, 0, 400, 600), drawer)]).drawerLeft, 0);
assert.equal(run([element(rect(96, 12, 304, 580), drawer)]).drawerLeft, null);
assert.equal(run([element(rect(96, 0, 210, 600), drawer)]).drawerLeft, null);
console.log('PASS 11 synthetic DOM geometry checks; no browser or native window created.');
