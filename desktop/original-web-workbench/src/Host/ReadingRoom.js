  // 书房大窗口。先向网页报到：这是单独的书房窗口，不是阅读小窗（约定见网站仓库的分窗口说明）。
  Object.defineProperty(window, '__haoduoyuWindows', {value: Object.freeze({version: 1, kind: 'room'})});

  // 「工作台」只把主窗口叫到前面。旧网页会自己跳走或另开一页，程序那边也拦着，这里先接住，点一下就到。
  addEventListener('click', e => {
    if (root().hasAttribute('data-reading-plain') && e.target.closest?.('#return-home,.to-desk')) {
      e.preventDefault();
      e.stopImmediatePropagation();
      post('open-workbench');
    }
  }, true);
  addEventListener('keydown', e => {
    if (!e.isTrusted || e.isComposing || e.repeat) return;
    if (e.key === 'BrowserBack' || e.key === 'ArrowLeft' && e.altKey && !e.ctrlKey && !e.shiftKey) {
      e.preventDefault();
      const lib = $('library');
      if (!lib || lib.hidden || lib.dataset.view === 'shelf') history.back();
    } else zoomKeys(e);
  }, true);

  // 「小窗」：把正在读的书搬到桌面小窗里。放在书房自己的两条工具栏里。
  const icon = '<svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="4" width="18" height="16" rx="2"/><path d="M13 12h5v5h-5z"/></svg>';
  function addEntry() {
    for (const [bar, before, fallbackFirst] of [[document.querySelector('#reader .controls'), '#mark-spot', true], [document.querySelector('.mast .top'), '#import', false]]) {
      if (!bar || bar.querySelector('[data-desktop-reading]')) continue;
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'control';
      button.dataset.desktopReading = '';
      button.title = '小窗阅读 · Ctrl+Alt+B';
      button.setAttribute('aria-label', '小窗');
      button.innerHTML = icon;
      button.onclick = e => { if (e.isTrusted) post('reading:widget'); };
      const anchor = before && bar.querySelector(':scope>' + before);
      bar.insertBefore(button, anchor || (fallbackFirst ? bar.firstChild : null));
    }
  }

  const sheet = new CSSStyleSheet();
  // 多了一个钮，窄窗口里别把「Aa」挤成两行。
  // 旧网页把带 chrome.webview 的书房都当小窗，两条栏要等小窗的指针才出来。大窗口里照网页平时的样子放出来。
  sheet.replaceSync(`
    #reader .controls>*{flex:none;white-space:nowrap}
    html[data-reading-plain][data-reading-settled] #reader#reader#reader[data-bars]>.reader-bar:first-child,
    html[data-reading-plain][data-reading-settled] #reader#reader#reader[data-bars=on]>.pager{opacity:1}
  `);
  document.adoptedStyleSheets.push(sheet);

  let plain = false, look = () => {};
  chrome.webview.addEventListener('message', ({data}) => {
    if (data?.kind !== 'reading-open') return;
    plain = data.plain === true;
    root().toggleAttribute('data-reading-plain', plain);
    look();
    // 新网页刷新后自己回到原书。旧网页要等它把书架画好，再收起套书。
    const back = typeof data.title === 'string' && data.title ? openBook(data.title) : Promise.resolve();
    if (plain) void back.finally(() => root().setAttribute('data-reading-settled', ''));
  });
  document.addEventListener('DOMContentLoaded', () => {
    // 没点到窗口上、只把指针移过来滚动时，窗口不会被激活，所以指针进来也说一声。
    root().addEventListener('mouseenter', () => post('reading:entered'));
    addEntry();
    new MutationObserver(addEntry).observe($('reading-app') || document.body, {childList: true});
    // 新网页把标题栏该用的颜色写在 theme-color 里，换皮肤、换纸色时会更新。
    look = watchPaper(() => plain ? colorOf('var(--bg)') : colorOf(document.querySelector('meta[name=theme-color]')?.content || 'var(--bg)'));
    post('reading:ready');
  }, {once: true});
