import fs from 'node:fs/promises';
import path from 'node:path';
import crypto from 'node:crypto';
import {voiceTransforms} from './voice-transforms.mjs';
import {parityTransforms} from './november-parity-transforms.mjs';
import {draftTransforms} from './draft-transforms.mjs';
import {recoveryDiscardTransforms} from './recovery-discard-transforms.mjs';
import {websiteReadOnlyTransforms} from './website-readonly-transforms.mjs';
import {fileURLToPath,pathToFileURL} from 'node:url';
const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const src = path.join(root,'frontend');
const {sourceCommit, originalShell} = JSON.parse(await fs.readFile(path.join(src,'source-provenance.json'),'utf8'));
const args = process.argv.slice(2);
const stickyRefresh = args[0] === '--desktop-sticky-refresh';
if (args.length && (!stickyRefresh || args.length !== 2 || !path.isAbsolute(args[1])))
  throw new Error('Use --desktop-sticky-refresh with a fresh absolute output directory.');
let outputRoot = path.join(root, 'build');
if (stickyRefresh) {
  const target = path.resolve(await fs.realpath(path.dirname(args[1])), path.basename(args[1]));
  const fromRepo = path.relative(await fs.realpath(path.join(root, '..')), target);
  if (!path.isAbsolute(fromRepo) && !fromRepo.startsWith('..' + path.sep))
    throw new Error('Build the sticky refresh candidate outside the source repository.');
  await fs.mkdir(target);
  outputRoot = target;
}
const output = path.join(outputRoot,'site');
// Resolve the pinned project dependency, or an explicitly supplied existing install.
// This script never installs a dependency or silently chooses a different version.
const esbuildModule = process.env.ESBUILD_MODULE ? pathToFileURL(process.env.ESBUILD_MODULE).href : 'esbuild';
const {build, version} = await import(esbuildModule);
if (version !== '0.28.2') throw new Error('The verified interface build requires esbuild 0.28.2');
await fs.mkdir(output,{recursive:true});
const files = ['index.html','favicon.svg','manifest.webmanifest','tokens.css','style.css','memos.css','glass.css','workbench.css','mobile.css','sw-update.css','offline.css','review.css'];
const hashes = {};
for (const file of files) {
  const bytes = await fs.readFile(path.join(src,'public',file));
  await fs.writeFile(path.join(output,file),bytes);
  hashes[file] = crypto.createHash('sha256').update(bytes).digest('hex');
}
const overrides = {
  'core/api.mjs':'local/client.mjs',
  'offline/runtime.mjs':'local/runtime.mjs'
};
const transforms = [
  ...voiceTransforms,
  ...parityTransforms,
  ...draftTransforms,
  ...recoveryDiscardTransforms,
  // Both standalone hosts currently block downloads. Report that before creating a Blob;
  // never present a download attempt as a saved backup or clear retained drafts.
  ['daily-notes-controller.mjs', "import {api, apiNetwork} from './core/api.mjs';", "import {api, apiNetwork} from './core/api.mjs';\nimport {toast} from './ui/toast.mjs';"],
  ['daily-notes-controller.mjs', 'async function exportDraftArchive() {', 'async function exportDraftArchive() {\n  return toast("当前版本暂不支持文件导出，草稿仍保留。",true);'],
  ['daily-notes-controller.mjs', 'function exportLegacyDraft(item, category) {', 'function exportLegacyDraft(item, category) {\n  return toast("当前版本暂不支持文件导出，草稿仍保留。",true);'],
  // The website's help text no longer says the move needs a network, so no wording patch is needed here.
  ['controller.mjs', '后台会自动同步；如有冲突，可在这里查看和处理。', '内容只保存在本机，不会上传网站。'],
  ['offline/ui.mjs', "const title = textNode(document, 'h2', '同步状态');", "const title = textNode(document, 'h2', '本机保存状态');"],
  ['offline/ui.mjs', "details.append(textNode(document, 'h3', '待提交队列'));", "details.append(textNode(document, 'p', '这是独立本机版本，没有线上同步或上传。'));"],
  ['pages/ideas.mjs',
    '  let todo = null;\n  try {\n    todo = date === "future"',
    '  let todo = null;\n  try {\n    const attempt = JSON.stringify([text,date]);\n    if (form.dataset.localAttempt !== attempt) {\n      form.dataset.localAttempt = attempt;\n      form.dataset.localTodoId = crypto.randomUUID();\n    }\n    const todoId = form.dataset.localTodoId;\n    if (form.dataset.mode !== "note") {\n      const linked = await api(`/ideas/${encodeURIComponent(id)}/convert`, {method:"POST", body:{todo_id:todoId,text,date}});\n      const index = view.items.findIndex(row => row.id === id);\n      if (index >= 0) view.items[index] = linked;\n      closeModal(); paint();\n      toast(date === "future" ? "已加到未来待办" : `已加到${smartDayLabel(date,bjtDate())}的待办`);\n      return;\n    }\n    todo = date === "future"'],
  ['pages/ideas.mjs',
    'body: { id: crypto.randomUUID(), text }',
    'body: { id: todoId, text }'],
  ['pages/ideas.mjs',
    'body: { id: crypto.randomUUID(), date, text }',
    'body: { id: todoId, date, text }'],
  ['pages/ideas.mjs', 'import { settleQueuedTodo } from "./todo-actions.mjs";\n', ''],
  ['pages/ideas.mjs',
    '    if (form.dataset.mode === "note") {\n      closeModal();\n      toast(date === "future" ? "已转成未来待办" : `已加到${smartDayLabel(date, bjtDate())}的待办`);\n      return;\n    }\n    // A new 待办 may first wait in the offline queue; link it once the server has it.\n    await settleQueuedTodo(date === "future" ? "unscheduled_todo" : "todo", todo.id);\n    let linked = null;\n    for (let attempt = 0; !linked; attempt++) {\n      try { linked = await api(`/ideas/${encodeURIComponent(id)}/todos`, { method: "POST", body: { todo_id: todo.id } }); }\n      catch (error) { if (error?.status !== 404 || attempt >= 5) throw error; await new Promise(done => setTimeout(done, 800)); }\n    }\n    const index = view.items.findIndex(row => row.id === id);\n    if (index >= 0) view.items[index] = linked;\n    closeModal(); paint();\n    toast(date === "future" ? "已转成未来待办" : `已加到${smartDayLabel(date, bjtDate())}的待办`);',
    '    closeModal();\n    toast(date === "future" ? "已转成未来待办" : `已加到${smartDayLabel(date, bjtDate())}的待办`);'],
  ['pages/unscheduled-todos.mjs',
    `    // The create may wait in the offline queue, so the period and 完成 steps retry like addMeta does.
    const made=await api('/unscheduled-todos',{method:'POST',body:{id:crypto.randomUUID(),text:group.text}});
    if(v.owner!==key||owner()!==key)return;
    v.items=[...v.items.filter(x=>x.id!==made.id),{...made,completed:true,period:group.current}];
    await addMeta(made.id,{period:group.current},key);
    const pause=ms=>new Promise(resolve=>setTimeout(resolve,ms));
    for(let attempt=0;;attempt++) {
      const latest=await api('/unscheduled-todos/'+encodeURIComponent(made.id));
      try {const row=await api('/unscheduled-todos/'+encodeURIComponent(made.id),{method:'PATCH',body:{completed:true,version:latest.version}});
        if(v.owner===key&&owner()===key)v.items=v.items.map(x=>x.id===row.id?row:x);break;}
      catch(error){if(attempt>=5||!transient(error))throw error;await pause(500*(attempt+1));}
    }
    const todo=await api('/todos',{method:'POST',body:{id:crypto.randomUUID(),date:today,text:group.text}});
    await api('/todos/'+encodeURIComponent(todo.id),{method:'PATCH',body:{completed:true,version:todo.version}});`,
    `    const requestKey=JSON.stringify([key,id,today]);
    if(v.extraRequest?.key!==requestKey)v.extraRequest={key:requestKey,body:{date:today,extra_id:crypto.randomUUID(),todo_id:crypto.randomUUID()}};
    const {extra}=await api('/unscheduled-todos/'+encodeURIComponent(id)+'/extra',{method:'POST',body:v.extraRequest.body});
    if(v.owner!==key||owner()!==key)return;
    v.extraRequest=null;
    v.items=[...v.items.filter(x=>x.id!==extra.id),extra];
    bridge?.refreshToday();`],
];
if (stickyRefresh) transforms.push(
  ['pages/ideas.mjs','api("/ideas", { context })','api("/ideas", { context, websiteListing: true })'],
  ['pages/ideas.mjs','const work = item.category === "work";',
    'if(view.readOnly && !item.category)return `<a role="menuitem" href="/?page=notes&date=${e(item.date)}" data-nav="notes" data-notes-date="${e(item.date)}">查看当日碎碎念</a>`;\n  const work = item.category === "work";'],
  ['pages/ideas.mjs','const marks = linked ?', 'const marks = view.readOnly || linked ?'],
  ['pages/ideas.mjs','if (!item || marking.has(id)', 'if (view.readOnly || !item || marking.has(id)'],
  ['pages/ideas.mjs','>重新读取</button>','>重试</button>'],
  ['pages/ideas.mjs','form.dataset.localTodoId = crypto.randomUUID();','form.dataset.localTodoId = form.dataset.mode === "note" ? crypto.randomUUID() : await ideaTodoId(id,text,date);'],
  ['pages/ideas.mjs','export async function submitIdeaTodo','import {ideaTodoId} from "../local/idea-transfer.mjs";\nexport async function submitIdeaTodo'],
  ['local/main.mjs', 'startOfflineUI();', "installDesktopWorkspace();\nstartOfflineUI();"],
  ['local/main.mjs', "import {registerEvents}", "import {installDesktopWorkspace} from './desktop-workspace.mjs';\nimport {registerEvents}"],
  ['ai-reports-controller.mjs', "import {runtime,state} from './core/state.mjs';",
    "import {runtime,state} from './core/state.mjs';\nimport {websiteReviewReader} from './local/website-review-cache.mjs';"],
  ['ai-reports-controller.mjs', 'async function readAllReviewReports(current) {\n  const items = [];',
    "async function readAllReviewReports(current) {\n  const cached = await websiteReviewReader('V字');\n  const read = cached ?? api;\n  const items = [];"],
  ['ai-reports-controller.mjs', "const data = await api('/review/reports?offset=' + offset);",
    "const data = await read('/review/reports?offset=' + offset);"],
  ['ai-reports-controller.mjs', '  weeklyRead = {session, loaded:false};',
    '  const request = {session, loaded:false};\n  weeklyRead = request;'],
  ['ai-reports-controller.mjs', 'if (!reports || !current()) return;',
    'if (!reports || !current() || weeklyRead !== request) return;'],
  ['ai-reports-controller.mjs', "    weeklyRead = null;\n    if (current()) document.querySelector",
    "    if (weeklyRead !== request) return;\n    weeklyRead = null;\n    if (current()) document.querySelector"],
  ['ai-reports-controller.mjs', '  registered = true;',
    "  registered = true;\n  window.addEventListener('haoduoyu:website-read-refreshed', () => {\n    weeklyRead = null;\n    const page = document.querySelector('#ai-reports');\n    if (state.page === 'ai-reports' && page && !page.contains(document.activeElement) &&\n        !document.querySelector('#overlay > *')) void loadAiReports();\n  });"],
  ['controller.mjs', "' + desktopNoteSuggestionSetting() : ", "' : "],
  ['controller.mjs', '内容只保存在本机，不会上传网站。', '后台会自动同步；如有冲突，可在这里查看和处理。'],
  ['offline/ui.mjs', "'h2', '本机保存状态'", "'h2', '同步状态'"],
  ['offline/ui.mjs', "details.append(textNode(document, 'p', '这是独立本机版本，没有线上同步或上传。'));",
    `details.append(textNode(document, 'h3', '待提交队列'));
    if (state.conflicts) {
      const open = textNode(document, 'button', '查看待处理冲突', 'btn secondary');
      open.type = 'button'; open.onclick = () => window.dispatchEvent(new Event('haoduoyu:open-desktop-conflicts'));
      details.append(open);
    }`],
  ['offline/ui.mjs', 'panel.replaceChildren(title, details, queueRows(document, queue, runtime, refreshQueue, requests));',
    'panel.replaceChildren(title, details); if (queue.operations.length || !queue.desktopConflicts) panel.append(queueRows(document, queue, runtime, refreshQueue, requests));'],
  ['review-controller.mjs', "import {currentPrompts} from './core/review-rule-scopes.mjs';",
    "import {currentPrompts} from './core/review-rule-scopes.mjs';\nimport {websiteReviewReader} from './local/website-review-cache.mjs';"],
  ['review-controller.mjs', 'const result = await readContentReviewDataWithRetry(read,requested.account,current);',
    'const cached = await websiteReviewReader(requested.account);\n    if (!current()) return;\n    const result = await readContentReviewDataWithRetry(cached ?? read,requested.account,current);'],
  ['review-controller.mjs', '  watchReviewAi(() => { if (root() && !vm.loading) paintContentReviewPage(); });',
    "  window.addEventListener('haoduoyu:website-read-refreshed', () => {\n    if (root() && !vm.loading && !vm.article && !root().contains(document.activeElement)) void loadContentReview(pageContext);\n  });\n  watchReviewAi(() => { if (root() && !vm.loading) paintContentReviewPage(); });"],
  // 「今日打分」 stays usable offline: a score given without a connection is kept on this computer and
  // sent when the website answers again. Say so instead of 「已保存」, and re-read once it was sent.
  ['daily-notes-controller.mjs',
    "scoreRecord = {date, score:saved.score, version:saved.version, status:'已保存', saveId:'', pending:null, canEdit:saved.can_edit !== false};",
    "scoreRecord = {date, score:saved.score, version:saved.version, status:saved.queued ? '已记在本机，联网后自动上传' : '已保存', saveId:'', pending:null, canEdit:saved.can_edit !== false};"],
  ['daily-notes-controller.mjs',
    "scoreRecord = {date, score:data.score ?? null, version:data.version || 0, status:'', saveId:'', pending:null, canEdit:data.can_edit !== false};",
    "scoreRecord = {date, score:data.score ?? null, version:data.version || 0, status:data.pending ? '已记在本机，联网后自动上传' : '', saveId:'', pending:null, canEdit:data.can_edit !== false};"],
  ['daily-notes-controller.mjs', 'function registerDailyNotesEvents() {',
    `function registerDailyNotesEvents() {
  if (!notesEventsRegistered) window.addEventListener('haoduoyu:daily-score-refresh', () => {
    if (!notesVisible() || notesRefreshPaused || scoreRecord.pending != null) return;
    scoreTrendMonths = new Set();
    void readDailyScore(dailyNotesRouteDate());
  });`],
  ['daily-notes-controller.mjs', 'notesEventsRegistered = true; registerNotesInputEvents();',
    `notesEventsRegistered = true; registerNotesInputEvents();
    window.addEventListener('haoduoyu:native-note-committed',()=>{
      if(notesVisible() && !notesRefreshPaused)void readMixedNotes(dailyNotesRouteDate());
    });`],
  ['local/main.mjs', "import {inputTodo} from '../pages/todos.mjs';",
    "import {inputTodo, refreshTodosForNative} from '../pages/todos.mjs';\nimport {installStickyTodoRefresh} from './sticky-refresh.mjs';"],
  ['local/main.mjs', 'init();', 'installStickyTodoRefresh({window, document, refresh:refreshTodosForNative});\ninit();'],
  ['actions.mjs', '"todo-floating": openFloatingWorkbench,',
    '"todo-floating": () => window.chrome?.webview?.postMessage("haoduoyu-open-native-sticky"),'],
  ['pages/todos.mjs', 'typeof window.documentPictureInPicture?.requestWindow === "function"',
    'typeof window.chrome?.webview?.postMessage === "function"'],
  ['pages/todos.mjs', 'async function loadTodos(context) {',
    'async function loadTodos(context, canPaint = () => true) {\n  if (!canPaint()) return false;'],
  ['pages/todos.mjs', '    if (day.revision !== revision) return loadTodos(context);',
    '    if (!canPaint()) return false;\n    if (day.revision !== revision) return loadTodos(context, canPaint);'],
  ['pages/todos.mjs', '      day.loading = false;\n      paintTodos();\n      if (visible',
    '      day.loading = false;\n      if (canPaint()) paintTodos();\n      if (visible && canPaint()'],
  ['pages/todos.mjs', 'function refreshTodos() {',
    'export function refreshTodosForNative(canPaint) {\n  if (!todosVisible() || state.todoPanel === "future") return;\n  return loadTodos(undefined, canPaint);\n}\nfunction refreshTodos() {']
);
// Website future to-dos are shown read-only in the desktop workbench (local/website-readonly.mjs).
if (stickyRefresh) transforms.push(...websiteReadOnlyTransforms);
const adaptedFiles = new Set();
await build({absWorkingDir:path.dirname(root),entryPoints:[path.join(src,'web/local/main.mjs')],outfile:path.join(output,'app.js'),bundle:true,
  format:'esm',platform:'browser',target:'chrome91',minify:false,metafile:true,
  plugins:[{name:'standalone-local-data-only',setup(builder) {
    builder.onResolve({filter:/\.mjs$/}, args => {
      if (!args.importer) return;
      const absolute = path.resolve(args.resolveDir,args.path);
      for (const [original,replacement] of Object.entries(overrides))
        if (absolute === path.join(src,'web',original)) return {path:path.join(src,'web',replacement)};
    });
    builder.onLoad({filter:/\.mjs$/}, async args => {
      const relative = path.relative(path.join(src,'web'),args.path).replaceAll(path.sep,'/');
      const patches = transforms.filter(([file]) => file === relative);
      if (!patches.length) return;
      let contents = await fs.readFile(args.path,'utf8');
      for (const [file,before,after] of patches) {
        if (!contents.includes(before) || contents.indexOf(before) !== contents.lastIndexOf(before))
          throw new Error('Expected exactly one nonvisual adapter patch: '+file+' '+before);
        contents = contents.replace(before,after);
      }
      adaptedFiles.add(relative);
      return {contents,loader:'js'};
    });
  }}]
}).then(async result => {
  await fs.writeFile(path.join(outputRoot,'bundle-inputs.json'),JSON.stringify(result.metafile,null,2));
});
const bundle = await fs.readFile(path.join(output,'app.js'),'utf8');
// Module loads run concurrently. Record patches in their declared order so
// the same input produces the same embedded Windows asset manifest.
const applied = transforms.filter(([file]) => adaptedFiles.has(file))
  .map(([file,before,after]) => ({file,before,after}));
if (/\bfetch\s*\(|\bXMLHttpRequest\b|\bWebSocket\b|\bEventSource\b|\.register\(\s*["']\/sw/.test(bundle))
  throw new Error('Unexpected network transport in standalone bundle');
await fs.writeFile(path.join(outputRoot,'manifest.json'),JSON.stringify({build:stickyRefresh ? 'desktop-sticky-refresh-candidate' : 'standalone-original-interface',
  sourceBaseline:sourceCommit, originalShell,
  unchangedAssets:hashes, scriptSha256:crypto.createHash('sha256').update(bundle).digest('hex'),
  sourceAliases:overrides, nonvisualSemanticPatches:applied,networkTransportIncluded:false},null,2));
console.log('Built local-only original interface:',output);
