  // 上下两条工具栏浮在正文上面，出现和收起都不推动正文。书名、章节计数和「正在打开《…》」不显示。
  // 底板由小窗自己画，页面这一层全是透明的，所以底可以一直淡到没有，字不跟着变淡。背景 100% 时页面也垫实。
  const sheet = new CSSStyleSheet();
  sheet.replaceSync(`
    #reader>.reader-bar{position:absolute!important;grid-area:auto!important;left:0;right:0;z-index:2;
      background:var(--bg);opacity:0;pointer-events:none;transition:opacity .14s}
    #reader>.reader-bar:first-child{top:0}
    #reader>.pager{bottom:0}
    html[data-reading-tools] #reader>.reader-bar,#reader>.reader-bar:has(:focus-visible){opacity:1;pointer-events:auto}
    html,body,.reading-surface,#reading-app,#library,#reader,#viewport,#text,#record,#record .record-page{background:transparent!important}
    html[data-reading-solid] .reading-surface{background:var(--bg)!important}
    #reader::before{display:none!important}
    html,#viewport,#record-view{scrollbar-width:none!important}
    .tutor-body{scrollbar-width:thin;scrollbar-color:#80808066 transparent}
    /* 本人选了字色就按选的。描边很淡，只在底不是实的时候有，深浅花壁纸上都认得出字。 */
    html[data-reading-ink] :is(#library,#viewport,#record-view){--ink:var(--reading-ink);--muted:var(--reading-ink);--seal:var(--reading-ink);color:var(--reading-ink)}
    html[data-reading-clear] :is(#library main,#text,#record-view){text-shadow:0 0 2px var(--reading-halo,transparent),0 0 2px var(--reading-halo,transparent)}
    html[data-reading-clear] :is(#library,#text,#record-view) :is(button:not(.open),input,.jacket){text-shadow:none}
    /* 章节号的小色块也是底板，标题的浅色在壁纸上看不清。 */
    html[data-reading-clear] #text :is(h1,h2,h3,h1 *,h2 *,h3 *){background:none!important;border-color:transparent!important;box-shadow:none!important;color:var(--ink)!important}
    /* 只有两三行高时，上下不再给工具栏留地方，工具都在小窗自己的顶条上。 */
    html[data-reading-low] #reader#reader :is(#viewport,#text){--top:6px;--foot:6px}
    html[data-reading-low] #reader>.reader-bar:not(:has(:focus-visible)){display:none}
    /* 指针移开后整页字隐去，位置不动。 */
    body{transition:opacity .16s}
    html[data-reading-away] body{opacity:0!important}
    /* 收起时直接换好样子，再打开不留上次的残影。 */
    html[data-reading-still] :is(body,#reader>.reader-bar){transition:none!important}
    #current{visibility:hidden!important}
    #busy-label{display:none!important}
    #text:not(.pdf)>.kicker{display:none!important}
    html:not([data-reading-settled]) #library{visibility:hidden!important}
    html:not([data-reading-settled]) body::before{content:"正在打开…";position:fixed;inset:0;display:grid;place-items:center;
      color:var(--muted,#676e65);font-size:14px;pointer-events:none}
    @media(prefers-reduced-motion:reduce){#reader>.reader-bar,body{transition:none}}
  `);
  document.adoptedStyleSheets.push(sheet);

  addEventListener('keydown', e => keyed(e), true);

  // Esc 一下就把整个小窗收起，书童、目录开着也一样。它们留在原处，再打开时还在。
  // 输入法正在选字时，Esc 归输入法。
  addEventListener('keydown', e => {
    if (!e.isTrusted || e.isComposing || e.keyCode === 229) return;
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopImmediatePropagation();
      if (!e.repeat) post('reading:hide');
    } else zoomKeys(e);
  }, true);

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
    // 小窗已经收着就不用等，不然马上重开时工具还亮着。
    if (on !== shown) {
      if (on || document.hidden) { clearTimeout(leaving); apply(); } else leaving ||= setTimeout(apply, 450);
    }
  }
  // 窗口够宽时，网站把按钮竖着排在正文右边。指针走到那一列也算靠边，工具已经出来时，从上边往下走到按钮的一路都算。
  const atColumn = e => {
    const box = document.querySelector('#reader[data-rail] .controls')?.getBoundingClientRect();
    if (!box?.width) return false;
    return shown ? e.clientX > box.left - 24 : e.clientX >= box.left && e.clientX <= box.right && e.clientY >= box.top && e.clientY <= box.bottom;
  };
  const atEdge = e => {
    if (root().hasAttribute('data-reading-low')) return false;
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

  // 指针移开约一秒，字就隐去；移回来马上出现。小窗知道指针在不在它身上，网页自己先看到指针时不用等它说。
  // 指针在外面时按了键，字出来并一直留着，到指针再进出一次，或键盘交给别的窗口为止。指针真的从小窗里移走，就不管刚才有没有在用键盘。
  // 刚用快捷键打开、开着面板或小书童、按着鼠标拖选、正在打字或选字时都不隐去。
  let fade = false, near = false, kept = false, fresh = true, pressed = false, hold = false, going = 0, tabbed = -1e4, woke = '';
  const writing = () => document.activeElement?.matches?.('textarea,[contenteditable=true],input:not([type=range],[type=checkbox],[type=radio],[type=button])');
  const staying = () => !root().hasAttribute('data-reading-settled') || layered() || typed() || writing() || drawn($('busy')) || !getSelection().isCollapsed;
  const blank = () => root().hasAttribute('data-reading-away');
  const away = on => { if (blank() !== on) { root().toggleAttribute('data-reading-away', on); post('reading:away:' + (on ? 1 : 0)); } };
  function rest(ms = 1000) {
    clearTimeout(going);
    if (near || kept || fresh || pressed || hold || !fade) return away(false);
    // 小窗收着时不用查，再打开时接着来。
    if (document.hidden) return;
    // 留着的原因没了以后，再过这么久才隐去。
    going = setTimeout(() => staying() ? rest(700) : away(true), ms);
  }
  function here(on) {
    if (!on && !near) return;
    near = on;
    kept = fresh = false;
    rest();
  }
  function keep() { if (!near) kept = true; rest(); }
  // 字隐去时按的第一下只把字叫出来，不翻页也不按到看不见的钮。按住不放和松开都算这一下。Tab 只挪焦点，照常走。
  function keyed(e) {
    if (!e.isTrusted || ['Escape', 'Control', 'Alt', 'AltGraph', 'Shift', 'Meta', 'CapsLock'].includes(e.key)) return;
    if (e.key === 'Tab') tabbed = e.timeStamp;
    if (e.repeat && woke && woke === e.code || blank() && e.key !== 'Tab' && !(e.altKey && e.key === 'F4')) {
      e.preventDefault();
      e.stopImmediatePropagation();
      woke = e.code;
    } else woke = '';
    keep();
  }
  blocked = e => { if (e.type === 'keydown') keyed(e); };
  addEventListener('pointermove', e => {
    if (!e.isTrusted || e.pointerType === 'touch' || e.buttons && !near) return;
    // 指针很快掠过时，小窗可能还没看见它进来，告诉一声，它才会接着看有没有出去。
    if (!near) post('reading:near');
    here(true);
  }, {capture: true, passive: true});
  addEventListener('pointerdown', () => { pressed = true; rest(); }, {capture: true, passive: true});
  for (const type of ['pointerup', 'pointercancel']) addEventListener(type, () => { pressed = false; rest(); }, {capture: true, passive: true});
  addEventListener('keyup', e => {
    if (!woke || e.code !== woke) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    woke = '';
  }, true);
  addEventListener('blur', e => {
    pressed = false;
    woke = '';
    // 用 Tab 走到小窗自己的顶条上，网页也会失焦，但键盘还在小窗里。真的离开小窗时由程序来说。
    if (e.timeStamp - tabbed > 500) kept = fresh = false;
    rest();
  });
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) {
      near = kept = pressed = edge = strip = keys = false;
      // 键盘还停在工具上的话，再打开时浏览器会把焦点还给它，工具会跟着亮一下。先放回正文。
      const tool = document.activeElement?.closest?.('#reader>.reader-bar') && document.activeElement;
      if (tool) { tool.blur(); $('viewport')?.focus({preventScroll: true}); }
      root().setAttribute('data-reading-still', '');
      tools();
    } else requestAnimationFrame(() => requestAnimationFrame(() => root().removeAttribute('data-reading-still')));
    rest();
  });

  // 字色和描边。没选字色时用纸自己的字色，描边用纸色。
  function look({clear, ink, halo}) {
    const style = root().style;
    root().toggleAttribute('data-reading-clear', clear === true);
    root().toggleAttribute('data-reading-solid', clear !== true);
    root().toggleAttribute('data-reading-ink', !!ink);
    if (ink) style.setProperty('--reading-ink', ink); else style.removeProperty('--reading-ink');
    style.setProperty('--reading-halo', halo);
  }
  const low = () => root().toggleAttribute('data-reading-low', innerHeight < 260);
  addEventListener('resize', low);
  chrome.webview.addEventListener('message', ({data}) => {
    if (data?.kind === 'reading-strip') { strip = data.on === true; tools(); }
    if (data?.kind === 'reading-rest') { edge = strip = false; tools(); }
    if (data?.kind === 'reading-near') here(data.on === true);
    if (data?.kind === 'reading-hold') { hold = data.on === true; rest(); }
    if (data?.kind === 'reading-fade') { fade = data.on === true; rest(); }
    if (data?.kind === 'reading-show') { fresh = true; rest(); }
    if (data?.kind === 'reading-key') keep();
    if (data?.kind === 'reading-left') { kept = fresh = false; tabbed = -1e4; rest(); }
    if (data?.kind === 'reading-look') look(data);
    if (data?.kind === 'reading-open') void openBook(typeof data.title === 'string' ? data.title : '').finally(() => root().setAttribute('data-reading-settled', ''));
  });

  document.addEventListener('DOMContentLoaded', () => {
    low();
    watchPaper(() => colorOf('var(--bg)'));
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
