// Keep original calendar dates unchanged, including unknown dates. These are
// read-only view rows, never inputs to the recording job or website catalog.
export function historyRow(item, index, version) {
  const date = item.date || item.raw_date_hint || '日期待核';
  const period = day => day.slice(0, 4) + '年' + Number(day.slice(5, 7)) + '月';
  const month = item.date ? period(item.date) : item.group === 'conflict' ? '日期线索冲突 · 待核'
    : item.group === 'clue' && item.clue_dates?.[0] ? period(item.clue_dates[0]) + ' · 待核' : '日期待核';
  const seconds = Math.floor(item.duration_ms / 1000);
  const duration = seconds > 0 ? Math.floor(seconds / 60) + ':' + String(seconds % 60).padStart(2, '0') : '';
  const play = item.status === 'missing_audio' ? '' : item.play || '';
  const status = [{
    normal: '原声已归档', decode_anomaly: '解码异常 · 保留原件', duration_anomaly: '时长异常 · 保留原件',
    suspected_duplicate: '疑似重复待核', missing_audio: '未取得原声'
  }[item.status] || '状态待核'];
  if (item.review && item.status !== 'suspected_duplicate') status.push('疑似重复待核');
  if (!play && item.status !== 'missing_audio') status.push('暂不能回听');
  const modern = version === 1;
  const result = modern && item.status !== 'missing_audio' ? item.result_status : null;
  const detail = result === 'ready' ? item.detail_id : null;
  if (detail) status.unshift('可读');
  else if (result === 'needs_review') status.unshift('待回听');
  else if (modern && item.status !== 'missing_audio') status.push('暂无文字');
  if (!item.date && item.raw_date_hint) status.push(item.group === 'conflict' ? '日期冲突待核' : '日期待核');
  // The website resolves manual edits first. A suggested title is never a source of dates.
  const original = modern ? item.original_title : '';
  return {id: 'history:' + index, title: item.title || original, original, detail, result, modern,
    month, date, duration, status: status.join(' · '), siteOnly: true, play, hasAudio: !!play,
    missing: item.status === 'missing_audio', warning: item.status !== 'normal' || !!item.review || !item.date || result === 'needs_review'};
}

