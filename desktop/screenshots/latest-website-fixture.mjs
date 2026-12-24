import {existsSync} from 'node:fs';
// 只在临时 Windows runner 上用：最新网站的 Worker 接合成 D1，本机 HTTPS 提供页面。
// website-version.txt：A 给旧网站外壳（素描皮肤之前），B 给最新网站；C 是最新网站换了版本号的下一版（能正常打开），
// X 也换了版本号，但首页不再加载 app.js（Service Worker 能装上，却画不出主界面）。用来验收桌面端自动跟上网站新版。
import {createServer} from 'node:https';
import {readFile, writeFile} from 'node:fs/promises';
import {pathToFileURL} from 'node:url';
import {resolve, basename} from 'node:path';
import {randomUUID, createHash} from 'node:crypto';
import {seedImportWebsite, readImportLabels} from './import-website-seed.mjs';

const [site, oldPublic, temp, phase] = process.argv.slice(2);
if (process.env.GITHUB_ACTIONS !== 'true') throw Error('Windows CI fixture only');
const layout = phase?.startsWith('layout-');
const fromSite = name => import(pathToFileURL(resolve(site, name)).href);
const {fixture} = await fromSite('tests/harness.mjs');
const {default: worker} = await fromSite('dist/server/index.js');
const app = await fixture(null);
const session = await app.login();
const owner = (await app.request('/api/v1/auth/me', {session})).data.id;
// 公开工作台，打开录音库和日记页；没有 Drive 和录音存储，外部请求一律不通。
const env = {DB: app.db, SITE_ORIGIN: app.origin, PUBLIC_BUSINESS_MODE: '1', PUBLIC_BUSINESS_USER_ID: owner,
  PUBLIC_BUSINESS_ACCOUNT_IDS: '["toutiao-haoduoyu"]', DAILY_NOTES_OWNER_ID: owner, MEMOS_OWNER_ID: owner,
  RECORDING_LIBRARY: '1', DIARY_PAGE: layout ? '0' : '1'};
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

if (layout) {
  // A real login against disposable D1, shared only by the two isolated WebViews and host.
  env.LOGIN_REQUIRED='1';
  env.DIARY_PAGE='1';
  // The archive list also requires its own binding. Only this disposable D1 has it.
  // No Drive credentials, external storage, or production service are used.
  env.DRIVE_ARCHIVE_PRIVATE_READ='1';
  env.DRIVE_ARCHIVE_SYNC_TOKEN=randomUUID();
  const me = await respond('/auth/me','GET',undefined,{cookie:session.cookie});
  const scope = (await me.json()).data?.recordingScope;
  if (!/^[a-f0-9]{64}$/.test(scope)) throw Error('Missing isolated recording owner');
  await writeFile(resolve(temp,'layout-scope.txt'),scope);
  const now = Date.now();
  await app.db.prepare(`INSERT INTO matrix_recordings
    (id,user_id,mode,source,title,started_at,duration_ms,business_day,status,transcript,audio_store,drive_state,created_at,updated_at)
    VALUES(?,?,'long','web','合成读书会纪要',?,60000,?,'done','讨论了本周读书计划。','none','none',?,?)`)
    .bind(randomUUID(),owner,now,date,now,now).run();
  if (phase === 'layout-bridge') for (const days of [35,65]) {
    const at = now-days*86400000;
    await app.db.prepare(`INSERT INTO matrix_recordings
      (id,user_id,mode,source,title,started_at,duration_ms,business_day,status,audio_store,drive_state,created_at,updated_at)
      VALUES(?,?,'long','web',?,?,60000,?,'done','none','none',?,?)`)
      .bind(randomUUID(),owner,days===35?'合成次页录音':'合成最早录音',at,
        new Date(Date.parse(date)-days*86400000).toISOString().slice(0,10),at,at).run();
  }
  // 事项 193 联测：导入的长录音、手机长录音、得到大脑归档各一条，带标签和来源。
  if (phase === 'layout-import') await seedImportWebsite(app.db, owner, date);
  const lastMonday = Date.parse(date) - (7 + (new Date(date).getUTCDay()+6)%7)*86400000;
  for (let i = 0; i < 9; i++) {
    const id = randomUUID(), day = new Date(lastMonday + 86400000 * (i % 7)).toISOString().slice(0, 10);
    await app.db.prepare('INSERT INTO matrix_review_articles(user_id,id,account,title,published_at,created_at,updated_at) VALUES(?,?,?,?,?,?,?)')
      .bind(owner,id,'V字','合成样本 '+(i+1),day,day+'T00:00:00Z',day+'T00:00:00Z').run();
    await app.db.prepare('INSERT INTO matrix_review_snapshots(user_id,id,article_id,snapshot_date,age_hours,reads,ctr,completion_rate,avg_read_seconds) VALUES(?,?,?,?,?,?,?,?,?)')
      .bind(owner,randomUUID(),id,date,24,[200,20,1400,48,910,60,2300,9,410][i],i+1,30+i,42+i).run();
  }
}
const types = {js: 'text/javascript', html: 'text/html', css: 'text/css', json: 'application/json',
  webmanifest: 'application/manifest+json', svg: 'image/svg+xml', png: 'image/png'};
