// Keep an in-memory copy across a renderer stall. Persist it only when the user chooses Save.
export function trackDesktopEdits(win, doc, bridge) {
  const edits = new Map(), baseline = new WeakMap();
  let last = '[]';
  function trackable(field) {
    return field?.matches?.('textarea,[contenteditable=true],input:not([type]),input:is([type=text],[type=url],[type=number],[type=date],[type=time])') &&
      !field.readOnly && !field.disabled && !field.closest('[data-review-trend],[data-review-filter],#desktop-command-list') &&
      !field.matches('#notes-date,#notes-month-input,#notes-history-month,#todo-date,#todo-calendar-month-input,#reminder-date,#desktop-command-query,[data-review-search],[data-ai-report-date],[autocomplete*=password],[autocomplete=one-time-code]');
  }
  const value = field => String(field.value ?? field.textContent ?? '');
  function snapshot() {
    const items = [];
    for (const [field, edit] of edits) {
      if (!field.isConnected || value(field) !== edit.text) {
        edits.delete(field);
        baseline.delete(field);
        continue;
      }
      const journaled = ['todo-text','todo-future-text','notes-editor','diary-title-input','memo-title','memo-body'].includes(field.id) ||
        Boolean(field.dataset?.noteEntryEditor);
      items.push({label:edit.label, text:edit.text, page:edit.page, journaled});
    }
    return items;
  }
  function publish() {
    const items = snapshot(), current = JSON.stringify(items);
    if (current === last) return;
    last = current;
    bridge?.postMessage(['app-edit-state', items]);
  }
  function watch(document) {
    const remember = ({target}) => {
      if (trackable(target) && !edits.has(target)) baseline.set(target, value(target));
    };
    document.addEventListener('focusin', remember, true);
    document.addEventListener('beforeinput', remember, true);
    document.addEventListener('input', ({target}) => {
      if (!trackable(target)) return;
      const text = value(target);
      if (text === (baseline.get(target) ?? target.defaultValue ?? '')) edits.delete(target);
      else edits.set(target, {text, label:target.getAttribute('aria-label') || target.placeholder || target.name || target.id || '编辑内容',
        page:document.querySelector('#page-header h1')?.textContent || document.title || '工作台'});
      publish();
    }, true);
    // Successful forms clear or replace their controls after the local transaction completes.
    new win.MutationObserver(publish).observe(document, {childList:true, subtree:true});
    document.addEventListener('focusout', () => win.setTimeout(publish, 0), true);
  }
  // Capture the exact edit before starting a transaction. A later edit, even one with the same
  // text, must survive the completion of an earlier save.
  function captureCommit(path, {method, body} = {}) {
    if (!body || !['POST','PUT','PATCH'].includes(method)) return;
    const submitted = [];
    for (const [field, edit] of edits) {
      const noteId = field.dataset?.noteEntryEditor;
      const day = field.form?.dataset?.date || field.dataset?.date;
      const note = noteId && path === '/note-entries/' + noteId && method === 'PUT';
      const todo = field.id === 'todo-text' && path === '/todos' && body.date === day;
      const future = field.id === 'todo-future-text' && path === '/unscheduled-todos';
      const title = field.id === 'diary-title-input' && path === '/diary-titles/' + day;
      if ((note || todo || future || title) && (title ? body.title : body.text) === edit.text) submitted.push([field, edit]);
    }
    return () => {
      for (const [field, edit] of submitted) if (edits.get(field) === edit) {
        edits.delete(field);
        baseline.set(field, edit.text);
      }
      publish();
    };
  }
  watch(doc);
  win.documentPictureInPicture?.addEventListener('enter', e => watch(e.window.document));
  const state = Object.freeze({snapshot, captureCommit, changed:field => edits.has(field) && edits.get(field).text === value(field)});
  win.haoduoyuDesktopClose = state;
  return state;
}
