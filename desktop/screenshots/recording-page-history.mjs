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
  assert.equal(await page.locator('#detail :is(.tabs,#labelEdit,#delete,#classify,#remote,#saveAudio,#retry,#download,#restore):visible').count(), 0);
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
  await page.click('#historyMonth');
  assert.equal(await page.locator('#historyGrid button').count(),12);
  await page.click('#historyYear');
  assert.equal(await page.locator('#historyGrid button').count(),10);
  const decade = Number((await page.textContent('#historyDecade')).slice(0,4));
  await page.click('#historyLater');
  assert.ok((await page.textContent('#historyDecade')).startsWith(String(decade + 10)));
  for (let first = decade + 10; first > 2010; first -= 10) await page.click('#historyEarlier');
  await shot('history-years');
  await page.locator('#historyGrid').getByText('2016年',{exact:true}).click();
  await shot('history-pick-month');
  await page.locator('#historyGrid').getByText('2月',{exact:true}).click();
  const month = await last();
  assert.deepEqual([month.q,month.from,month.to,month.offset,month.pending],['观察','2016-02-01','2016-02-29',0,false]);
  assert.equal(await page.textContent('#historyMonth'),'2016年2月');
  await reply([{...first,date:null,group:'clue',clue_dates:['2016-02-29'],raw_date_hint:'2016-02-29'},
    {...first,date:null,group:'conflict',clue_dates:['2016-02-02','2018-03-21']}]);
  assert.deepEqual(await headings(),['2016年2月 · 待核','日期线索冲突 · 待核']);
  assert.match(await page.locator('#list button').first().textContent(),/2016-02-29 待核/);
  assert.match(await page.locator('#list button').last().textContent(),/日期冲突待核/);
  await page.click('#historyMoreFilters');
  await page.fill('[name=from]', '2016-01-01');
  await page.fill('[name=to]', '2016-12-31');
  await page.click('#historyForm [type=submit]');
  const prior = await last();
  assert.deepEqual([prior.q, prior.from, prior.to, prior.offset], ['观察', '2016-01-01', '2016-12-31', 0]);
  await page.click('#historyMoreFilters');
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
  assert.equal((await sent('historyDetail')).length, 0, '旧版网站只显示原声和元数据');

  const a = '22222222-3333-4444-8888-000000000001', b = a.slice(0, -1) + '2';
  const manual = {...first, date: null, group: 'clue', clue_dates: ['2018-03-21'], raw_date_hint: '线索 2018-03-21',
    title: '我改的温室观察笔记', original_title: first.title, result_status: 'ready', detail_id: a};
  const suggested = {...manual, title: '从芽到第一片叶的变化20180321', original_title: '合成片段二',
    detail_id: b, play: play.slice(0, -1) + '3'};
  const review = Array.from({length: 3}, (_, i) => ({...manual, title: '待回听样本 ' + i, group: 'conflict',
    result_status: 'needs_review', detail_id: null, play: play.slice(0, -1) + (4 + i)}));
  const v1 = async () => host({serial: (await last()).serial, historyPage: {result_version: 1,
    items: [manual, suggested, ...review, missing], next: null}});
  const rows = page.locator('#list button');
  const reads = () => sent('historyDetail');
  const response = (request, transcript, summary = '合成总结') => host({serial: request.serial,
    historyDetail: {result_version: 1, result_status: 'ready', detail_id: request.id, transcript, ai_summary: summary}});
  const text = id => page.textContent('#history' + id);
  await page.setViewportSize({width: 1160, height: 780});
  await page.click('#historyForm [type=reset]');
  await v1();
  assert.equal(await rows.count(), 6);
  assert.deepEqual(await headings(), ['2018年3月 · 待核', '日期线索冲突 · 待核', '日期待核']);
  assert.equal(await page.locator('#list [aria-current=true]').count(), 0);
  assert.equal(await page.isVisible('#detail'), false);
  assert.equal((await reads()).length, 0);
  await shot('history-index-only');
  await rows.nth(0).click();
  const r1 = (await reads()).at(-1);
  assert.equal(r1.id, a);
  assert.equal(await page.textContent('#title'), manual.title);
  assert.ok((await text('Original')).includes(first.title));
  await rows.nth(1).click();
  const r2 = (await reads()).at(-1);
  assert.equal(r2.id, b);
  assert.equal(await page.textContent('#title'), suggested.title);
  await rows.nth(0).click();
  const r3 = (await reads()).at(-1);
  assert.equal((await reads()).length, 3);
  assert.equal((await sent('historyCancel')).length, 2);
  await response(r1, '不允许出现的旧内容');
  await response(r2, '上一条的文字');
  await response({...r3, id: b}, '编号不符');
  assert.equal(await text('Transcript'), '');
  const long = '合成观察记录。\n'.repeat(10000) + '末尾 <img src=x onerror="alert(1)">';
  await response(r3, long, '第一段\n第二段 <b>纯文字</b>');
  assert.equal(await text('Transcript'), long);
  assert.equal(await text('Summary'), '第一段\n第二段 <b>纯文字</b>');
  assert.equal(await page.locator('#historyText img,#historyText b').count(), 0);
  await shot('history-reading');
  await page.click('#historyJump');
  await page.locator('#historyTop').scrollIntoViewIfNeeded();
  assert.ok(await page.locator('section.card').evaluate(n => n.scrollTop > 20000));
  await host({historyDownloads: []});
  assert.ok(await page.locator('section.card').evaluate(n => n.scrollTop > 20000));
  await shot('history-full-end');
  await page.click('#historyTop');
  await page.setViewportSize({width: 640, height: 560});
  for (let i = 2; i < 5; i++) {
    await rows.nth(i).click();
    assert.ok(await rows.nth(i).evaluate(button => {
      const title = button.querySelector('strong').getBoundingClientRect();
      return button.getAttribute('aria-current') === 'true' &&
        button.contains(document.elementFromPoint(title.left + 8, title.top + title.height / 2));
    }), '窄窗里选中项的标题应在可见区域');
    assert.equal(await text('Transcript'), '');
    assert.equal(await text('Summary'), '');
    assert.match(await text('Message'), /待回听/);
    assert.equal(await page.isVisible('#historySave'), true);
  }
  await shot('history-review-compact');
  await rows.nth(5).click();
  assert.equal(await page.isVisible('#historySave'), false);
  assert.equal((await reads()).length, 3);
  await page.setViewportSize({width: 1000, height: 700});
  await rows.nth(1).click();
  const failed = (await reads()).at(-1);
  await host({serial: failed.serial, id: b, historyDetailError: 'retry'});
  assert.equal(await text('Retry'), '重试');
  await page.click('#historyRetry');
  const retried = (await reads()).at(-1);
  assert.equal(retried.id, b);
  await response(retried, '', '');
  assert.match(await text('Transcript'), /暂无/);
  await rows.nth(0).click();
  await host({serial: (await reads()).at(-1).serial, id: a, historyDetailError: 'refresh'});
  assert.equal(await text('Retry'), '刷新列表');
  await page.click('#historyRetry');
  await v1();
  assert.equal(await text('Transcript'), '');
  await rows.nth(0).click();
  const closed = (await reads()).at(-1);
  await host({historyRecordings: false});
  await response(closed, '撤权后的迟到回包');
  assert.equal(await text('Transcript'), '');
  assert.equal(await text('Summary'), '');
  assert.equal(await tab.isVisible(), false);
  assert.equal(await page.inputValue('#origin'), 'import');
  assert.equal(await page.isVisible('#labelEdit'), true);
  assert.equal(await page.isVisible('#import'), true);
}
