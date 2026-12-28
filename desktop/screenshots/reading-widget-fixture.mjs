// 阅读小窗验收用的隔离网站：真的 Worker、书房页面和进度接口，只在 Windows Actions 的 127.0.0.1 上。
// 账号、书、小书童的回答都是合成的。除阅读进度和一次提问外，不接受任何写入。
import {createServer} from 'node:https';
import {readFile, writeFile} from 'node:fs/promises';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {randomUUID} from 'node:crypto';

if (process.env.GITHUB_ACTIONS !== 'true' || process.env.RUNNER_OS !== 'Windows') throw Error('Windows Actions only');
const [site, temp] = process.argv.slice(2);
const load = path => import(pathToFileURL(resolve(site, path)));
const {fixture} = await load('tests/harness.mjs');
const {openReadingDB} = await load('reading/tests/server-db.mjs');
const {readingQuestion} = await load('reading/question.mjs');
const {default: worker} = await load('dist/server/index.js');

const app = await fixture(null, {origin: 'https://haoduoyu.xyz'});
const session = await app.login();
const owner = (await app.request('/api/v1/auth/me', {session})).data.id;
const env = {DB: app.db, SITE_ORIGIN: app.origin, PUBLIC_BUSINESS_MODE: '1', PUBLIC_BUSINESS_USER_ID: owner,
  PUBLIC_BUSINESS_ACCOUNT_IDS: '["toutiao-haoduoyu"]', DAILY_NOTES_OWNER_ID: owner, MEMOS_OWNER_ID: owner,
  LOGIN_REQUIRED: '1', READING_DB: openReadingDB()};

const loggedIn = req => (req.headers.cookie || '').split(/;\s*/).includes(session.cookie);
const reply = (res, data, status = 200) => res.writeHead(status, {'Content-Type': 'application/json', 'Cache-Control': 'private, no-store'}).end(JSON.stringify(data));
const grant = randomUUID();
let asked, progress = [];
async function body(req) {
  const parts = [];
  for await (const part of req) parts.push(part);
  return Buffer.concat(parts);
}
async function companion(req, res, url) {
  if (!loggedIn(req)) return reply(res, {error: {code: 'UNAUTHORIZED'}}, 401);
  if (req.method === 'POST') {
    const question = JSON.parse(await body(req)), text = readingQuestion(question);
    if (asked || !text) return reply(res, {error: {code: 'VALIDATION_ERROR'}}, 400);
    asked = {...question, reads: 0};
    await writeFile(resolve(temp, 'reading-question.json'), JSON.stringify(question));
    return reply(res, {data: {message: {id: question.id, model: question.model, role: 'me', state: 'queued', text}}});
  }
  const id = url.searchParams.get('id');
  if (!id) return reply(res, {data: {grant, models: ['cli-opus', 'cli-astra']}});
  if (asked?.id !== id) return reply(res, {data: {id, found: false}});
  const done = asked.reads++ > 0;
  return reply(res, {data: {id, found: true, model: asked.model, ...(done ? {state: 'done', at: new Date().toISOString(),
    answer: '合成回答：这句说的是雨停之后天色转晴。只供走查，没有问过任何模型。'} : {state: 'taken'})}});
}

const server = createServer({pfx: await readFile(resolve(temp, 'website-test.pfx')), passphrase: 'runner-fixture'}, async (req, res) => {
  try {
    const url = new URL(req.url, app.origin), path = url.pathname;
    if (req.socket.remoteAddress !== '127.0.0.1' || req.headers.host !== 'haoduoyu.xyz') return res.writeHead(403).end();
    if (path === '/__fixture/progress') return reply(res, progress);
    if (path === '/api/v1/buddy/chat/reader') return await companion(req, res, url);
    const read = ['GET', 'HEAD'].includes(req.method);
    const state = req.method === 'PUT' && path.startsWith('/api/reading/state/');
    if (!read && !state) return reply(res, {error: {code: 'FORBIDDEN'}}, 403);
    if (path.startsWith('/api/reading/public/')) return res.writeHead(404).end();
    const sent = state ? await body(req) : undefined;
    const headers = new Headers();
    for (const [name, value] of Object.entries(req.headers)) if (!['host', 'connection', 'content-length'].includes(name)) headers.set(name, String(value));
    const result = await worker.fetch(new Request(app.origin + path + url.search, {method: req.method, headers, body: sent}), env);
    const data = Buffer.from(await result.arrayBuffer());
    if (state && result.ok) progress.push(JSON.parse(data).item);
    const out = Object.fromEntries(result.headers);
    // 首页每次都带上合成账号的登录，等于这台电脑登录过。小窗自己从不下发登录。
    if (path === '/') out['set-cookie'] = session.cookie + '; Path=/; HttpOnly; Secure; SameSite=Strict; Max-Age=1800';
    res.writeHead(result.status, out).end(data);
  } catch (error) {
    console.error('fixture', error?.name, error?.message);
    if (!res.headersSent) res.writeHead(503);
    res.end();
  }
});
server.listen(443, '127.0.0.1', () => writeFile(resolve(temp, 'website-ready.txt'), 'ready'));
