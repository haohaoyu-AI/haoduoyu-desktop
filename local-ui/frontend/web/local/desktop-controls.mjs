import {icon} from '../core/dom.mjs';

export function element(tag, cls, text) {
  const node = document.createElement(tag);
  if (cls) node.className = cls;
  if (text) node.textContent = text;
  return node;
}
export function glyph(name, size = 17) {
  const span = element('span', 'desk-glyph');
  span.innerHTML = icon(name, size);
  return span;
}
export function button(label, run, name, cls = 'desk-icon') {
  const node = element('button', cls);
  node.type = 'button';
  node.title = label;
  node.setAttribute('aria-label', label);
  node.append(name ? glyph(name) : document.createTextNode(label));
  node.onclick = run;
  return node;
}
export function setText(node, value) {
  if (node.textContent !== value) node.textContent = value;
}
export function shiftDay(date, days) {
  const day = new Date(date + 'T12:00:00Z');
  day.setUTCDate(day.getUTCDate() + days);
  return day.toISOString().slice(0, 10);
}
export function dayName(date) {
  const day = new Date(date + 'T12:00:00Z');
  return (day.getUTCMonth() + 1) + '月' + day.getUTCDate() + '日 周' + '日一二三四五六'[day.getUTCDay()];
}

// Both the toolbar and the per-row action use this keyboard-accessible picker.
export function chooseDay(anchor, date, select, max = '', label = '选择日期') {
  const popup = element('dialog', 'desk-calendar');
  popup.setAttribute('aria-label', label);
  document.body.append(popup);
  let month = date.slice(0, 7);
  function paint() {
    const first = new Date(month + '-01T12:00:00Z');
    const step = delta => {
      first.setUTCMonth(first.getUTCMonth() + delta);
      if(first.getUTCFullYear()<1 || first.getUTCFullYear()>9999)return;
      month = first.toISOString().slice(0, 7);
      paint();
      popup.querySelector(delta < 0 ? '.prev' : '.next').focus();
    };
    const head = element('div', 'desk-month-head');
    head.append(button('‹', () => step(-1), null, 'desk-icon prev'), element('strong', '', month.replace('-', ' / ')),
      button('›', () => step(1), null, 'desk-icon next'));
    head.firstChild.setAttribute('aria-label', '上个月'); head.lastChild.setAttribute('aria-label', '下个月');
    const grid = element('div', 'desk-days');
    for (const name of '一二三四五六日') grid.append(element('small', '', name));
    for (let n = 0; n < (first.getUTCDay()+6)%7; n++) grid.append(element('span'));
    const last = new Date(first); last.setUTCMonth(last.getUTCMonth()+1,0);
    for (let d = 1; d <= last.getUTCDate(); d++) {
      const iso = month + '-' + String(d).padStart(2,'0');
      const choice = button(String(d), () => {popup.close();select(iso);}, null, 'desk-day');
      choice.setAttribute('aria-label', iso); choice.setAttribute('aria-pressed', String(iso === date));
      choice.disabled = Boolean(max && iso > max);
      grid.append(choice);
    }
    popup.replaceChildren(head, grid);
  }
  paint(); popup.showModal();
  const box = anchor.getBoundingClientRect();
  popup.style.left = Math.max(8, Math.min(box.left, innerWidth-popup.offsetWidth-8)) + 'px';
  popup.style.top = Math.max(8, Math.min(box.bottom+6, innerHeight-popup.offsetHeight-8)) + 'px';
  popup.querySelector('[aria-pressed="true"]')?.focus();
  popup.onclick = e => {if (e.target === popup) {
    const r = popup.getBoundingClientRect();
    if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) popup.close();
  }};
  popup.onclose = () => {popup.remove(); if(anchor.isConnected) anchor.focus();};
}
