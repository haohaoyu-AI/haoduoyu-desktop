import {mkdir, readFile, realpath, writeFile} from 'node:fs/promises';
import {createRequire} from 'node:module';
import path from 'node:path';
import {fileURLToPath, pathToFileURL} from 'node:url';

const [destination, entry, page, ...extra] = process.argv.slice(2);
if (!destination || Boolean(entry) !== Boolean(page) || extra.length) {
  throw new Error('Usage: node build.mjs <new output outside repository> [<entry.mjs> <index.html>]');
}

const repo = await realpath(fileURLToPath(new URL('../../../../', import.meta.url)));
const requested = path.resolve(destination);
const output = path.join(await realpath(path.dirname(requested)), path.basename(requested));
const relative = path.relative(repo, output);
if (!relative || (!relative.startsWith('..' + path.sep) && relative !== '..' && !path.isAbsolute(relative))) {
  throw new Error('Use a separate workspace directory for the synthetic fixture.');
}

const requireLocal = createRequire(path.join(repo, 'local-ui', 'package.json'));
const {build, version} = await import(pathToFileURL(process.env.ESBUILD_MODULE || requireLocal.resolve('esbuild')).href);
if (version !== '0.28.2') throw new Error('The synthetic fixture requires the project-pinned esbuild 0.28.2.');
const result = await build({
  entryPoints: [entry ? path.resolve(entry) : fileURLToPath(new URL('./fixture.mjs', import.meta.url))],
  bundle: true, platform: 'browser', target: 'chrome131', format: 'iife', write: false,
});
const html = await readFile(page ? path.resolve(page) : new URL('./index.html', import.meta.url));
const css = await readFile(new URL('../fixtures/style.css', import.meta.url));
await mkdir(output);
for (const [name, bytes] of [['index.html', html], ['style.css', css], ['app.js', result.outputFiles[0].contents]]) {
  await writeFile(path.join(output, name), bytes, {flag: 'wx'});
}
console.log('Synthetic WebView2 test fixture: ' + output);
