// 阅读小窗里的书房页。只在 https://haoduoyu.xyz/reading/ 的最外层页面里运行，不改网站的数据和请求。
// 选择器都来自网站书房自己的 id 和类名；哪天对不上，就退回网站原来的样子，正文照样能读。
if (self === top && location.origin === 'https://haoduoyu.xyz' && location.pathname.startsWith('/reading/')) {
  const post = chrome.webview.postMessage.bind(chrome.webview);
  const $ = id => document.getElementById(id);
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
  const root = () => document.documentElement;

  // 上下两条工具栏浮在正文上面，出现和收起都不推动正文。书名、章节计数和「正在打开《…》」不显示。
  const sheet = new CSSStyleSheet();
  sheet.replaceSync(`
    #reader>.reader-bar{position:absolute!important;grid-area:auto!important;left:0;right:0;z-index:2;
      background:var(--bg);opacity:0;pointer-events:none;transition:opacity .14s}
    #reader>.reader-bar:first-child{top:0}
    #reader>.pager{bottom:0}
    html[data-reading-tools] #reader>.reader-bar,#reader>.reader-bar:has(:focus-visible){opacity:1;pointer-events:auto}
    #viewport,.tutor-body,#record-view{scrollbar-width:thin;scrollbar-color:#80808066 transparent}
    #current{visibility:hidden!important}
    #busy-label{display:none!important}
    #text:not(.pdf)>.kicker{display:none!important}
    html:not([data-reading-settled]) #library{visibility:hidden!important}
    html:not([data-reading-settled]) body::before{content:"正在打开…";position:fixed;inset:0;display:grid;place-items:center;
      color:var(--muted,#676e65);font-size:14px;pointer-events:none}
    @media(prefers-reduced-motion:reduce){#reader>.reader-bar{transition:none}}
  `);
  document.adoptedStyleSheets.push(sheet);

  // Esc 一下就把整个小窗收起，书童、目录开着也一样。它们留在原处，再打开时还在。
  // 输入法正在选字时，Esc 归输入法。
  addEventListener('keydown', e => {
    if (!e.isTrusted || e.isComposing || e.keyCode === 229) return;
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopImmediatePropagation();
      if (!e.repeat) post('reading:hide');
    } else if (e.ctrlKey && !e.altKey && !e.metaKey && ['=', '+', '-', '0'].includes(e.key)) {
      e.preventDefault();
      post('reading:zoom:' + (e.key === '0' ? 'reset' : e.key === '-' ? 'out' : 'in'));
    }
  }, true);
  let turned = 0;
  addEventListener('wheel', e => {
    if (!e.ctrlKey) return;
    e.preventDefault();
    turned += e.deltaY;
    if (Math.abs(turned) < 50) return;
    post('reading:zoom:' + (turned < 0 ? 'in' : 'out'));
    turned = 0;
  }, {capture: true, passive: false});

  // 工具在三种时候出现：指针靠近上下边或右边那列按钮、键盘走到工具上、指针在小窗自己的顶条上。拖选正文时不出现。
  let edge = false, keys = false, strip = false, picked = false, shown = false, leaving = 0;
  function tools() {
    const on = edge || keys || strip || picked;
    const apply = () => {
      leaving = 0;
      shown = on;
      root().toggleAttribute('data-reading-tools', on);
      post('reading:tools:' + (on ? 1 : 0));
    };
    // 宿主会连着几次说「指针不在了」。已经在等着收起，就不要从头再等。
    if (on === shown || on) { clearTimeout(leaving); leaving = 0; }
    if (on !== shown) { if (on) apply(); else leaving ||= setTimeout(apply, 450); }
  }
  // 窗口够宽时，网站把按钮竖着排在正文右边。指针走到那一列也算靠边，工具已经出来时，从上边往下走到按钮的一路都算。
  const atColumn = e => {
    const box = document.querySelector('#reader[data-rail] .controls')?.getBoundingClientRect();
    if (!box?.width) return false;
    return shown ? e.clientX > box.left - 24 : e.clientX >= box.left && e.clientX <= box.right && e.clientY >= box.top && e.clientY <= box.bottom;
  };
  const atEdge = e => {
    const reach = shown ? 76 : 44;
    return e.clientY < reach || e.clientY > innerHeight - reach || atColumn(e);
  };
  addEventListener('pointermove', e => {
    if (e.buttons || e.pointerType === 'touch') return;
    const near = atEdge(e);
    if (near !== edge) { edge = near; tools(); }
  }, {capture: true, passive: true});
  // 图片书点正文左右两侧会翻页。手指点上下边叫出工具的那一下，不同时翻页。
  let summoned = -1e4;
  addEventListener('pointerup', e => {
    if (e.pointerType !== 'touch') return;
    edge = atEdge(e);
    if (edge && !shown) summoned = e.timeStamp;
    tools();
  }, {capture: true, passive: true});
  addEventListener('click', e => {
    if (e.timeStamp - summoned > 500 || !e.target.closest?.('#viewport')?.querySelector('#text.pictures')) return;
    e.preventDefault();
    e.stopImmediatePropagation();
  }, true);
  addEventListener('blur', () => { if (keys) { keys = false; tools(); } });
  chrome.webview.addEventListener('message', ({data}) => {
    if (data?.kind === 'reading-strip') { strip = data.on === true; tools(); }
    if (data?.kind === 'reading-rest') { edge = strip = false; tools(); }
    if (data?.kind === 'reading-open') void start(typeof data.title === 'string' ? data.title : '');
  });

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
  const settle = () => root().setAttribute('data-reading-settled', '');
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
  let started = false;
  async function start(title) {
    if (started) return;
    started = true;
    const end = Date.now() + 12000;
    let quiet = 0;
    while (Date.now() < end && !opened()) {
      const wanted = title && cards().find(card => card.getAttribute('aria-label') === '阅读《' + title + '》');
      const drawn = $('query') && !$('query').disabled;
      quiet = drawn && !asking ? quiet + 1 : 0;
      const found = wanted || (quiet >= 4 || drawn && Date.now() > end - 8000 ? latest() : null);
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
    settle();
  }

  function paper() {
    const rgb = getComputedStyle(document.querySelector('.reading-surface') || document.body).backgroundColor.match(/^rgb\((\d+), (\d+), (\d+)\)$/);
    if (rgb) post('reading:paper:' + rgb.slice(1).map(n => Number(n).toString(16).padStart(2, '0')).join(''));
  }
  document.addEventListener('DOMContentLoaded', () => {
    paper();
    new MutationObserver(paper).observe(document.querySelector('.reading-surface') || document.body, {attributes: true, attributeFilter: ['data-theme', 'class']});
    document.addEventListener('mouseleave', () => { if (edge) { edge = false; tools(); } });
    const keyboard = () => {
      const now = !!document.querySelector('#reader>.reader-bar :focus-visible');
      if (now !== keys) { keys = now; tools(); }
    };
    document.addEventListener('focusin', keyboard);
    document.addEventListener('focusout', () => setTimeout(keyboard, 0));
    // 现在线上这版选完字要点「小书童」，所以选了字就把那条工具栏拿出来。
    // 新版网站选字后自己弹菜单，没有这个按钮，这里就不动。
    const picking = () => {
      const now = !!$('reader-companion') && !$('reader').hidden && !getSelection().isCollapsed && $('text').contains(getSelection().anchorNode);
      if (now !== picked) { picked = now; tools(); }
    };
    addEventListener('pointerup', () => setTimeout(picking, 0), true);
    addEventListener('keyup', picking, true);
    document.addEventListener('selectionchange', () => { if (picked && getSelection().isCollapsed) picking(); });
    post('reading:ready');
  }, {once: true});
}
