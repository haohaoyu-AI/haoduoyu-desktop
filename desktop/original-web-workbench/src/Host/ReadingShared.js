  // 阅读小窗和书房大窗口共用。只在 https://haoduoyu.xyz/reading/ 的最外层页面里运行，不改网站的数据和请求。
  // 选择器都来自网站书房自己的 id 和类名；哪天对不上，就退回网站原来的样子，正文照样能读。
  const post = chrome.webview.postMessage.bind(chrome.webview);
  const $ = id => document.getElementById(id);
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
  const root = () => document.documentElement;
  const drawn = el => !!el && el.getClientRects().length > 0;
  const zoomKeys = e => {
    if (!e.ctrlKey || e.altKey || e.metaKey || !['=', '+', '-', '0'].includes(e.key)) return;
    e.preventDefault();
    post('reading:zoom:' + (e.key === '0' ? 'reset' : e.key === '-' ? 'out' : 'in'));
  };
  let turned = 0;
  addEventListener('wheel', e => {
    if (!e.ctrlKey) return;
    e.preventDefault();
    turned += e.deltaY;
    if (Math.abs(turned) < 50) return;
    post('reading:zoom:' + (turned < 0 ? 'in' : 'out'));
    turned = 0;
  }, {capture: true, passive: false});

  // 开着面板、菜单、小书童，选着字，或有没写完的话。
  const layered = () => [...document.querySelectorAll('dialog[open],.tutor:not([hidden]),.pick-menu:not([hidden]),[role=menu],[role=dialog]')].some(drawn);
  const typed = () => [...document.querySelectorAll('textarea')].some(box => drawn(box) && box.value.trim());
  Object.defineProperty(window, '__readingBusy', {value: () => layered() || typed() || !getSelection().isCollapsed});

  // 同一本书可能在另一个窗口里也开着。本人在这里往下读了，就告诉程序，程序去提醒那一边。
  // 只认动手引起的变化，程序自己挪回原处的不算。
  const place = () => {
    const reader = $('reader');
    return reader && !reader.hidden ? [$('current')?.textContent, $('seek')?.value, $('text')?.querySelector('h1,.kicker')?.textContent, Math.round($('viewport')?.scrollTop || 0)].join('|') : '';
  };
  let base = '', checking = 0, still = 0;
  function check() {
    const now = place();
    if (now === base) still++;
    else { if (base && now) post('reading:moved'); base = now; still = 0; }
    checking = still < 4 ? setTimeout(check, 250) : 0;
  }
  // 反过来，那一边读过去了，这里的位置就旧了。旧的不能再写，所以第一下操作先不算数，等程序重新载入到最新的地方。
  // 在面板、笔记、小书童里打字和点击不碰正文的位置，照常算数。
  let behind = false, blocked = () => {};
  const inside = e => !!e.target.closest?.('dialog,.tutor,.pick-menu,[role=menu],[role=dialog],textarea');
  const hand = e => {
    if (!e.isTrusted) return;
    if (behind && !inside(e) && e.key !== 'Escape' && !['Control', 'Alt', 'Shift', 'Meta'].includes(e.key)) {
      e.preventDefault();
      e.stopImmediatePropagation();
      post('reading:entered');
      blocked(e);
      return;
    }
    still = 0;
    if (!checking) { base = place(); checking = setTimeout(check, 120); }
  };
  for (const type of ['wheel', 'keydown', 'pointerdown', 'mousedown', 'pointerup', 'click']) addEventListener(type, hand, {capture: true, passive: false});
  chrome.webview.addEventListener('message', ({data}) => { if (data?.kind === 'reading-behind') behind = data.on === true; });

  // 接着读：先等书架和云盘清单都有了，再点开指定的那本，没有指定就点「继续阅读」。
  let asking = 0;
  const fetching = window.fetch;
  window.fetch = async function (input, ...rest) {
    const path = new URL(input instanceof Request ? input.url : input, location.href).pathname;
    if (!path.startsWith('/api/reading/')) return fetching.call(this, input, ...rest);
    asking++;
    try { return await fetching.call(this, input, ...rest); }
    finally { setTimeout(() => asking--, 0); }
  };
  const opened = () => {
    const library = $('library');
    return !library || library.hidden || library.classList.contains('locked') || !!document.querySelector('dialog[open]');
  };
  const cards = () => [...document.querySelectorAll('#books .open')];
  const readable = card => (card.getAttribute('aria-label') || '').startsWith('阅读《');
  function latest() {
    // 有 #record 的新书架里，「接着读」可能是只有微信读书划线的书，还可能和有正文的书同名，光看书名分不出来。
    // 书架按最近读的排，直接取第一本有正文、读到一半的。只有划线的书留给本人自己点。
    if ($('record')) return cards().find(card => readable(card) && /\d%/.test(card.querySelector('.hint')?.textContent || ''));
    return document.querySelector('#resume button');
  }
  async function openBook(title) {
    const end = Date.now() + 12000;
    let quiet = 0;
    while (Date.now() < end && !opened()) {
      const wanted = title && cards().find(card => card.getAttribute('aria-label') === '阅读《' + title + '》');
      const listed = $('query') && !$('query').disabled;
      quiet = listed && !asking ? quiet + 1 : 0;
      const found = wanted || (quiet >= 4 || listed && Date.now() > end - 8000 ? latest() : null);
      if (found) {
        found.click();
        // 大书要读一会儿。页面自己有「取消」，取消后回到书架。
        while (!opened()) {
          await wait(100);
          if ($('busy')?.hidden !== false) break;
        }
        break;
      }
      if (quiet >= 4) break;
      await wait(100);
    }
  }

  // 纸的颜色。页面底色可能已经透明了，所以问的是 --bg 算出来是什么颜色，再画一笔读回来，写成什么格式都认得。
  const surface = () => document.querySelector('.reading-surface') || document.body;
  let probe, brush;
  function colorOf(value) {
    if (!probe) {
      probe = document.createElement('i');
      probe.style.cssText = 'position:fixed;width:0;height:0;visibility:hidden';
      brush = document.createElement('canvas').getContext('2d', {willReadFrequently: true});
    }
    probe.style.backgroundColor = '';
    probe.style.backgroundColor = value;
    if (probe.parentNode !== surface()) surface().append(probe);
    brush.clearRect(0, 0, 1, 1);
    brush.fillStyle = getComputedStyle(probe).backgroundColor;
    brush.fillRect(0, 0, 1, 1);
    const [r, g, b, a] = brush.getImageData(0, 0, 1, 1).data;
    return a === 255 ? [r, g, b].map(n => n.toString(16).padStart(2, '0')).join('') : '';
  }
  function watchPaper(read) {
    let last = '';
    const look = () => {
      const color = read();
      if (color && color !== last) post('reading:paper:' + (last = color));
    };
    look();
    const watch = new MutationObserver(look);
    for (const el of [root(), document.body, surface()]) watch.observe(el, {attributes: true, attributeFilter: ['data-theme', 'data-skin', 'class', 'style']});
    const meta = document.querySelector('meta[name=theme-color]');
    if (meta) watch.observe(meta, {attributes: true, attributeFilter: ['content']});
    return look;
  }
