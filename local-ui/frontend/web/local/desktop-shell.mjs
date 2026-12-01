import {trackDesktopEdits} from './desktop-close.mjs';
import {renderPage, navigate} from '../controller.mjs';
import {dailyNotesToday, setDailyNotesRouteDate} from '../core/daily-notes-state.mjs';
import {openModal} from '../ui/modal.mjs';
import {toast} from '../ui/toast.mjs';

const modules = ['todos', 'notes', 'ideas', 'ai-reports', 'review'];
const moduleNames = ['每日待办', '碎碎念', '想法池', 'AI 日报', '内容复盘'];
const shortcuts = [
  ...moduleNames.map((name, i) => ['Ctrl+' + (i + 1), name]),
  ['Ctrl+N', '新建待办'], ['Ctrl+Shift+N', '记碎碎念'], ['Ctrl+K', '命令面板'],
  ['Ctrl+Alt+Space / J / N', '全局快速记录（以 Windows 设置为准）'],
  ['F5 / Ctrl+R', '刷新数据'], ['Esc', '关闭弹层']
];
const editor = 'textarea,input:not([type=button]),[contenteditable=true]';
const activeTab = '[role=tab][aria-selected=true],.todo-page-tab[aria-current=page],.page-tabs .active,[aria-pressed=true][data-ai-daily-tab]';

export function showShortcutHelp() {
  openModal('快捷键帮助', '<dl>' + shortcuts.map(([key, label]) => '<dt><kbd>' + key + '</kbd></dt><dd>' + label + '</dd>').join('') + '</dl>');
}

function focusNewRecord(note) {
  if (note) setDailyNotesRouteDate(dailyNotesToday());
  navigate(note ? 'notes' : 'todos');
  const app = document.getElementById('app');
  const selector = note ? '#notes-active-entry textarea:not([readonly])' : '#todo-text';
  function focus() {
    const field = app.querySelector(selector);
    if (field && field.checkVisibility()) {
      field.focus();
      return document.activeElement === field;
    }
    if (note) app.querySelector('[data-notes-action=new]:not([hidden]):not(:disabled)')?.click();
    return false;
  }
  if (focus()) return;
  const observer = new MutationObserver(() => { if (focus()) observer.disconnect(); });
  observer.observe(app, {childList:true, subtree:true, attributes:true, attributeFilter:['hidden', 'disabled', 'readonly']});
  setTimeout(() => observer.disconnect(), 5000);
}

function animateNavigation(app) {
  let previous = '';
  const update = () => {
    const main = app.querySelector('#main');
    const page = app.querySelector('#site-nav .nav-item.active[data-nav]')?.dataset.nav;
    if (!main || !page) return;
    const current = [page, ...Array.from(main.querySelectorAll(activeTab), el => el.textContent)].join('|');
    if (current === previous) return;
    if (previous && !matchMedia('(prefers-reduced-motion: reduce)').matches) {
      main.getAnimations().filter(a => a.id === 'desktop-route').forEach(a => a.cancel());
      main.animate([{opacity:.82}, {opacity:1}], {duration:165, easing:'ease-out', id:'desktop-route'});
    }
    previous = current;
  };
  new MutationObserver(update).observe(app, {subtree:true, childList:true, attributes:true,
    attributeFilter:['aria-selected', 'aria-pressed', 'aria-current', 'class']});
}

export function installDesktopShell(bridge) {
  const edits = trackDesktopEdits(window, document, bridge);
  function mayReplacePage() {
    if (!edits.snapshot().length) return true;
    toast('当前页有未保存的输入，请先保存或撤销修改。');
    return false;
  }
  const overlay = () => document.querySelector('#overlay > *,dialog[open]');
  let refreshing = false;
  async function refresh() {
    if (refreshing || overlay() || !mayReplacePage()) return;
    bridge?.postMessage('app-refresh');
    refreshing = true;
    try {
      await renderPage();
      toast('已重新读取当前页面');
    } catch {
      toast('读取失败，本机内容已保留。', true);
    } finally {
      refreshing = false;
    }
  }
  document.addEventListener('keydown', event => {
    if (event.isComposing || event.keyCode === 229 || event.altKey || event.metaKey) return;
    const key = event.key.toLowerCase();
    if (key === 'f5' || event.ctrlKey && key === 'r') {
      event.preventDefault();
      void refresh();
      return;
    }
    if (event.ctrlKey && ['p', 'u', '+', '-', '=', '0'].includes(key)) {
      event.preventDefault();
      return;
    }
    if (!event.ctrlKey || overlay() || event.repeat) return;
    if (!event.shiftKey && /^[1-5]$/.test(key)) {
      event.preventDefault();
      if (mayReplacePage()) navigate(modules[Number(key) - 1]);
    } else if (key === 'n') {
      event.preventDefault();
      if (mayReplacePage()) focusNewRecord(event.shiftKey);
    }
  }, true);
  document.addEventListener('wheel', event => {
    if (event.ctrlKey) event.preventDefault();
  }, {passive:false, capture:true});
  document.addEventListener('dragstart', event => {
    if (!event.target.closest?.(editor)) event.preventDefault();
  });
  const clearPointer = () => document.documentElement.classList.add('desktop-pointer-out');
  document.addEventListener('pointermove', () => document.documentElement.classList.remove('desktop-pointer-out'), {passive:true});
  window.addEventListener('blur', clearPointer);
  animateNavigation(document.getElementById('app'));

  let lastStatus;
  bridge?.addEventListener('message', ({data}) => {
    if (data?.kind === 'app-pointer-left') clearPointer();
    if (data?.kind === 'app-zoom') {
      const select = document.getElementById('windows-zoom');
      if (select) select.value = data.value;
    }
    if (data?.kind !== 'desktop-sync-status' || data.text === lastStatus) return;
    const status = data.text ?? '';
    if (!status && lastStatus) toast('待办已同步');
    if (/失败|暂不可用|未能|暂未同步|同步已暂停/.test(status)) toast(status, true);
    lastStatus = status;
  });
}

export function appendZoom(host, bridge) {
  const label = document.createElement('label'), select = document.createElement('select');
  label.className = 'field';
  label.textContent = '内容缩放';
  select.id = 'windows-zoom';
  for (const n of [75, 85, 100, 110, 125, 150, 175, 200]) select.add(new Option(n + '%', n));
  select.value = '100';
  select.onchange = () => bridge?.postMessage('app-zoom:' + select.value);
  label.append(select);
  host.append(label);
  bridge?.postMessage('app-zoom:get');
}
