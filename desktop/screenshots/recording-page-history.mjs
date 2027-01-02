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
  // 新版录音库只保留「长录音」与「日记录音」，无独立 #historyTab；历史录音按原录制日期融入长录音。
  assert.equal(await page.locator('#historyTab').count(), 0);
  await host({historyRecordings: false});
  await host({historyRecordings: true});
  const last = async () => (await sent('historyList')).at(-1);
  const reply = async (items, next = null, version = 1) => host({serial: (await last()).serial, historyPage: {result_version: version, items, next}});
  const play = '11111111-2222-4444-8888-000000000001';
  const a = '22222222-3333-4444-8888-000000000001', b = a.slice(0, -1) + '2';
  const first = {date: '2018-03-21', title: '合成音轨 · 温室里的春天', original_title: '原始标题 · 温室', duration_ms: 93000, status: 'normal', play, result_status: 'ready', detail_id: a};
  const second = {date: '2016-11-05', title: '合成音轨 · 晨间观察', status: 'decode_anomaly', review: 'legacy_md5', duration_ms: 60000, play: play.slice(0, -1) + '2', result_status: 'ready', detail_id: b};
  const clue = {date: null, group: 'clue', clue_dates: ['2016-02-29'], raw_date_hint: '2016-02-29', title: '合成音轨 · 日期线索待核', status: 'normal', duration_ms: 30000, play: play.slice(0, -1) + '3'};
  const conflict = {date: null, group: 'conflict', clue_dates: ['2016-02-02', '2018-03-21'], title: '合成音轨 · 日期冲突待核', status: 'normal', duration_ms: 30000, play: play.slice(0, -1) + '4'};
  const missing = {title: '合成音轨 · 没有日期', raw_date_hint: '某年春季', status: 'missing_audio'};

  // 旧版无 result_version 时不发 historyDetail，且 missing_audio 隐藏播放器与下载按钮
  await reply([first, missing], null, undefined);
  await page.getByText(first.title, {exact: true}).first().click();
  assert.equal((await sent('historyDetail')).length, 0, '旧版无 result_version 时不发 historyDetail');
  await page.getByText(missing.title, {exact: true}).first().click();
  assert.equal(await page.isVisible('#player'), false, 'missing_audio 隐藏播放器');
  assert.equal(await page.isVisible('#historySave'), false, 'missing_audio 隐藏下载按钮');
  assert.equal((await sent('historyDetail')).length, 0);

  // 切换到 result_version=1：分页、重试、clue/conflict 待核分组展示
  await host({historyRecordings: false});
  await host({historyRecordings: true});
  await reply([first], 25, 1);
  await page.click('#historyMore');
  assert.equal((await last()).offset, 25);
  await host({historyFailed: true, serial: (await last()).serial});
  assert.match(await page.textContent('#historyMore'), /重试/);
  await page.click('#historyMore');
  assert.equal((await last()).offset, 25);
  await reply([second, clue, conflict, missing], null, 1);
  const headings = await page.locator('#list h3').allTextContents();
  assert.ok(headings.some(h => h.includes('2016年2月 · 待核')), '展示 clue 待核分组');
  assert.ok(headings.some(h => h.includes('日期线索冲突 · 待核')), '展示 conflict 待核分组');
  assert.ok(headings.some(h => h.includes('日期待核')), '展示无日期待核分组');

  // 选中第一条历史录音：点播放前只看索引，不读原声；播放并拖动后才请求后续分段。
  await page.getByText(first.title, {exact: true}).first().click();
  assert.equal(await page.getAttribute('#player', 'preload'), 'none');
  assert.equal(await page.getAttribute('#player', 'src'), 'https://audio.recordings.invalid/history/' + play);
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

  // 原件后台下载与取消/完成提示
  await page.click('#historySave');
  assert.deepEqual((await sent('historySave')).at(-1), {action: 'historySave', id: play});
  const download = result => host({historyDownloads: [{play, title: first.title, result}]});
  await download('');
  assert.equal(await page.isDisabled('#historySave'), true);
  await page.getByText(second.title, {exact: true}).first().click();
  assert.match(await page.textContent('#status'), /解码异常.*疑似重复待核/);
  assert.equal(await page.isVisible('#historySave'), true);
  assert.equal(await page.isDisabled('#historySave'), false);
  await page.click('#historyDownloads button');
  assert.deepEqual((await sent('historyDismiss')).at(-1), {action: 'historyDismiss', id: play});
  await download('已下载原件');
  assert.ok((await page.textContent('#historyDownloads')).includes('「' + first.title + '」已下载原件'));
  await shot('history-save-other-row');
  await host({historyDownloads: []});

  // 按需详情读取 + 慢响应保护 + XSS 纯文本防护
  const reads = () => sent('historyDetail');
  const response = (request, transcript, summary = '合成总结') => host({serial: request.serial,
    historyDetail: {result_version: 1, result_status: 'ready', detail_id: request.id, transcript, ai_summary: summary}});
  const r2 = (await reads()).at(-1);
  assert.equal(r2.id, b);
  await page.getByText(first.title, {exact: true}).first().click();
  const r3 = (await reads()).at(-1);
  assert.equal(r3.id, a);
  await response(r2, '上一条的慢响应');
  assert.equal(await page.textContent('#historyTranscript'), '');
  const long = '合成观察记录。\n'.repeat(200) + '末尾 <img src=x onerror="alert(1)">';
  await response(r3, long, '第一段\n第二段 <b>纯文字</b>');
  assert.equal(await page.textContent('#historyTranscript'), long);
  assert.equal(await page.textContent('#historySummary'), '第一段\n第二段 <b>纯文字</b>');
  assert.equal(await page.locator('#historyText img,#historyText b').count(), 0);
  await shot('history-reading');

  // 窄屏主从切换与返回列表
  await page.setViewportSize({width: 390, height: 740});
  await shot('recording-narrow-detail');
  await page.click('#backToList');
  await shot('recording-narrow-list');
  await page.setViewportSize({width: 1180, height: 760});

  // 日记录音页签切换
  await page.click('#tabDiary');
  await shot('recording-diary-tab');
  await page.click('#tabLong');
}
