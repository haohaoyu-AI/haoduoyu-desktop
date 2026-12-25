import assert from 'node:assert/strict';

// 同一录音页和假宿主。回听使用安装版 Windows 走查的合成 MP3，此处只验证入口和指令。
export async function checkHistory({page, host, sent, shot}) {
  const tab = page.locator('#historyTab');
  assert.equal(await tab.isVisible(), false);
  await host({historyRecordings: false});
  assert.equal(await tab.isVisible(), false);
  await host({historyRecordings: true});
  assert.equal((await sent('historyList')).length, 0);
  await page.selectOption('#origin', 'import');
  await tab.click();
  const last = async () => (await sent('historyList')).at(-1);
  const reply = async (items, next = null) => host({serial: (await last()).serial, historyPage: {items, next}});
  const play = '11111111-2222-4444-8888-000000000001';
  const first = {date: '2018-03-21', title: '合成音轨 · 温室里的春天', duration_ms: 93000, status: 'normal', play};
  const missing = {title: '合成音轨 · 没有日期', raw_date_hint: '某年春季', status: 'missing_audio'};
  const headings = () => page.locator('#list h3').allTextContents();
  await reply([first], 25);
  await page.click('#historyMore');
  assert.equal((await last()).offset, 25);
  await host({historyFailed: true, serial: (await last()).serial});
  assert.equal(await page.textContent('#historyMore'), '重试');
  await page.click('#historyMore');
  assert.equal((await last()).offset, 25);
  await reply([{...first, title: '合成音轨 · 另一段', play: null, status: 'suspected_duplicate'},
    {...first, title: '合成音轨 · 晨间观察', date: '2016-11-05', status: 'decode_anomaly', review: 'legacy_md5', play: play.slice(0, -1) + '2'},
    missing]);
  assert.deepEqual(await headings(), ['2018年3月', '2016年11月', '日期待核']);
  assert.equal(await page.locator('#detail :is(.tabs,#labelEdit,#delete,#classify,#remote,#retry,#download,#restore):visible').count(), 0);
  assert.equal(await page.getAttribute('#player', 'preload'), 'none');
  assert.equal(await page.getAttribute('#player', 'src'), 'https://audio.recordings.invalid/history/' + play);
  await shot('history-months');
  await page.click('#historySave');
  assert.deepEqual((await sent('historySave')).at(-1), {action: 'historySave', id: play});
  await host({historySaved: play, result: '已下载原件'});
  assert.equal(await page.textContent('#notice'), '已下载原件');
  await page.getByText('合成音轨 · 晨间观察', {exact: true}).first().click();
  assert.match(await page.textContent('#status'), /解码异常.*疑似重复待核/);
  assert.equal(await page.isVisible('#historySave'), true);
  await page.fill('[name=q]', '观察');
  await page.fill('[name=from]', '2016-01-01');
  await page.fill('[name=to]', '2016-12-31');
  await page.click('#historyForm [type=submit]');
  const prior = await last();
  assert.deepEqual([prior.q, prior.from, prior.to, prior.offset], ['观察', '2016-01-01', '2016-12-31', 0]);
  await page.check('[name=pending]');
  await page.click('#historyForm [type=submit]');
  const pending = await last();
  assert.deepEqual([pending.pending, pending.from, pending.to], [true, '', '']);
  await reply([missing]);
  await host({serial: prior.serial, historyPage: {items: [first], next: null}});
  assert.deepEqual(await headings(), ['日期待核']);
  assert.equal(await page.textContent('#meta'), '某年春季');
  assert.equal(await page.isVisible('#player'), false);
  assert.equal(await page.isVisible('#historySave'), false);
  await page.setViewportSize({width: 780, height: 640});
  await shot('history-pending');
  await page.click('#historyForm [type=reset]');
  const cleared = await last();
  assert.deepEqual([cleared.q, cleared.pending, cleared.from, cleared.to, cleared.offset], ['', false, '', '', 0]);
  await reply([]);
  assert.match(await page.textContent('#empty'), /没有找到/);
  await host({historyRecordings: false});
  assert.equal(await tab.isVisible(), false);
  assert.equal(await page.inputValue('#origin'), 'import');
  assert.equal(await page.isVisible('#labelEdit'), true);
  assert.equal(await page.isVisible('#import'), true);
}
