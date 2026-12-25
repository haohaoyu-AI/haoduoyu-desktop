// Keep original calendar dates unchanged, including unknown dates. These are
// read-only view rows, never inputs to the recording job or website catalog.
export function historyRow(item, index) {
  const date = item.date || item.raw_date_hint || '日期待核';
  const month = item.date ? item.date.slice(0, 4) + '年' + Number(item.date.slice(5, 7)) + '月' : '日期待核';
  const seconds = Math.floor(item.duration_ms / 1000);
  const duration = seconds > 0 ? Math.floor(seconds / 60) + ':' + String(seconds % 60).padStart(2, '0') : '';
  const play = item.status === 'missing_audio' ? '' : item.play || '';
  const status = [{
    normal: '原声已归档', decode_anomaly: '解码异常 · 保留原件', duration_anomaly: '时长异常 · 保留原件',
    suspected_duplicate: '疑似重复待核', missing_audio: '未取得原声'
  }[item.status] || '状态待核'];
  if (item.review && item.status !== 'suspected_duplicate') status.push('疑似重复待核');
  if (!play && item.status !== 'missing_audio') status.push('暂不能回听');
  return {id: 'history:' + index, title: item.title, month, date, duration, status: status.join(' · '),
    siteOnly: true, play, hasAudio: !!play, warning: item.status !== 'normal' || !!item.review || !item.date};
}

export function historyView(el, render) {
  const form = el('historyForm'), fields = form.elements, more = el('historyMore'), info = el('historyInfo');
  const saving = new Set();
  let serial = 0, next, query, items = [], busy = false;
  function load(reset) {
    if (reset) {
      const pending = fields.pending.checked;
      const from = pending ? '' : fields.from.value, to = pending ? '' : fields.to.value;
      fields.to.setCustomValidity(from && to && from > to ? '结束日期不能早于开始日期' : '');
      if (!form.reportValidity()) return;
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
    get items() { return items; },
    get empty() { return busy ? '正在读取历史录音…' : info.textContent || '没有找到匹配的历史录音。'; },
    open() {
      render();
      load(true);
    },
    close() {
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
          for (const item of page.items) items.push(historyRow(item, items.length));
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
