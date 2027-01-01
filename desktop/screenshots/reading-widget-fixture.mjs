// 阅读小窗验收用的隔离网站：真的 Worker、书房页面和进度接口，只在 Windows Actions 的 127.0.0.1 上。
// 账号、书、小书童的回答都是合成的。除阅读进度、划线和提问外，不接受任何写入。
import {createServer} from 'node:https';
import {existsSync} from 'node:fs';
import {readFile, writeFile} from 'node:fs/promises';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {randomUUID} from 'node:crypto';

if (process.env.GITHUB_ACTIONS !== 'true' || process.env.RUNNER_OS !== 'Windows') throw Error('Windows Actions only');
const [site, temp, account] = process.argv.slice(2);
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
// 网站 346 起，线上没有单独的进度库，进度和划线一起走同步口。有这个口的就照线上那样配。
const records = existsSync(resolve(site, 'reading/server/sync.mjs'));
// 网站 348 起，书童的回答边写边出。
const streams = existsSync(resolve(site, 'reading/ui/answer-view.mjs'));
if (records) {
  delete env.READING_DB;
  env.DRIVE_ARCHIVE_SYNC_TOKEN = 'synthetic'.repeat(4);
}

// 新书架那版还读云盘里的微信读书记录。沿用网站自己的假云盘，放一本只有划线、没有正文的书。
// 平时是「读完」，不出现在「接着读」里；要核对「最近在读的是它」时临时改成在读。
let setRecord = () => {};
if (existsSync(resolve(site, 'reading/ui/record.mjs'))) {
  const {simulatedDrive, secret} = await load('reading/tests/server-drive-fixture.mjs');
  const drive = simulatedDrive();
  env.DRIVE_ARCHIVE_AUDIO = secret;
  drive.folder('away', '微信读书', 'shelf');
  setRecord = (reading, title = '合成划线书') => drive.file('books', 'books.json', JSON.stringify([{id: '9001', title, author: '小枚',
    link: 'https://weread.qq.com/web/reader/synthetic', state: reading ? '在读' : '读完', progress: reading ? 40 : 100, minutes: 90,
    last: reading ? '2099-01-01' : '2026-01-02', thoughts: [],
    marks: [{ch: [1, '第一章'], text: '桥下的水慢慢亮起来。', date: '2026-01-02', range: '10-20'}]}]), 'away');
  setRecord(false);
  // 网站往外的请求全部落在假云盘上，不会离开这台机器。
  globalThis.fetch = (input, init) => drive.reply(new Request(input, init));
}

const cookieName = session.cookie.slice(0, session.cookie.indexOf('=') + 1);
const loggedIn = req => (req.headers.cookie || '').split(/;\s*/).includes(session.cookie);
const reply = (res, data, status = 200) => res.writeHead(status, {'Content-Type': 'application/json', 'Cache-Control': 'private, no-store'}).end(JSON.stringify(data));
const grant = randomUUID();
// 真网站上账号编号不会变，本机的书按它分开存。这里每走一步都重开网站进程，所以把编号和进度接上。
const scope = '5'.repeat(64), kept = resolve(temp, 'reading-state-' + account + '.json');
let ownScope = '', ownRecords = '';
const states = new Map(existsSync(kept) ? JSON.parse(await readFile(kept, 'utf8')) : []);
if (!records) for (const s of states.values()) await env.READING_DB.prepare(`INSERT INTO reading_state
  (owner_id, id, saved, chapter, offset, progress, updated_at, revision) VALUES (?, ?, ?, ?, ?, ?, ?, ?)`)
  .bind(owner, s.id, Number(s.saved), s.chapter, s.offset, s.progress, s.updatedAt, s.revision).all();
const asked = new Map();
let progress = [];
let focusLog = [];
async function body(req) {
  const parts = [];
  for await (const part of req) parts.push(part);
  return Buffer.concat(parts);
}
const chat = '/api/v1/buddy/chat/reader';
async function companion(req, res, url) {
  if (!loggedIn(req)) return reply(res, {error: {code: 'UNAUTHORIZED'}}, 401);
  const action = url.pathname.slice(chat.length), listed = {grant, models: ['cli-opus', 'cli-astra'], ...(streams ? {stream: true} : {})};
  if (action) {
    if (!streams || req.method !== 'POST') return reply(res, {error: {code: 'NOT_FOUND'}}, 404);
    const {id} = JSON.parse(await body(req));
    if (action === '/ready') return reply(res, {data: listed});
    if (asked.has(id)) asked.get(id).cancelled = true;
    return reply(res, {data: {cancelled: asked.has(id)}});
  }
  if (req.method === 'POST') {
    const question = JSON.parse(await body(req)), text = readingQuestion(question);
    if (!text || asked.has(question.id)) return reply(res, {error: {code: 'VALIDATION_ERROR'}}, 400);
    asked.set(question.id, {...question, reads: 0});
    await writeFile(resolve(temp, 'reading-question.json'), JSON.stringify(question));
    return reply(res, {data: {message: {id: question.id, model: question.model, role: 'me', state: 'queued', text}}});
  }
  const id = url.searchParams.get('id');
  if (!id) return reply(res, {data: listed});
  const question = asked.get(id);
  if (!question) return reply(res, {data: {id, found: false}});
  if (question.cancelled) return reply(res, {data: {id, found: true, model: question.model, state: 'cancelled'}});
  if (url.searchParams.has('seen')) {
    // 先说在写，再给一截，最后给全。
    await new Promise(done => setTimeout(done, 500));
    if (question.reads++ < 2) return reply(res, {data: {id, found: true, model: question.model, state: 'taken',
      ...(question.reads > 1 ? {partial: '合成回答：这句说的是雨停之后'} : {})}});
  }
  const done = question.reads++ > 0;
  return reply(res, {data: {id, found: true, model: question.model, ...(done ? {state: 'done', at: new Date().toISOString(),
    answer: '合成回答：这句说的是雨停之后天色转晴。只供走查，没有问过任何模型。'} : {state: 'taken'})}});
}

