import {realpath, writeFile} from 'node:fs/promises';
import {basename, dirname, isAbsolute, relative, resolve, sep} from 'node:path';
import {fileURLToPath, pathToFileURL} from 'node:url';

const root = fileURLToPath(new URL('../', import.meta.url));
const output = process.argv[2];
const mode = process.argv[3];
if (!output || process.argv.length > 4 || mode !== undefined && mode !== '--readonly-sync' ||
    !isAbsolute(output) || !output.endsWith('.js')) {
  throw new Error('Pass one absolute .js output path outside the repository.');
}
const target = resolve(await realpath(dirname(output)), basename(output));
const repoRelative = relative(await realpath(resolve(root, '..')), target);
if (!isAbsolute(repoRelative) && !repoRelative.startsWith('..' + sep)) {
  throw new Error('Build the desktop import add-on outside the repository.');
}

const module = process.env.ESBUILD_MODULE ? pathToFileURL(process.env.ESBUILD_MODULE).href : 'esbuild';
const {build, version} = await import(module);
if (version !== '0.28.2') throw new Error('Desktop add-ons require pinned esbuild 0.28.2.');
const result = await build({
  absWorkingDir: root,
  entryPoints: [mode === '--readonly-sync' ? 'desktop-sync/readonly-window-entry.mjs' : 'import-planning/desktop-addon.mjs'],
  bundle: true,
  format: 'iife',
  platform: 'browser',
  target: 'chrome130',
  charset: 'utf8',
  legalComments: 'none',
  minify: true,
  write: false,
});
await writeFile(target, result.outputFiles[0].contents, {flag: 'wx'});
console.log(target);
