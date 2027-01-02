// Windows 原生录音页的回归：贴标签时，顶栏的导入进度照样隔几秒更新，但不打断正在输入的字。
// 只把页面文件原样端出来，用假宿主（chrome.webview）喂合成数据；不构建、不跑 .NET、不连任何网站。
// 输入法里「还没选定的字」用浏览器调试接口的 Input.imeSetComposition 造出来，和真输入法走的是同一条路。
// 用法：node recording-page-labels.mjs <仓库根目录> [截图目录] [录音页目录，默认用仓库里的]
import {chromium} from 'playwright';
import {checkHistory} from './recording-page-history.mjs';
import {createServer} from 'node:http';
import {readFile, mkdir} from 'node:fs/promises';
import {resolve} from 'node:path';
import assert from 'node:assert/strict';

const root = resolve(process.argv[2] || '.');
const shots = process.argv[3] ? resolve(process.argv[3]) : '';
const pageDir = resolve(process.argv[4] || resolve(root, 'desktop/original-web-workbench/src/Host/Recorder/Page'));
const coreDir = resolve(root, 'local-ui/frontend/web/core');
const types = {html: 'text/html; charset=utf-8', js: 'text/javascript', mjs: 'text/javascript', css: 'text/css'};
const server = createServer(async (request, response) => {
  const name = (request.url.split('?')[0].slice(1) || 'index.html').replace(/[^\w.-]/g, '');
  try {
    const body = await readFile(resolve(['safe-markdown.mjs', 'dom.mjs'].includes(name) ? coreDir : pageDir, name));
    response.writeHead(200, {'Content-Type': types[name.split('.').at(-1)] || 'text/plain'}).end(body);
  } catch { response.writeHead(404).end(); }
});
await new Promise(done => server.listen(0, '127.0.0.1', done));
if (shots) await mkdir(shots, {recursive: true});

const SITE_ID = 'aaaaaaaa-0000-4000-8000-000000000001';
const local = [{id: '1'.repeat(32), title: '合成本机周会', date: '2026-12-23 10:00', duration: '32:10', status: '已整理', mode: 'long',
  archived: true, hasAudio: false, analysis: '合成的整理稿'}];
const cloud = [
  {id: SITE_ID, source: 'web', mode: 'long', title: '合成导入的课', business_day: '2026-12-24', duration_ms: 840000, status: 'done',
    status_label: '已整理', origin: 'import', labels: ['上课'], can_label: true},
  {id: 'aaaaaaaa-0000-4000-8000-000000000002', source: 'app', mode: 'long', title: '合成读书会', business_day: '2026-12-23',
    duration_ms: 2460000, status: 'done', status_label: '已整理', origin: 'haoduoyu', labels: [], can_label: true}];
const index = transfers => ({rows: local, cloud, labels: 'ready', label_choices: ['上课', '会议'], import: true, transfers});

