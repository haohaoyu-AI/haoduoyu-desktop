import assert from 'node:assert/strict';
import {execFile} from 'node:child_process';
import fs from 'node:fs/promises';
import path from 'node:path';
import crypto from 'node:crypto';
import {promisify} from 'node:util';
import {fileURLToPath,pathToFileURL} from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)),'..');
const frontend = path.join(root,'frontend');
const manifest = JSON.parse(await fs.readFile(path.join(frontend,'source-provenance.json'),'utf8'));
const assetNames = ['index.html','app.js','favicon.svg','manifest.webmanifest','tokens.css','style.css',
  'memos.css','glass.css','workbench.css','mobile.css','sw-update.css','offline.css','review.css','sw.js'];
const sha256 = bytes => crypto.createHash('sha256').update(bytes).digest('hex');
const {sourceCommit,sourceTree,originalShell,assets} = manifest;
assert.equal(manifest.schema,1);
assert.match(sourceCommit,/^[a-f0-9]{40}$/);
assert.match(sourceTree,/^[a-f0-9]{40}$/);
assert.match(originalShell,/^[a-f0-9]{64}$/);
assert.deepEqual(Object.keys(assets).sort(),[...assetNames].sort());

async function verifyAssets(directory, regenerated = {}) {
  for (const name of assetNames) {
    const bytes = regenerated[name] ?? await fs.readFile(path.join(directory,'public',name));
    assert.equal(bytes.length,assets[name].bytes,name+' byte count differs from the pinned website asset');
    assert.equal(sha256(bytes),assets[name].sha256,name+' digest differs from the pinned website asset');
  }
}

const args = process.argv.slice(2);
assert.ok(args.length === 0 || args.length === 2 && args[0] === '--source',
  'Usage: node scripts/verify-provenance.mjs [--source <website-checkout>]');
if (args.length) {
  const upstream = path.resolve(args[1]);
  const git = promisify(execFile);
  const gitText = async (...args) => (await git('git',['-C',upstream,...args])).stdout.trim();
  assert.equal(await gitText('rev-parse','HEAD'),sourceCommit,'Unexpected website source commit');
  assert.equal(await gitText('rev-parse','HEAD^{tree}'),sourceTree,'Unexpected website source tree');
  assert.equal(await gitText('status','--porcelain'),'','Website checkout must be clean');
  let regenerated;
  if (manifest.generatedAssets) {
    assert.deepEqual(manifest.generatedAssets, ['index.html', 'sw.js']);
    const {buildServiceWorkerAssets} = await import(pathToFileURL(path.join(upstream,'scripts/service-worker-build.mjs')).href);
    const readPublic = name => fs.readFile(path.join(upstream,'public',name),'utf8');
    const shellAssets = assetNames.filter(name => !manifest.generatedAssets.includes(name));
    const shell = buildServiceWorkerAssets({
      indexHtml: await readPublic('index.html'),
      swSource: await readPublic('sw.js'),
      assets: Object.fromEntries(await Promise.all(shellAssets.map(async name => ['/'+name, await readPublic(name)]))),
    });
    assert.equal(shell.version, originalShell, 'Rebuilt website shell differs from the deployed version');
    regenerated = {'index.html': Buffer.from(shell.indexHtml), 'sw.js': Buffer.from(shell.swSource)};
  }
  await verifyAssets(upstream, regenerated);
}
await verifyAssets(frontend);
const html = await fs.readFile(path.join(frontend,'public/index.html'),'utf8');
assert.ok(html.includes(`<meta name="haoduoyu-shell-version" content="${originalShell}">`),
  'Pinned index does not advertise the recorded shell version');

const module = process.env.ESBUILD_MODULE ? pathToFileURL(process.env.ESBUILD_MODULE).href : 'esbuild';
const {build, version} = await import(module);
if (version !== '0.28.2') throw new Error('Source provenance requires the pinned esbuild 0.28.2');
const result = await build({absWorkingDir:frontend,entryPoints:['web/main.mjs'],bundle:true,
  format:'esm',minify:false,treeShaking:false,charset:'utf8',write:false});
assert.deepEqual(Buffer.from(result.outputFiles[0].contents),await fs.readFile(path.join(frontend,'public/app.js')),
  'Readable web source does not reproduce the pinned deployed app.js');
console.log(`PASS: ${sourceCommit.slice(0,7)} frontend reproduces app.js and matches all ${assetNames.length} pinned website assets.`);