const server = createServer({pfx: await readFile(resolve(temp, 'website-test.pfx')), passphrase: 'runner-fixture'}, async (req, res) => {
  try {
    const url = new URL(req.url, app.origin), path = url.pathname;
    if (req.socket.remoteAddress !== '127.0.0.1' || req.headers.host !== 'haoduoyu.xyz') return res.writeHead(403).end();
    // 每走一步都换一个新的网站进程。上一步留在资料里的登录照样算数，和真网站上升级后不用重新登录一样。
    if (req.headers.cookie) req.headers.cookie = req.headers.cookie.split(/;\s*/).map(item => item.startsWith(cookieName) ? session.cookie : item).join('; ');
    if (path === '/__fixture/progress') return reply(res, progress);
    if (path === '/__fixture/focus') return reply(res, focusLog);
    if (path === '/__fixture/record') { setRecord(url.searchParams.has('reading'), url.searchParams.get('title') || undefined); return reply(res, {}); }
    if (path === '/__fixture/records') return reply(res, records);
    if ([chat, chat + '/ready', chat + '/cancel'].includes(path)) return await companion(req, res, url);
    const read = ['GET', 'HEAD'].includes(req.method);
    const state = req.method === 'PUT' && path.startsWith('/api/reading/state/');
    const sync = records && req.method === 'PUT' && path === '/api/reading/sync';
    const focus = process.env.READING_SITE === '406' && req.method === 'POST' && /^\/api\/v1\/focus\/sessions(?:\/[0-9a-f-]{36}\/finish)?$/i.test(path);
    if (!read && !state && !sync && !focus) return reply(res, {error: {code: 'FORBIDDEN'}}, 403);
    if (path.startsWith('/api/reading/public/')) return res.writeHead(404).end();
    const sent = state || sync || focus ? await body(req) : undefined;
    const headers = new Headers();
    for (const [name, value] of Object.entries(req.headers)) if (!['host', 'connection', 'content-length'].includes(name)) headers.set(name, String(value));
    if (headers.get('x-reading-owner') === scope) headers.set('x-reading-owner', ownScope);
    for (const name of ['x-diary-owner', 'x-todo-owner', 'x-recording-owner']) if (headers.get(name) === scope) headers.set(name, ownRecords);
    const result = await worker.fetch(new Request(app.origin + path + url.search, {method: req.method, headers, body: sent}), env);
    let data = Buffer.from(await result.arrayBuffer());
    if (state && result.ok) {
      const {item} = JSON.parse(data);
      progress.push(item);
      states.set(item.id, item);
      await writeFile(kept, JSON.stringify([...states]));
    }
    if (sync && result.ok) for (const event of JSON.parse(sent).events) if (event.id.startsWith('p:') && event.data) progress.push({id: event.id.slice(2), ...event.data});
    if (focus) {
      let d = null;
      try { d = JSON.parse(data)?.data ?? null; } catch {}
      focusLog.push({path, httpStatus: result.status, id: d?.id ?? null, status: d?.status ?? null, version: d?.version ?? null, focused_seconds: d?.focused_seconds ?? null});
    }
    const out = Object.fromEntries(result.headers);
    if (path === '/api/reading/session' && result.ok) {
      const reply = JSON.parse(data);
      ownScope = reply.scope;
      data = Buffer.from(JSON.stringify({...reply, scope}));
      delete out['content-length'];
    }
    // 桌面挂件没交出去的字、录音也按账号编号分开存，同样要接上，否则重启后算作另一个账号的旧内容。
    if (path === '/api/v1/auth/me' && result.ok) {
      const reply = JSON.parse(data);
      if (reply.data?.recordingScope) { ownRecords = reply.data.recordingScope; reply.data.recordingScope = scope; }
      data = Buffer.from(JSON.stringify(reply));
      delete out['content-length'];
    }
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
