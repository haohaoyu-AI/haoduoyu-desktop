// Disposable Windows VM. Real candidate shell, reading assets, session API and local D1.
// The only book response is new synthetic text, never downloaded from a book service.
import {createServer} from 'node:https';
import {readFile, writeFile} from 'node:fs/promises';
import {appendFileSync} from 'node:fs';
import {resolve} from 'node:path';
import {createHash, randomUUID} from 'node:crypto';
if (process.env.GITHUB_ACTIONS!=='true'||process.env.RUNNER_OS!=='Windows') throw Error('Windows Actions only');
const {fixture}=await import('./live-website/tests/harness.mjs');
const {default:worker}=await import('./live-website/dist/server/index.js');
const temp=process.env.RUNNER_TEMP;
const app=await fixture(null);
const session=await app.login();
const owner=(await app.request('/api/v1/auth/me',{session})).data.id;
const env={DB:app.db,SITE_ORIGIN:app.origin,PUBLIC_BUSINESS_MODE:'1',PUBLIC_BUSINESS_USER_ID:owner,
  PUBLIC_BUSINESS_ACCOUNT_IDS:'["toutiao-haoduoyu"]',DAILY_NOTES_OWNER_ID:owner,MEMOS_OWNER_ID:owner,
  RECORDING_LIBRARY:'1',DIARY_PAGE:'1'};
const row={id:randomUUID(),date:new Date(Date.now()+28800000).toISOString().slice(0,10),text:'合成待办 · 从书房回来后核对这一行'};
const seed=await worker.fetch(new Request(app.origin+'/api/v1/todos',{method:'POST',
  headers:{Origin:app.origin,'Content-Type':'application/json','X-Public-Business':'1','X-Note-Labels-Version':'3'},
  body:JSON.stringify(row)}),env);
if(!seed.ok)throw Error('Synthetic todo not seeded');
env.LOGIN_REQUIRED='1';
const fakeBook=[
  '第一回　合成正文 · 纸船出发',
  '这是 Windows 客户端的合成测试正文，并非小说原文。',
  '小枚折好了一只纸船，把它放到水面。细小的水纹渐渐散开。',
  '第二回　合成续读 · 河边的灯',
  '蓝色的纸船漂到桥洞下，河边的灯一盏盏亮起来。',
  '再次进入书房时，阅读器应该回到这一回。',
  '第三回　合成终章 · 纸船靠岸',
  '合成故事结束。'
].join('\n');
const files=JSON.parse(await readFile('live-website/reading/site-assets.json','utf8')).files;
const record=(kind,status,bytes)=>appendFileSync(resolve(temp,'entry','reading.ndjson'),JSON.stringify({kind,status,bytes,at:Date.now()})+'\n');
const server=createServer({pfx:await readFile(resolve(temp,'website-test.pfx')),passphrase:'runner-fixture'},async(req,res)=>{
  try{
    const url=new URL(req.url,app.origin);
    const path=url.pathname;
    if(req.socket.remoteAddress!=='127.0.0.1'||req.headers.host!=='haoduoyu.xyz'||url.origin!==app.origin||
      !['GET','HEAD'].includes(req.method))return res.writeHead(403).end();
    const asset=path.startsWith('/reading/')?(path.slice(9)||'index.html'):null;
    if(asset&&!Object.hasOwn(files,asset))return res.writeHead(404).end();
    const api=path.startsWith('/api/reading/');
    const book=path==='/api/reading/public/lib-24264';
    if(api&&!book&&!['/api/reading/session','/api/reading/drive'].includes(path))return res.writeHead(404).end();
    const result=await worker.fetch(new Request(app.origin+(book?'/api/reading/session':path+url.search),
      {method:req.method,headers:req.headers}),env);
    if(book){
      if(!result.ok||req.headers['x-reading-owner']!==(await result.json()).scope) return res.writeHead(403).end();
      record('synthetic-lib-24264',200,Buffer.byteLength(fakeBook));
      return res.writeHead(200,{'Content-Type':'text/plain; charset=utf-8','Cache-Control':'private, no-store'}).end(fakeBook);
    }
    const data=Buffer.from(await result.arrayBuffer());
    if(path==='/api/reading/session'&&result.ok){
      const flags=JSON.parse(data);
      if(flags.drive!==false||flags.sync!==false)throw Error('Unexpected external bindings');
      record('drive-and-sync-disabled',result.status,0);
    }
    if(asset&&result.status===200&&req.method==='GET'&&createHash('sha256').update(data).digest('hex')!==files[asset][1])
      throw Error('Candidate asset mismatch');
    if(path==='/'&&!data.toString().includes('name="haoduoyu-web-build" content="330"'))throw Error('Wrong web version');
    if(path==='/'||asset||api)record(path,result.status,data.length);
    const headers=Object.fromEntries(result.headers);
    if(path==='/')headers['set-cookie']=session.cookie+'; Path=/; HttpOnly; Secure; SameSite=Strict; Max-Age=1800';
    res.writeHead(result.status,headers).end(data);
  }catch(e){
    console.error('fixture status',e.name,e.code);
    if(!res.headersSent)res.writeHead(503);
    res.end();
  }
});
server.listen(443,'127.0.0.1',()=>writeFile(resolve(temp,'website-ready.txt'),'ready'));