const browser = await chromium.launch();
let failed = null;
try {
  const page = await (await browser.newContext({viewport: {width: 1180, height: 760}})).newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  // 假宿主：记下录音页发来的每句话；问进度时按排好的顺序回话（排完了就一直回最后一句），和真宿主一样只回 {transfers}。
  await page.addInitScript(() => {
    const listeners = [];
    window.sent = [];
    window.briefs = [];
    window.host = data => { for (const listener of listeners) listener({data}); };
    window.chrome = {webview: {
      addEventListener: (name, listener) => listeners.push(listener),
      postMessage: message => {
        window.sent.push(message);
        if (message.action !== 'transferStatus') return;
        const brief = window.briefs.length > 1 ? window.briefs.shift() : window.briefs[0];
        if (brief !== undefined) setTimeout(() => window.host({transfers: brief}), 20);
      }}};
  });
  await page.goto('http://127.0.0.1:' + server.address().port + '/index.html');
  await page.waitForFunction(() => window.sent.some(message => message.action === 'ready'));
  const host = data => page.evaluate(message => window.host(message), data);
  const sent = action => page.evaluate(name => window.sent.filter(message => message.action === name), action);
  const input = () => page.evaluate(() => {
    const box = document.querySelector('#labelNew');
    return !box ? null : {same: box === window.kept, focused: document.activeElement === box, value: box.value, disabled: box.disabled,
      caret: [box.selectionStart, box.selectionEnd], ime: {...window.ime}};
  });
  const labels = () => page.evaluate(() => [...document.querySelectorAll('#labels .tag')]
    .map(node => node.textContent + (node.getAttribute('aria-pressed') === 'true' ? '*' : '')));
  const badge = () => page.evaluate(() => { const one = document.querySelector('#transferBadge');
    return one.hidden ? '' : one.textContent + (one.classList.contains('bad') ? '!' : ''); });
  const shot = name => shots ? page.screenshot({path: resolve(shots, name + '.png')}) : null;
  const cdp = await page.context().newCDPSession(page);

  // 空闲时保留导入，处理结束后从「导入」来源还能回看。旧回执没有 processing。
  await host(index({sending: 0, sent: 1, attention: 0, percent: 0}));
  assert.equal(await page.isVisible('#import'), true);
  assert.equal(await page.isVisible('#transfers'), false);
  await shot('import-idle');
  await page.click('[data-recording-id="site:' + SITE_ID + '"]');
  assert.equal(await page.isVisible('#list'), false, '点录音进入独立播放器应隐藏列表');
  await page.click('#saveAudio');
  assert.deepEqual(await sent('remoteDownload'), [{action:'remoteDownload',id:SITE_ID}]);
  await page.click('#backToList');
  assert.equal(await page.isVisible('#list'), true, '返回录音库应恢复列表');
  await page.click('[data-recording-id="' + local[0].id + '"]');
  assert.equal(await page.isVisible('#saveAudio'),false);
  assert.match(await page.textContent('#status'),/本机缺少原声/);
  await host({rows:[{...local[0],hasAudio:true,archived:false}]});
  assert.equal(await page.isVisible('#playerBar'), true, '有音频时应显示独立播放器控制条');
  await page.click('#playerSpeed');
  assert.equal(await page.textContent('#playerSpeed'), '1.25×', '倍速按钮应切换 1× -> 1.25×');
  await page.click('#saveAudio');
  assert.deepEqual(await sent('saveAudio'), [{action:'saveAudio',id:local[0].id}]);
  await page.click('#backToList');
  await host({rows:local});
  await page.locator('#tools button').last().click();
  await page.locator('#panel .filter-chip', {hasText: '导入'}).click();
  assert.equal(await page.getByRole('button',{name:'导入记录'}).isVisible(),true);
  await page.locator('#tools button').last().click();
  await page.locator('#panel .filter-chip', {hasText: '全部'}).click();
  await host({transfers:{sending:0, sent:1, attention:0, processing:1, percent:0}});
  assert.equal(await page.isVisible('#transfers'),true);
  assert.equal(await badge(),'处理中');
  await shot('import-processing');
  // 1 新版网站的回执：有一个文件正在传（40%）。打开导入的那条，点「改标签」。
  await page.evaluate(() => { window.briefs = [{sending: 1, sent: 0, attention: 0, percent: 55}, {sending: 0, sent: 0, attention: 1, percent: 0}]; });
  await host(index({sending: 1, sent: 0, attention: 0, percent: 40}));
  assert.equal(await badge(), '40%');
  await page.click('[data-recording-id="site:' + SITE_ID + '"]');
  await page.click('#labelEdit');
  await page.evaluate(() => {
    const box = window.kept = document.querySelector('#labelNew');
    window.ime = {start: 0, end: 0};
    box.addEventListener('compositionstart', () => window.ime.start++);
    box.addEventListener('compositionend', () => window.ime.end++);
  });
  assert.deepEqual((await input()).focused, true, '点开编辑后光标应在输入框里');

  // 2 先打两个字，再用输入法拼到一半（「ni」还没选字）。
  await page.keyboard.insertText('合成');
  await cdp.send('Input.imeSetComposition', {text: 'ni', selectionStart: 2, selectionEnd: 2});
  assert.deepEqual(await input(), {same: true, focused: true, value: '合成ni', disabled: false, caret: [4, 4], ime: {start: 1, end: 0}});

  // 3 拼字的时候跨过两次进度刷新（真的等录音页自己那个 5 秒），中间宿主还发来别的消息让整页重画。
  await page.waitForFunction(() => window.sent.filter(message => message.action === 'transferStatus').length >= 1, null, {timeout: 9000});
  await page.waitForFunction(() => document.querySelector('#transferBadge').textContent === '55%');
  await host({rows: local});
  await host({storageNotice: ''});
  assert.deepEqual(await input(), {same: true, focused: true, value: '合成ni', disabled: false, caret: [4, 4], ime: {start: 1, end: 0}},
    '第一次进度刷新和整页重画之后，正在拼的字应当还在');
  await page.waitForFunction(() => window.sent.filter(message => message.action === 'transferStatus').length >= 2, null, {timeout: 9000});
  await page.waitForFunction(() => document.querySelector('#transferBadge').textContent === '1');
  assert.equal(await badge(), '1!', '有文件要处理时，进度上的数字标红');
  assert.deepEqual(await input(), {same: true, focused: true, value: '合成ni', disabled: false, caret: [4, 4], ime: {start: 1, end: 0}},
    '第二次进度刷新（需处理）之后，正在拼的字应当还在');
  await shot('recording-labels-1-composing');

  // 4 接着拼完、选字：只结束这一次组字，字进了输入框。
  await cdp.send('Input.imeSetComposition', {text: 'nihao', selectionStart: 5, selectionEnd: 5});
  await cdp.send('Input.insertText', {text: '你好'});
  assert.deepEqual(await input(), {same: true, focused: true, value: '合成你好', disabled: false, caret: [4, 4], ime: {start: 1, end: 1}});

  // 5 把光标挪到中间；「需处理」不点掉会一直问，再跨一次刷新，光标和草稿都不动。
  await page.evaluate(() => document.querySelector('#labelNew').setSelectionRange(1, 3));
  await page.waitForFunction(() => window.sent.filter(message => message.action === 'transferStatus').length >= 3, null, {timeout: 9000});
  await host({rows: local});
  assert.deepEqual(await input(), {same: true, focused: true, value: '合成你好', disabled: false, caret: [1, 3], ime: {start: 1, end: 1}},
    '需处理状态下继续刷新，光标位置和草稿应当不变');

  // 6 点「加上」，网站说没存上：不冒充已存，草稿原样留在框里，光标回到框里。
  await page.click('#labelAdd');
  assert.deepEqual((await sent('label')).at(-1), {action: 'label', id: SITE_ID, add: '合成你好'});
  assert.deepEqual(await labels(), ['上课*', '会议'], '网站回话之前不改显示');
  assert.equal((await input()).disabled, true, '正在存的时候先不让改');
  await host({labelFailed: SITE_ID, notice: '标签没存上，请再试一次。'});
  assert.deepEqual(await labels(), ['上课*', '会议'], '没存上：显示的标签不变');
  assert.equal(await page.textContent('#notice'), '标签没存上，请再试一次。');
  assert.deepEqual(await input(), {same: true, focused: true, value: '合成你好', disabled: false, caret: [1, 3], ime: {start: 1, end: 1}},
    '没存上：草稿和光标都还在，能直接再试');
  await shot('recording-labels-2-save-failed');

  // 7 再点一次，这回网站确认了：标签出现，输入框清空，接着能贴下一个。
  await page.click('#labelAdd');
  await host({labelSaved: {id: SITE_ID, labels: ['上课', '合成你好'], choices: ['上课', '会议', '合成你好']}});
  assert.deepEqual(await labels(), ['上课*', '合成你好*', '会议']);
  assert.equal(await page.textContent('#notice'), '');
  assert.deepEqual(await input(), {same: true, focused: true, value: '', disabled: false, caret: [0, 0], ime: {start: 1, end: 1}});
  await shot('recording-labels-3-saved');

  // 8 写好了没点「加上」就点「完成」：没存上时编辑不收起、字还在；存上了才收起。
  await page.keyboard.insertText('尾巴');
  await page.click('#labelEdit');
  assert.deepEqual((await sent('label')).at(-1), {action: 'label', id: SITE_ID, add: '尾巴'});
  await host({labelFailed: SITE_ID, notice: '标签没存上，请再试一次。'});
  assert.deepEqual([(await input())?.value, await labels()], ['尾巴', ['上课*', '合成你好*', '会议']]);
  await page.click('#labelEdit');
  await host({labelSaved: {id: SITE_ID, labels: ['上课', '合成你好', '尾巴'], choices: ['上课', '会议', '合成你好', '尾巴']}});
  assert.equal(await input(), null, '存上以后编辑收起');
  assert.deepEqual(await labels(), ['上课', '合成你好', '尾巴']);
  await page.click('#backToList');
  await page.click('#byTag');
  assert.deepEqual(await page.evaluate(() => [...document.querySelectorAll('#rail .tags-nav button')].map(node => node.textContent.replace(/\d+$/, '').trim())),
    ['全部', '上课', '合成你好', '尾巴', '未标注']);
  await page.click('#byDate');

  // 9 都处理完了就不再问。
  await page.evaluate(() => { window.briefs = [{sending: 0, sent: 1, attention: 0, percent: 0}]; });
  const before = (await sent('transferStatus')).length;
  await page.waitForFunction(count => window.sent.filter(message => message.action === 'transferStatus').length > count, before, {timeout: 9000});
  await page.waitForFunction(() => document.querySelector('#transferBadge').hidden);
  assert.equal(await page.isVisible('#transfers'),false);
  const settled = (await sent('transferStatus')).length;
  await page.waitForTimeout(5600);
  assert.equal((await sent('transferStatus')).length, settled, '没有在传的、要处理的，就不再隔几秒问一次');
  await checkHistory({page, host, sent, shot});
  assert.deepEqual(errors, [], '页面不应报错');
  console.log('录音页贴标签回归：通过。问进度 ' + settled + ' 次，其中 3 次发生在输入过程中。');
} catch (error) {
  failed = error;
} finally {
  await browser.close();
  server.close();
}
if (failed) { console.error(failed); process.exit(1); }
