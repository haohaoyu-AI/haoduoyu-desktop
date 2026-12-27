// Disposable Windows VM. Real candidate shell, reading assets, session API and local D1.
// The only book response is new synthetic text, never downloaded from a book service.
import {createServer} from 'node:https';
import {readFile, writeFile} from 'node:fs/promises';
import {appendFileSync} from 'node:fs';
import {resolve} from 'node:path';
import {createHash, randomBytes, randomUUID} from 'node:crypto';
if (process.env.GITHUB_ACTIONS!=='true'||process.env.RUNNER_OS!=='Windows') throw Error('Windows Actions only');
const {fixture}=await import('./live-website/tests/harness.mjs');
const {shift}=await import('./live-website/src/lib/time.mjs');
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
// The archive is a table in this disposable D1. There is no Drive binding or remote service.
env.DRIVE_ARCHIVE_PRIVATE_READ='1';
env.DRIVE_ARCHIVE_SYNC_TOKEN=randomBytes(32).toString('hex');
const today=row.date, month=today.slice(0,7), last=shift(month+'-01',-1).slice(0,7);
await (await import('./live-website/tests/workbench-navigation-seed.mjs')).seedNavigationExamples(worker,app,env,session,today);
const sunday=shift(last+'-08',(7-new Date(last+'-08').getUTCDay())%7);
const monday=shift(sunday,-6);
const yesterday=shift(today,-1), past=shift(today,-7);
for(const [date,title,score,body] of [
  [today,'湖畔听风',8,'清早沿湖走了半圈。'],
  [yesterday,'微雨散步',7,'今天是'+yesterday+'。现在是晚上九点，我给今天打七分。雨刚停，我沿着老街一路走回家。'],
  [past,'白鹭归来',9,'我在湖边散步，路上看见一群白鹭。\n\n'+
    '沿着小路往回走，落叶在脚下沙沙作响。'.repeat(9)+'\n\n回家后把白鹭画进了速写本。'],
  [sunday,'周日书店',6,'周日我从旧书店带回了一本图册。']
]){
  await app.db.prepare(`INSERT INTO matrix_drive_archive(id,kind,source,date,title,score,body,drive_path,audio_json,visibility,fingerprint)
    VALUES(?,'diary','obsidian',?,?,?,?,?,'[]','public',?)`)
    .bind('demo-'+date,date,title,score,body,'synthetic/'+date+'.md',randomBytes(32).toString('hex')).run();
}
// Seed through the actual Worker before opening the read-only loopback listener.
async function prepare(path,body,method='POST'){
  const response=await worker.fetch(new Request(app.origin+'/api/v1/'+path,{method,
    headers:{Origin:app.origin,Cookie:session.cookie,'X-CSRF-Token':session.csrfToken,'X-Public-Business':'1','Content-Type':'application/json'},
    body:JSON.stringify({...body,version:0})}),env);
  if(!response.ok)throw Error('Synthetic '+path.split('/')[0]+' seed failed '+response.status);
}
await prepare('assistant/day-line',{date:today,text:'傍晚沿湖散步，看见最后一束阳光落在水面。'},'PUT');
await prepare('diary-titles/'+today,{title:'湖畔听风',save_id:randomUUID()},'PUT');
await prepare('daily-scores/'+today,{score:8,save_id:randomUUID()},'PUT');
await prepare('daily-scores/'+sunday,{score:6,save_id:randomUUID()},'PUT');
await prepare('assistant/monthly',{month,markdown:'## 本月回望\n\n本月的散步路线绕过了湖心岛。'});
await prepare('assistant/monthly',{month:last,markdown:'## 上月回望\n\n上个月在山脚种下了一棵树。'});
await prepare('assistant/weekly',{week:monday,markdown:'## 一周回望\n\n这一周去书店挑了三本画册。'});
await writeFile(resolve(temp,'entry','calendar.json'),JSON.stringify({today,month,last,sunday,monday,past}));
const grant=randomUUID();
function syntheticBuddy(path){
  const now=new Date().toISOString();
  if(path==='/api/v1/buddy')return {chat:true,now,tasks:[],signal:{at:now,desk:'ok',aya:{on:true,busy:false},erha:{on:true,busy:false}}};
  if(path==='/api/v1/auth/ayah-devices')return {state:'allowed'};
  if(path==='/api/v1/auth/buddy-chat-devices')return {state:'allowed',grant,devices:[{current:true}]};
  if(!/^\/api\/v1\/buddy\/chat(?:\/agent-(?:aya|erha))?$/.test(path))return null;
  const model=path.endsWith('/chat')?undefined:path.split('/').at(-1);
  const options={'cli-astra':['high','xhigh'],'cli-opus':['high']};
  const agents={'agent-aya':options,'agent-erha':options};
  const chats={},can={},on={};
  for(const who of model?[model]:['aya','erha']){
    chats[who]={epoch:0,messages:[{id:'demo-'+who,role:'buddy',state:'done',kind:'say',
      text:who.endsWith('aya')?'合成样例：湖边散步。':'合成样例：书店看画册。',at:now}]};
    can[who]='';on[who]='all';
  }
  return {device:'allowed',grant,model,now,agents,chats,can,agentActivity:{'agent-aya':'idle','agent-erha':'idle'},
    desk:{on,slots:{aya:[0],erha:[0]}}};
}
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
    if(req.socket.remoteAddress!=='127.0.0.1'||req.headers.host!=='haoduoyu.xyz'||url.origin!==app.origin)
      return res.writeHead(403).end();
    if(!['GET','HEAD'].includes(req.method)){
      // The todo page tries one automatic carry on entry. Deny it just like every other POST.
      record(path==='/api/v1/todo-carry'&&req.method==='POST'?'denied-auto-todo-carry':'blocked-write',403,0);
      return res.writeHead(403).end();
    }
    if(/^\/api\/v1\/(?:buddy\b|auth\/(?:ayah|buddy-chat)-devices|speech\b)/.test(path)){
      const data=syntheticBuddy(path);
      if(!data||!req.headers.cookie?.split(/;\s*/).includes(session.cookie)){
        record('blocked-buddy',403,0);
        return res.writeHead(403).end();
      }
      record(path,200,0);
      return res.writeHead(200,{'Content-Type':'application/json','Cache-Control':'no-store'}).end(JSON.stringify({data}));
    }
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
    if(path==='/api/v1/daily-scores'&&url.searchParams.get('date')===past&&result.ok){
      const day=JSON.parse(data.toString()).data;
      if(day?.date===past&&day.score===null&&day.version===0)record('archive-day-no-separate-score',result.status,0);
    }
    if(path==='/api/reading/session'&&result.ok){
      const flags=JSON.parse(data);
      if(flags.drive!==false||flags.sync!==false)throw Error('Unexpected external bindings');
      record('drive-and-sync-disabled',result.status,0);
    }
    if(asset&&result.status===200&&req.method==='GET'&&createHash('sha256').update(data).digest('hex')!==files[asset][1])
      throw Error('Candidate asset mismatch');
    if(path==='/'&&!data.toString().includes('name="haoduoyu-web-build" content="332"'))throw Error('Wrong web version');
    if(path==='/'||asset||api||/^\/api\/v1\/assistant\/(monthly|weekly|day-line)$/.test(path))record(path,result.status,data.length);
    if(path.startsWith('/api/v1/drive-archive/diaries'))record('local-diary',result.status,data.length);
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