export function historyView(el, render) {
  const form = el('historyForm'), fields = form.elements, more = el('historyMore'), info = el('historyInfo');
  const saving = new Set();
  let serial = 0, next, query, items = [], busy = false;
  let reading = 0, pendingRow = null;
  const text = el('historyText'), message = el('historyMessage'), retry = el('historyRetry');
  const scroll = el('detail').parentElement;
  function clearText() {
    if (pendingRow) chrome.webview.postMessage({action: 'historyCancel', id: ''});
    pendingRow = null;
    text.hidden = retry.hidden = true;
    retry.onclick = null;
    message.textContent = el('historySummary').textContent = el('historyTranscript').textContent = '';
    scroll.scrollTop = 0;
  }
  function select(row) {
    clearText();
    if (!row.detail) {
      message.textContent = row.missing ? '未取得原声，暂无文字。'
        : row.result === 'needs_review' ? '这条录音待回听，暂时没有可读的整理结果。'
        : row.modern ? '这条录音暂时没有可读的文字。' : '当前网站尚未提供历史录音的文字。';
      return;
    }
    pendingRow = row;
    message.textContent = '正在读取这条录音的总结和全文…';
    chrome.webview.postMessage({action: 'historyDetail', id: row.detail, serial: ++reading});
  }
  el('historyJump').onclick = () => el('historyFullHeading').scrollIntoView();
  el('historyTop').onclick = () => { scroll.scrollTop = 0; };
  function load(reset) {
    if (reset) {
      const pending = fields.pending.checked;
      const from = pending ? '' : fields.from.value, to = pending ? '' : fields.to.value;
      fields.to.setCustomValidity(from && to && from > to ? '结束日期不能早于开始日期' : '');
      if (!form.reportValidity()) return;
      clearText();
      query = {q: fields.q.value.trim(), from, to, pending};
      items = [];
      next = 0;
      el('list').scrollTop = 0;
      el('notice').textContent = '';
    }
    info.textContent = items.length ? '正在读取历史录音…' : '';
    more.hidden = true;
    busy = true;
    chrome.webview.postMessage({action: 'historyList', id: '', serial: ++serial, offset: next, ...query});
    render();
  }
  form.onsubmit = event => { event.preventDefault(); load(true); };
  form.oninput = () => fields.to.setCustomValidity('');
  const dates = disabled => { fields.from.disabled = fields.to.disabled = disabled; };
  fields.pending.onchange = () => dates(fields.pending.checked);
  form.onreset = event => {
    event.preventDefault();
    fields.q.value = fields.from.value = fields.to.value = '';
    fields.pending.checked = false;
    dates(false);
    load(true);
  };
  more.onclick = () => load(false);
  return {
    select,
    receiveDetail(data) {
      const row = pendingRow, detail = data.historyDetail;
      if (!row || reading !== data.serial || row.detail !== (detail?.detail_id ?? data.id)) return;
      pendingRow = null;
      if (detail?.result_version === 1 && detail.result_status === 'ready' &&
          typeof detail.ai_summary === 'string' && typeof detail.transcript === 'string') {
        message.textContent = '';
        el('historySummary').textContent = detail.ai_summary.trim() ? detail.ai_summary : '暂无 AI 总结。';
        el('historyTranscript').textContent = detail.transcript.trim() ? detail.transcript : '暂无转写文字。';
        text.hidden = false;
        return;
      }
      const refresh = data.historyDetailError !== 'retry';
      message.textContent = refresh ? '这条录音的文字已不可用，请刷新列表。' : '暂时读不到这条录音的文字，请稍后重试。';
      retry.textContent = refresh ? '刷新列表' : '重试';
      retry.onclick = () => refresh ? load(true) : select(row);
      retry.hidden = false;
    },
    get items() { return items; },
    get empty() {
      if (items.length) return '请选择一条历史录音。标有「可读」的录音可查看 AI 总结和转写全文。';
      return busy ? '正在读取历史录音…' : info.textContent || '没有找到匹配的历史录音。';
    },
    open() {
      render();
      load(true);
    },
    close() {
      clearText();
      chrome.webview.postMessage({action: 'historyClose', id: ''});
      ++serial;
      busy = false;
      items = [];
      more.hidden = true;
      info.textContent = '';
      el('notice').textContent = '';
    },
    transfers(downloads) {
      const panel = el('historyDownloads');
      saving.clear();
      panel.hidden = !downloads.length;
      panel.replaceChildren(...downloads.map(({play, title, result}) => {
        const line = document.createElement('div'), text = document.createElement('span'), action = document.createElement('button');
        if (!result) saving.add(play);
        text.textContent = '「' + title + '」' + (result || '正在下载，离开录音库后继续');
        action.textContent = result ? '关闭' : '取消下载';
        action.onclick = () => chrome.webview.postMessage({action: 'historyDismiss', id: play});
        line.append(text, action);
        return line;
      }));
    },
    receive(data) {
      if (data.serial === serial && busy) {
        busy = false;
        if (data.historyFailed) {
          info.textContent = '历史录音暂时没读出来。';
          more.textContent = '重试';
          more.hidden = false;
        } else {
          const page = data.historyPage;
          for (const item of page.items) items.push(historyRow(item, items.length, page.result_version));
          next = page.next;
          more.hidden = next == null;
          more.textContent = '加载更多';
          info.textContent = '';
        }
      }
    },
    download(row) {
      const button = el('historySave');
      button.hidden = !row?.play;
      if (button.hidden) return;
      button.disabled = saving.has(row.play);
      button.textContent = button.disabled ? '正在下载…' : '下载原件';
      button.onclick = () => {
        el('notice').textContent = '';
        chrome.webview.postMessage({action: 'historySave', id: row.play});
      };
    }
  };
}
