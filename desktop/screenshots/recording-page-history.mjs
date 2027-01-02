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
  await reply([first, missing], null, null);
  await page.getByText(first.title, {exact: true}).first().click();
  assert.equal((await sent('historyDetail')).length, 0, '旧版无 result_version 时不发 historyDetail');
  await page.click('#backToList');
  await page.getByText(missing.title, {exact: true}).first().click();
  assert.equal(await page.isVisible('#player'), false, 'missing_audio 隐藏播放器');
  assert.equal(await page.isVisible('#historySave'), false, 'missing_audio 隐藏下载按钮');
  assert.equal((await sent('historyDetail')).length, 0);
  await page.click('#backToList');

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
  await page.click('#backToList');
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
  await page.click('#backToList');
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

  // 日记录音页签切换 + 首屏 partial=true 且 next=null 时单次点击自动跳过重叠页（0 -> 25），再点 50 拿到第 3 页同日两条（52 条唯一、末页停止）
  const makeDiary = (n, day, hh) => ({
    id: 'diary-' + String(n).padStart(3, '0'), source: 'app', mode: 'diary',
    title: '合成日记 ' + n, business_day: day,
    started_at: Date.parse(day + 'T' + hh + ':00Z'), duration_ms: 120000, status: 'done', status_label: '已整理', origin: 'haoduoyu'
  });
  const p1 = Array.from({length: 25}, (_, i) => makeDiary(i + 1, '2026-12-' + String(31 - i).padStart(2, '0'), '01:00'));
  const p2 = Array.from({length: 25}, (_, i) => makeDiary(i + 26, '2026-11-' + String(30 - i).padStart(2, '0'), '01:00'));
  const p3 = [makeDiary(51, '2026-10-15', '00:30'), makeDiary(52, '2026-10-15', '12:30')];
  await host({cloud: p1, partial: true, next: null, labels: 'ready', import: true});
  await page.click('#tabDiary');
  assert.equal(await page.locator('.load-earlier').isVisible(), true, '首屏 partial=true 且 next=null 仍显示更早入口');
  await page.click('.load-earlier');
  const firstReq = (await sent('loadMoreSite')).at(-1);
  assert.equal(firstReq.offset, 0);
  // 首个 offset=0 与首屏完全重叠，应自动续拉 1 页 offset=25（不递归）
  await host({cloud: p1, append: true, next: 25});
  const secondReq = (await sent('loadMoreSite')).at(-1);
  assert.equal(secondReq.offset, 25, '首次重叠页自动续拉 1 页 offset=25');
  await host({cloud: p2, append: true, next: 50});
  assert.equal((await sent('loadMoreSite')).length, 2, '已新增后不递归续拉');
  await page.click('.load-earlier');
  const thirdReq = (await sent('loadMoreSite')).at(-1);
  assert.equal(thirdReq.offset, 50);
  await host({cloud: p3, append: true, next: null});
  assert.equal(await page.locator('#list [data-recording-id]').count(), 52, '52 条唯一无重复');
  assert.equal(await page.locator('.load-earlier').count(), 0, '末页停止隐藏更早按钮');

  // 回归：无参首屏返回混合非空 next=53 时，首次进入日记录音更早仍必须从 offset=0 起步，不能误用 53 跳过第 51/52 条
  const beforeMixed = (await sent('loadMoreSite')).length;
  await page.click('#tabLong');
  await host({cloud: p1, partial: true, next: 53, labels: 'ready', import: true});
  await page.click('#tabDiary');
  assert.equal(await page.locator('.load-earlier').isVisible(), true);
  await page.click('.load-earlier');
  const mixedFirst = (await sent('loadMoreSite')).at(-1);
  assert.equal(mixedFirst.offset, 0, '混合首屏 next=53 时首次更早必须从 offset=0 起步');
  assert.equal((await sent('loadMoreSite')).length, beforeMixed + 1);
  await host({cloud: p3, append: true, next: null});
  await shot('recording-diary-tab');
  await page.click('#tabLong');
}
