import assert from 'node:assert/strict';

// Chromium 假宿主，拦截本地媒体域名。93 秒合成静音 WAV，分段上限与网站一致。
async function mockAudio(page) {
  const wave = Buffer.alloc(44 + 93 * 16000);
  wave.write('RIFF');
  wave.writeUInt32LE(wave.length - 8, 4);
  wave.write('WAVEfmt ', 8);
  wave.writeUInt32LE(16, 16);
  wave.writeUInt16LE(1, 20);
  wave.writeUInt16LE(1, 22);
  wave.writeUInt32LE(8000, 24);
  wave.writeUInt32LE(16000, 28);
  wave.writeUInt16LE(2, 32);
  wave.writeUInt16LE(16, 34);
  wave.write('data', 36);
  wave.writeUInt32LE(wave.length - 44, 40);
  const starts = [];
  await page.route('https://audio.recordings.invalid/history/**', async route => {
    const range = /^bytes=(\d+)-(\d*)$/.exec((await route.request().allHeaders()).range || 'bytes=0-');
    const start = Number(range[1]), end = Math.min(Number(range[2] || wave.length - 1), wave.length - 1, start + 524287);
    starts.push(start);
    await route.fulfill({status: 206, headers: {'content-type': 'audio/wav', 'accept-ranges': 'bytes',
      'content-range': 'bytes ' + start + '-' + end + '/' + wave.length, 'cache-control': 'no-store'},
      body: wave.subarray(start, end + 1)});
  });
  return starts;
}

export async function checkHistory({page, host, sent, shot}) {
  const starts = await mockAudio(page);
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
  assert.equal(await page.locator('#player').evaluate(p => Number.isNaN(p.duration)), true);
  assert.equal(starts.length, 0, '点播放前应只看索引，不读原声');
  await shot('history-before-play');
  await page.locator('#player').evaluate(p => p.play(), undefined, {timeout: 12000});
  await page.waitForFunction(() => Math.abs(document.querySelector('#player').duration - 93) < .01);
  await page.locator('#player').evaluate(p => { p.pause(); p.currentTime = 79; });
  await page.waitForFunction(() => {
    const audio = document.querySelector('#player');
    return !audio.seeking && Math.abs(audio.currentTime - 79) < .1;
  });
  assert.ok(starts.some(offset => offset >= 524288), '跨段回听要请求后续原声');
  await shot('history-months');
  await page.click('#historySave');
  assert.deepEqual((await sent('historySave')).at(-1), {action: 'historySave', id: play});
  const download = result => host({historyDownloads: [{play, title: first.title, result}]});
  await download('');
  assert.equal(await page.isDisabled('#historySave'), true);
  await page.getByText('合成音轨 · 晨间观察', {exact: true}).first().click();
  assert.match(await page.textContent('#status'), /解码异常.*疑似重复待核/);
  assert.equal(await page.isVisible('#historySave'), true);
  assert.equal(await page.isDisabled('#historySave'), false);
  await page.click('#historyDownloads button');
  assert.deepEqual((await sent('historyDismiss')).at(-1), {action: 'historyDismiss', id: play});
  for (const result of ['已取消下载', '已下载原件', '下载失败']) {
    await download(result);
    assert.ok((await page.textContent('#historyDownloads')).includes('「' + first.title + '」' + result));
    assert.equal(await page.textContent('#title'), '合成音轨 · 晨间观察');
  }
  await shot('history-save-other-row');
  await host({historyDownloads: []});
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
