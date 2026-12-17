// 只在临时 Windows runner 上用：最新网站的 Worker 接合成 D1，本机 HTTPS 提供页面。
// website-version.txt 为 A 时给旧网站外壳（素描皮肤之前），否则给最新网站，用来验收桌面端自动跟上网站新版。
import {createServer} from 'node:https';
import {readFile, writeFile} from 'node:fs/promises';
import {pathToFileURL} from 'node:url';
import {resolve, basename} from 'node:path';
import {randomUUID} from 'node:crypto';

const [site, oldPublic, temp] = process.argv.slice(2);
if (process.env.GITHUB_ACTIONS !== 'true') throw Error('Windows CI fixture only');
const fromSite = name => import(pathToFileURL(resolve(site, name)).href);
const {fixture} = await fromSite('tests/harness.mjs');
const {default: worker} = await fromSite('dist/server/index.js');
const app = await fixture(null);
const session = await app.login();
const owner = (await app.request('/api/v1/auth/me', {session})).data.id;
// 公开工作台，打开录音库和日记页；没有 Drive 和录音存储，外部请求一律不通。
const env = {DB: app.db, SITE_ORIGIN: app.origin, PUBLIC_BUSINESS_MODE: '1', PUBLIC_BUSINESS_USER_ID: owner,
  PUBLIC_BUSINESS_ACCOUNT_IDS: '["toutiao-haoduoyu"]', DAILY_NOTES_OWNER_ID: owner, MEMOS_OWNER_ID: owner,
  RECORDING_LIBRARY: '1', DIARY_PAGE: '1'};
async function respond(path, method = 'GET', body, headers = {}) {
  const options = new Headers(headers);
  if (body !== undefined) {options.set('Origin', app.origin); options.set('Content-Type', 'application/json');}
  return worker.fetch(new Request(app.origin + '/api/v1' + path, {method, headers: options,
    body: body === undefined ? undefined : JSON.stringify(body)}), env);
}
async function api(path, method = 'GET', body) {
  const response = await respond(path, method, body, {'X-Note-Labels-Version': '3', 'X-Public-Business': '1'});
  const json = await response.json();
  if (!response.ok) throw Error(method + ' ' + path + ' ' + response.status + ' ' + JSON.stringify(json));
  return json.data;
}
const date = new Date(Date.now() + 8 * 3600000).toISOString().slice(0, 10);
for (const [i, text] of ['核对本周复盘指标', '整理十二月的阅读笔记', '汇总本周的讨论记录'].entries()) {
  const row = await api('/todos', 'POST', {id: randomUUID(), date, text});
  if (i === 2) await api('/todos/' + row.id, 'PATCH', {version: row.version, completed: true});
}
await api('/note-entries/' + randomUUID(), 'PUT', {version: 0, save_id: randomUUID(), date, category: 'life',
  text: '晨间读完了采访稿，圈出三处想追问的细节。', labels: ['生活']});

const types = {js: 'text/javascript', html: 'text/html', css: 'text/css', json: 'application/json',
  webmanifest: 'application/manifest+json', svg: 'image/svg+xml', png: 'image/png'};
const server = createServer({pfx: await readFile(resolve(temp, 'website-test.pfx')), passphrase: 'runner-fixture'}, async (req, res) => {
  try {
    const url = new URL(req.url, 'https://haoduoyu.xyz');
    if (req.headers.host !== 'haoduoyu.xyz') {res.writeHead(403).end(); return;}
    if (url.pathname.startsWith('/api/v1/')) {
      const chunks = [];
      for await (const part of req) chunks.push(part);
      const result = await respond(url.pathname.slice(7) + url.search, req.method,
        chunks.length ? JSON.parse(Buffer.concat(chunks).toString()) : undefined, req.headers);
      res.writeHead(result.status, {'content-type': result.headers.get('content-type') || 'application/json'})
        .end(Buffer.from(await result.arrayBuffer()));
      return;
    }
    const name = url.pathname === '/' ? 'index.html' : basename(url.pathname);
    if (url.pathname !== '/' && url.pathname !== '/' + name) {res.writeHead(404).end(); return;}
    const version = (await readFile(resolve(temp, 'website-version.txt'), 'utf8')).trim();
    const bytes = await readFile(resolve(version === 'A' ? oldPublic : resolve(site, 'public'), name));
    res.writeHead(200, {'content-type': types[name.split('.').pop()] || 'text/plain', 'cache-control': 'no-store'}).end(bytes);
  } catch {res.writeHead(503).end();}
});
server.listen(443, '127.0.0.1', () => writeFile(resolve(temp, 'website-ready.txt'), 'ready'));
