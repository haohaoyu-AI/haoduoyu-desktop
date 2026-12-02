export const parityTransforms = [
  ['controller.mjs', 'function mainContent() {',
    'import {desktopNoteSuggestionSetting} from "./local/note-suggestions.mjs";\nfunction mainContent() {'],
  ['controller.mjs', `'<div id="offline-settings-entry"></div></section>' : "");`,
    `'<div id="offline-settings-entry"></div></section>' + desktopNoteSuggestionSetting() : "");`],
  ['pages/note-suggest.mjs', 'let repaint = () => {};',
    'import {desktopNoteSuggestionsEnabled} from "../local/note-suggestions.mjs";\nlet repaint = () => {};'],
  ['pages/note-suggest.mjs', '  if (!item?.id || [...text].length < 4 ||',
    '  if (!desktopNoteSuggestionsEnabled() || !item?.id || [...text].length < 4 ||'],
  ['pages/ideas.mjs', 'async function condense(id, text) {',
    'import {desktopNoteSuggestionsEnabled} from "../local/note-suggestions.mjs";\nasync function condense(id, text) {'],
  ['pages/ideas.mjs',
    '  const start = form()?.querySelector("#idea-todo-text")?.value;\n  let note = "";',
    '  const activeForm = form();\n' +
    '  const start = activeForm?.querySelector("#idea-todo-text")?.value;\n' +
    '  const suggestion = activeForm?.querySelector(".idea-todo-ai");\n' +
    '  if (!activeForm || !desktopNoteSuggestionsEnabled()) { if (suggestion) suggestion.hidden = true; return; }\n' +
    '  if (suggestion) suggestion.textContent = "正在获取网站 AI 待办建议…";\n  let note = "";'],
  ['pages/ideas.mjs', '    if (data?.needs_model && data.todo) {',
    '    if (form() !== activeForm) return;\n    if (data?.needs_model && data.todo) {'],
  ['pages/ideas.mjs', '  const status = form()?.querySelector(".idea-todo-ai");',
    '  const status = form() === activeForm ? suggestion : null;'],
  ['pages/ideas.mjs', 'AI 精简过了，可以直接改。', '网站 AI 给了一项待办建议，可以修改。'],
  ['diary-title-controller.mjs',
    "import {apiNetwork} from './core/api.mjs';",
    "import {apiNetwork} from './core/api.mjs';\nimport {localEditorPaintValue} from './local/lifecycle.mjs';\n" +
    "import {restoreDiaryTitleDraft,retainDiaryTitleDraft,diaryTitleDraftForSave,installDiaryTitleDraftCapture} from './local/diary-title-draft.mjs';"],
  ['diary-title-controller.mjs', "method:'PUT',body:p.attempt,suppressAuthRedirect:true",
    "method:'PUT',body:p.attempt,suppressAuthRedirect:true,localDraftSnapshot:diaryTitleDraftForSave(day,p.attempt.title)"],
  ['diary-title-controller.mjs', '    if(field.value!==value.draft)field.value=value.draft;',
    '    field.dataset.date=date();\n    const proposed=localEditorPaintValue(field,value.draft);\n    if(field.value!==proposed)field.value=proposed;'],
  ['diary-title-controller.mjs', '    p.base=value.title;p.version=value.version;p.loaded=true;\n    if(!changed)p.draft=p.base;',
    '    const retained=p.loaded?undefined:restoreDiaryTitleDraft(value.date);\n' +
    '    p.base=value.title;p.version=value.version;p.loaded=true;\n    if(!changed)p.draft=retained??p.base;'],
  ['diary-title-controller.mjs', '    p.draft=value;',
    '    p.draft=value;\n    void retainDiaryTitleDraft(date(),value);'],
  ['diary-title-controller.mjs', '  const session={date,page,owner:()=>owner,visible,isGuest,paint,active,get,adopt,request,uuid};',
    '  installDiaryTitleDraftCapture({identity,date,visible,root,page});\n' +
    '  const session={date,page,owner:()=>owner,visible,isGuest,paint,active,get,adopt,request,uuid};'],
  ['daily-notes-controller.mjs', "find.setAttribute('aria-label', '让 AI 找以前该贴「' + name + '」的碎碎念')",
    "find.setAttribute('aria-label', '在本机找包含「' + name + '」的旧碎碎念')"],
  ['daily-notes-controller.mjs', '  if ((item.labels || []).includes(label)) return true;\n  if (!store.relabelDraft(row.id,',
    '  if ((item.labels || []).includes(label)) return true;\n' +
    '  if (item.dirty || item.pending || item.version !== row.version || item.serverText !== row.text) return false;\n' +
    '  if (!store.relabelDraft(row.id,'],
  ['pages/label-backfill.mjs',
    'reading: `AI 在翻以前的碎碎念，看哪些该贴「${reading.label}」…`',
    'reading: `正在本机查找包含「${reading.label}」的碎碎念…`'],
  ['pages/label-backfill.mjs',
    'empty: `最近半年的碎碎念里，没找到明显该贴「${reading.label}」的。`',
    'empty: `最近半年的本机碎碎念里，没找到包含「${reading.label}」且未贴该标签的记录。`'],
  ['pages/label-backfill.mjs',
    '`这 ${reading.items.length} 条可能该贴「${reading.label}」，勾掉不要的再贴：`',
    '`在本机找到 ${reading.items.length} 条包含「${reading.label}」的碎碎念，勾掉不要的再贴：`'],
];
