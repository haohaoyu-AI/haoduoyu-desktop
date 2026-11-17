import {mkdir, open, readFile, realpath, writeFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {createRequire} from 'node:module';
import path from 'node:path';
import {fileURLToPath, pathToFileURL} from 'node:url';
import {exportDesktopBackup, inspectDesktopBackupText} from '../../../../local-ui/import-planning/logical-backup.mjs';
import {createMemoryDB} from '../../../../local-ui/frontend/web/offline/db.mjs';
import {populate} from '../LogicalBackupFixture/data.mjs';
import {rows} from './data.mjs';

if (process.argv.length !== 3) throw new Error('Usage: node build.mjs <new fixture directory outside the repository>');
const repo = await realpath(fileURLToPath(new URL('../../../../', import.meta.url)));
const requested = path.resolve(process.argv[2]);
const output = path.join(await realpath(path.dirname(requested)), path.basename(requested));
const relative = path.relative(repo, output);
if (!relative || (!relative.startsWith('..' + path.sep) && relative !== '..' && !path.isAbsolute(relative))) {
  throw new Error('Use a separate workspace directory for the synthetic fixture.');
}
const requireLocal = createRequire(path.join(repo, 'local-ui', 'package.json'));
const esbuildPath = process.env.ESBUILD_MODULE || requireLocal.resolve('esbuild');
const {build, version} = await import(pathToFileURL(esbuildPath).href);
if (version !== '0.28.2') throw new Error('The synthetic fixture requires the project-pinned esbuild 0.28.2.');

const db = createMemoryDB();
await populate(db, rows);
const {json, sha256} = await exportDesktopBackup(db);
const backupFile = output + '.desktop-logical-backup.json';
const html = await readFile(new URL('./index.html', import.meta.url));
const css = await readFile(new URL('../fixtures/style.css', import.meta.url));
await mkdir(output);
const handle = await open(backupFile, 'wx');
try {
  await handle.writeFile(json, 'utf8');
  await handle.sync();
} finally { await handle.close(); }
const bytes = await readFile(backupFile);
const persisted = new TextDecoder('utf-8', {fatal: true, ignoreBOM: true}).decode(bytes);
if (persisted !== json || createHash('sha256').update(bytes).digest('hex') !== sha256) {
  throw new Error('Backup file readback differed from the exported desktop backup.');
}
const info = await inspectDesktopBackupText(persisted);
const result = await build({
  entryPoints: [fileURLToPath(new URL('./fixture.mjs', import.meta.url))],
  bundle: true, platform: 'browser', target: 'chrome131', format: 'iife', write: false,
  define: {
    __SYNTHETIC_DESKTOP_BACKUP_JSON__: JSON.stringify(persisted),
    __SYNTHETIC_DESKTOP_BACKUP_SHA256__: JSON.stringify(info.sha256)
  }
});
for (const [name, data] of [['index.html', html], ['style.css', css], ['app.js', result.outputFiles[0].contents]]) {
  await writeFile(path.join(output, name), data, {flag: 'wx'});
}
console.log('Synthetic WebView2 restore crash fixture: ' + output);
console.log('Independent desktop backup file: ' + backupFile);
console.log('Verified file SHA-256: ' + info.sha256);
