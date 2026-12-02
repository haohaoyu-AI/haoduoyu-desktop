import {getOfflineRuntime} from './runtime.mjs';

const kind = 'diary-title';
const journal = () => getOfflineRuntime()?.composerDrafts;
const activeDraft = snapshot => snapshot?.writeId && !snapshot.writeId.startsWith('consumed:');

export function restoreDiaryTitleDraft(date) {
  const snapshot = journal()?.snapshot(kind, date);
  return activeDraft(snapshot) ? snapshot.text : undefined;
}

export function diaryTitleDraftForSave(date, title) {
  const snapshot = journal()?.snapshot(kind, date);
  return activeDraft(snapshot) && snapshot.text.trim() === title ? snapshot : undefined;
}

export function retainDiaryTitleDraft(date, value) {
  return journal().set(kind, date, value);
}

export function installDiaryTitleDraftCapture({identity, date, visible, root, page}, environment = globalThis) {
  const input = () => root()?.querySelector('#diary-title-input');
  environment.document.addEventListener('compositionstart', event => {
    if (event.target === input()) event.target.dataset.composing = 'true';
  });
  environment.document.addEventListener('compositionend', event => {
    if (event.target === input()) delete event.target.dataset.composing;
  });
  environment.window.addEventListener('haoduoyu:capture-current-editors', event => {
    const field = input();
    if (!field || !visible()) return;
    const detail = event.detail;
    const capture = detail.editors().find(editor => editor.field === field);
    if (!capture) return;
    const day = date(), who = identity(), state = page(day);
    if (!state.loaded) return;
    detail.stage({
      field, key:JSON.stringify([who, kind, day]),
      valid:() => identity() === who && date() === day && input() === field,
      apply:(snapshot, runtime) => {
        const composer = runtime.composerDrafts;
        if (snapshot.value !== state.base || activeDraft(composer.snapshot(kind, day))) {
          return composer.set(kind, day, snapshot.value);
        }
      },
    });
  });
}