const latest = resolve(site, 'public'), sha = data => createHash('sha256').update(data).digest('hex');
const index = await readFile(resolve(latest, 'index.html'), 'utf8'), sw = await readFile(resolve(latest, 'sw.js'), 'utf8');
const shell = index.match(/name="haoduoyu-shell-version" content="([a-f0-9]{64})"/)[1];
function release(tag, broken) {
  const version = sha(tag + shell);
  let page = index.replaceAll(shell, version);
  if (broken) page = page.replace(/<script type="module" src="\/app\.js\?__shell=[a-f0-9]{64}"><\/script>/, '<script type="module" src="/app-missing.js"></script>');
  if (broken === page.includes('/app.js?')) throw Error('Cannot prepare release ' + tag);
  const start = sw.indexOf('/* HAODUOYU_SHELL_START */') + 26, end = sw.indexOf('/* HAODUOYU_SHELL_END */');
  const config = JSON.parse(sw.slice(start, end));
  config.version = version;
  config.assets.find(asset => asset.url === '/').sha256 = sha(page);
  return {'index.html': Buffer.from(page), 'sw.js': Buffer.from(sw.slice(0, start) + ' ' + JSON.stringify(config) + ' ' + sw.slice(end))};
}
const releases = {C: release('desktop-ci-next', false), X: release('desktop-ci-broken', true)};
// 90 秒 440 Hz 合成音（8 kHz 单声道 16 位 WAV），验「正在放原声时不换页」。
const tone = Buffer.alloc(44 + 90 * 8000 * 2);
tone.write('RIFF', 0); tone.writeUInt32LE(tone.length - 8, 4); tone.write('WAVEfmt ', 8); tone.writeUInt32LE(16, 16);
tone.writeUInt16LE(1, 20); tone.writeUInt16LE(1, 22); tone.writeUInt32LE(8000, 24); tone.writeUInt32LE(16000, 28);
tone.writeUInt16LE(2, 32); tone.writeUInt16LE(16, 34); tone.write('data', 36); tone.writeUInt32LE(tone.length - 44, 40);
for (let i = 0; i < 90 * 8000; i++) tone.writeInt16LE(Math.round(Math.sin(2 * Math.PI * 440 * i / 8000) * 6000), 44 + i * 2);
const server = createServer({pfx: await readFile(resolve(temp, 'website-test.pfx')), passphrase: 'runner-fixture'}, async (req, res) => {
  try {
    const url = new URL(req.url, 'https://haoduoyu.xyz');
    if (req.headers.host !== 'haoduoyu.xyz') {res.writeHead(403).end(); return;}
    if (phase === 'layout-bridge' && existsSync(resolve(temp,'bridge-offline'))) {
      req.socket.destroy();
      return;
    }
    if (layout && url.pathname === '/') {
      res.setHeader('Content-Security-Policy', "style-src 'self'");
      res.setHeader('Set-Cookie', session.cookie + '; Path=/; HttpOnly; Secure; SameSite=Strict' + (phase === 'layout-bridge' ? '; Max-Age=1800' : ''));
    }
    // Three small archive pages with the real site's offset/next contract. No Drive access.
    if (phase==='layout-bridge' && url.pathname==='/api/v1/drive-archive/recordings') {
      const offset=Number(url.searchParams.get('offset'));
      const items=[{id:'folder-'+offset,title:'合成归档第'+(offset+1)+'页',source:'haoduoyu',
        category:'02-长录音',date,created_at:Date.now(),snippet:'合成摘要',audio:[]}];
      res.writeHead(200,{'content-type':'application/json','cache-control':'no-store'})
        .end(JSON.stringify({data:{items,next:offset<2?offset+1:null}}));
      return;
    }
    if (phase==='layout-bridge' && url.pathname.startsWith('/api/v1/recordings') && req.method==='POST')
      await writeFile(resolve(temp,'unexpected-upload'),'1');
    if (phase === 'layout-import') {
      // 这一路只验入口、进度、来源、标签，不许真的传录音：网页导入的登记和分段一来就记一笔并拒收。
      if (req.headers['x-recording-origin'] === 'import' || /^\/api\/v1\/recordings\/[^/]+\/segments\//.test(url.pathname)) {
        await writeFile(resolve(temp,'import-unexpected-upload'), req.method + ' ' + url.pathname);
        for await (const part of req) void part;
        res.writeHead(503, {'content-type': 'application/json'}).end(JSON.stringify({error: {code: 'FIXTURE_NO_UPLOAD'}}));
        return;
      }
      // 标签存不上的情形：有这个文件时，保存一律回 503（读照常）。
      if (req.method === 'PUT' && url.pathname === '/api/v1/recordings/labels' && existsSync(resolve(temp,'import-labels-fail'))) {
        for await (const part of req) void part;
        res.writeHead(503, {'content-type': 'application/json'}).end(JSON.stringify({error: {code: 'FIXTURE_UNAVAILABLE', message: '合成：暂时存不上'}}));
        return;
      }
      // 临时库里现在记着的标签和来源，走查用它核对「真的存进网站了」。
      if (url.pathname === '/__fixture/recording-labels') {
        res.writeHead(200, {'content-type': 'application/json', 'cache-control': 'no-store'}).end(JSON.stringify(await readImportLabels(app.db)));
        return;
      }
    }
    // No transcriber here: read the audio, then refuse it like an unavailable site.
    if (layout && url.pathname === '/api/v1/recording/process') {
      for await (const part of req) void part;
      res.writeHead(503, {'content-type': 'application/json'}).end(JSON.stringify({error: {code: 'FIXTURE_UNAVAILABLE'}}));
      return;
    }
    if (url.pathname.startsWith('/api/v1/')) {
      const chunks = [];
      for await (const part of req) chunks.push(part);
      const result = await respond(url.pathname.slice(7) + url.search, req.method,
        chunks.length ? JSON.parse(Buffer.concat(chunks).toString()) : undefined, req.headers);
      res.writeHead(result.status, {'content-type': result.headers.get('content-type') || 'application/json'})
        .end(Buffer.from(await result.arrayBuffer()));
      return;
    }
    if (phase==='layout-bridge' && url.pathname==='/__fixture/focus-count') {
      const row=await app.db.prepare("SELECT COUNT(*) AS n FROM matrix_focus_sessions WHERE user_id=? AND id=? AND status='finished' AND deleted_at IS NULL")
        .bind(owner,url.searchParams.get('id')).first();
      res.writeHead(200,{'content-type':'application/json','cache-control':'no-store'}).end(JSON.stringify(row));
      return;
    }
    if (url.pathname === '/__fixture/tone.wav') {res.writeHead(200, {'content-type': 'audio/wav', 'cache-control': 'no-store'}).end(tone); return;}
    const name = url.pathname === '/' ? 'index.html' : basename(url.pathname);
    if (url.pathname !== '/' && url.pathname !== '/' + name) {res.writeHead(404).end(); return;}
    const version = (await readFile(resolve(temp, 'website-version.txt'), 'utf8')).trim();
    const bytes = releases[version]?.[name] ?? await readFile(resolve(version === 'A' ? oldPublic : latest, name));
    res.writeHead(200, {'content-type': types[name.split('.').pop()] || 'text/plain', 'cache-control': 'no-store'}).end(bytes);
  } catch {res.writeHead(503).end();}
});
server.listen(443, '127.0.0.1', () => writeFile(resolve(temp, 'website-ready.txt'), 'ready'));
