// A native commit only invalidates the view. The main window reads its own
// durable store through the existing todo loader.
export function installStickyTodoRefresh({window, document, refresh}) {
  let pending = false, scheduled = false, running = false;
  let composing = false, stopped = false;
  const composer = event => event.target?.id === 'todo-text';
  const ready = () => !composing && document.activeElement?.id !== 'todo-text' &&
    document.visibilityState !== 'hidden';

  function schedule() {
    if (!pending || scheduled || running || stopped || !ready()) return;
    scheduled = true;
    // Let focus and the final IME input event settle before reading or painting.
    window.setTimeout(async () => {
      scheduled = false;
      if (stopped || !pending || !ready()) return;
      pending = false;
      running = true;
      try { if (await refresh(ready) === false) pending = true; }
      catch { /* The ordinary todo loader reports read errors in the page. */ }
      finally {
        running = false;
        schedule();
      }
    }, 0);
  }
  function invalidate() { pending = true; schedule(); }
  function begin(event) { if (composer(event)) composing = true; }
  function end(event) { if (composer(event)) { composing = false; schedule(); } }
  function blur(event) {
    if (composer(event)) composing = false;
    // focusout can fire before activeElement changes.
    if (pending) window.setTimeout(schedule, 0);
  }
  window.addEventListener('haoduoyu:native-todo-committed', invalidate);
  document.addEventListener('compositionstart', begin, true);
  document.addEventListener('compositionend', end, true);
  document.addEventListener('focusout', blur, true);
  document.addEventListener('visibilitychange', schedule);
  return () => {
    stopped = true;
    window.removeEventListener('haoduoyu:native-todo-committed', invalidate);
    document.removeEventListener('compositionstart', begin, true);
    document.removeEventListener('compositionend', end, true);
    document.removeEventListener('focusout', blur, true);
    document.removeEventListener('visibilitychange', schedule);
  };
}
