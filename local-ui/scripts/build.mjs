import fs from 'node:fs/promises';
import path from 'node:path';
import crypto from 'node:crypto';
import {draftTransforms} from './draft-transforms.mjs';
import {recoveryDiscardTransforms} from './recovery-discard-transforms.mjs';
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
];
if (stickyRefresh) transforms.push(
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
  ['controller.mjs', '内容只保存在本机，不会上传网站。',
    "' + (globalThis.__haoduoyuDesktopTodoSync === true ? '日期待办会在这台电脑和网站之间自动同步。' : '内容只保存在本机，不会上传网站。') + '"],
  ['offline/ui.mjs', "textNode(document, 'p', '这是独立本机版本，没有线上同步或上传。')",
    "textNode(document, 'p', globalThis.__haoduoyuDesktopTodoSync === true ? '日期待办在联网后自动同步。发生冲突时，工作台会提示，并保留两边的修改。' : '这是独立本机版本，没有线上同步或上传。')"],
  ['offline/ui.mjs', 'panel.replaceChildren(title, details, queueRows(document, queue, runtime, refreshQueue, requests));',
    'if (globalThis.__haoduoyuDesktopTodoSync === true) panel.replaceChildren(title, details);\n    else panel.replaceChildren(title, details, queueRows(document, queue, runtime, refreshQueue, requests));'],
  ['review-controller.mjs', "import {currentPrompts} from './core/review-rule-scopes.mjs';",
    "import {currentPrompts} from './core/review-rule-scopes.mjs';\nimport {websiteReviewReader} from './local/website-review-cache.mjs';"],
  ['review-controller.mjs', 'const result = await readContentReviewDataWithRetry(read,requested.account,current);',
    'const cached = await websiteReviewReader(requested.account);\n    if (!current()) return;\n    const result = await readContentReviewDataWithRetry(cached ?? read,requested.account,current);'],
  ['review-controller.mjs', '  watchReviewAi(() => { if (root() && !vm.loading) paintContentReviewPage(); });',
    "  window.addEventListener('haoduoyu:website-read-refreshed', () => {\n    if (root() && !vm.loading && !vm.article && !root().contains(document.activeElement)) void loadContentReview(pageContext);\n  });\n  watchReviewAi(() => { if (root() && !vm.loading) paintContentReviewPage(); });"],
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
