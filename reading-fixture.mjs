// Disposable Windows VM. Real candidate shell, reading assets, session API and local D1.
// The only book response is new synthetic text, never downloaded from a book service.
import {createServer} from 'node:https';
import {readFile, writeFile} from 'node:fs/promises';
import {appendFileSync, existsSync} from 'node:fs';
import {resolve} from 'node:path';
import {createHash, randomBytes, randomUUID, webcrypto} from 'node:crypto';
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
const loggedIn=req=>req.headers.cookie?.split(/;\s*/).includes(session.cookie)&&!req.headers.authorization;
// The walk changes only these local fixture phases, never the app's settings or grants.
const hex=()=>randomBytes(32).toString('hex');
const homeInfo=(model,effort,busy)=>({
  provider:'Demo',model,effort,busy,version:hex(),revision:hex(),history:true,options:[]
});
const first={aya:homeInfo('Lake-1','max',false),erha:homeInfo('Pine-1','persistent',true)};
const changed={aya:homeInfo('Lake-2','persistent',true),erha:homeInfo('Pine-2','xhigh',false)};
const siteLines={aya:'阿雅的纸船',erha:'二哈的画册'};
const sharedIds={aya:hex(),erha:hex()};
const at=new Date().toISOString();
const sharedLine=who=>({id:sharedIds[who],role:'buddy',at,text:'合成样例：'+siteLines[who]+'。'});
let home;
function syntheticBuddy(path){
  const now=new Date().toISOString();
  if(path==='/api/v1/buddy')return {chat:true,now,tasks:[],signal:{at:now,desk:'ok',aya:{on:true,busy:false},erha:{on:true,busy:false}}};
  if(path==='/api/v1/auth/ayah-devices')return {state:'allowed'};
  if(path==='/api/v1/auth/buddy-chat-devices')return {state:'allowed',grant,devices:[{current:true}]};
  if(!/^\/api\/v1\/buddy\/chat(?:\/(?:agent-(?:aya|erha)|cli-astra))?$/.test(path))return null;
  const model=path.endsWith('/chat')?undefined:path.split('/').at(-1);
  if(!model&&existsSync(resolve(temp,'home-enabled')))home=existsSync(resolve(temp,'home-changed'))?changed:first;
  const options={'cli-astra':['high','xhigh'],'cli-opus':['high']};
  const agents={'agent-aya':options,'agent-erha':options};
  const chats={},can={},on={};
  for(const who of model?[model]:['aya','erha']){
    const line=model?{id:'demo-'+who,role:'buddy',at,text:who==='cli-astra'?'合成样例：独立直聊。':
      who.endsWith('aya')?'合成样例：湖边散步。':'合成样例：书店看画册。'}:
      {...sharedLine(who),id:'home-'+sharedIds[who]};
    chats[who]={epoch:0,messages:[{...line,epoch:0,state:'done',kind:'say'}]};
    can[who]='';on[who]='all';
  }
  return {device:'allowed',grant,model,now,agents,chats,can,home:model?undefined:home,agentActivity:{'agent-aya':'idle','agent-erha':'idle'},
    desk:{on,slots:{aya:[0],erha:[0]}}};
}
// Exercise the website's real decrypt/merge path. The first row overlaps the site
// snapshot, the second exists only in this one-shot, in-memory response.
async function sealRecent(who,{id,key,version,revision},busy,round){
  const curve={name:'ECDH',namedCurve:'P-256'},crypto=webcrypto.subtle;
  const recipient=await crypto.importKey('raw',Buffer.from(key,'base64'),curve,false,[]);
  const pair=await crypto.generateKey(curve,false,['deriveKey']);
  const secret=await crypto.deriveKey({name:'ECDH',public:recipient},pair.privateKey,{name:'AES-GCM',length:256},false,['encrypt']);
  const iv=randomBytes(12),additionalData=Buffer.from(['buddy-home-1',who,id,version].join('\n'));
  const messages=[sharedLine(who),{id:hex(),role:'buddy',at:new Date().toISOString(),
    text:'合成样例：'+(who==='aya'?'阿雅湖畔':'二哈松林')+'近况 '+round+'。'}];
  const clear=Buffer.from(JSON.stringify({who,id,version,revision,busy,more:false,messages}));
  const data=await crypto.encrypt({name:'AES-GCM',iv,additionalData},secret,clear);
  return {key:Buffer.from(await crypto.exportKey('raw',pair.publicKey)).toString('base64'),
    iv:iv.toString('base64'),data:Buffer.from(data).toString('base64')};
}
// A single foreground viewer, four snapshots plus one fresh read after re-entry.
let pending,views=0;
async function readHome(req,who){
  const h=req.headers,info=home?.[who],round=home===first?1:2;
  if(!info||views>=5||!loggedIn(req)||h.origin!=='https://haoduoyu.xyz'||h['x-buddy-grant']!==grant||
    h['x-public-business']!=='1'||h['x-buddy-chat']!=='1'||h['content-type']!=='application/json'||
    !/^\d{1,3}$/.test(h['content-length']))return;
  let raw='';
  for await(const chunk of req)raw+=chunk;
  const body=JSON.parse(raw),{id,version,revision,op,key}=body;
  if(typeof id!=='string'||!/^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/.test(id)||
    version!==info.version||revision!==info.revision)return;
  const fields=Object.keys(body).sort().join();
  if(op==='read'&&fields==='id,op,revision,version'){
    if(pending?.id!==id||pending.who!==who||pending.info!==info||pending.expires<=Date.now())return;
    const {box}=pending;
    pending=null;
    views++;
    record('home-'+who+'-'+round+'-read',200,0);
    return {id,pending:false,box};
  }
  if(pending||op!=='start'||fields!=='id,key,op,revision,version'||typeof key!=='string'||!/^[A-Za-z0-9+/]{87}=$/.test(key))return;
  const box=await sealRecent(who,body,info.busy,round);
  pending={id,who,info,box,expires:Date.now()+45000};
  record('home-'+who+'-'+round+'-start',200,0);
  return {id,pending:true};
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
// The companion has its own longer synthetic book. The three short chapters above stay unchanged.
const companionBook=[
  '第一回　雨后小院',
  '霁，是雨停以后天色转晴。檐下的水滴慢慢停了。',
  '院里的猫踩着湿石板走来，又在窗台边坐下。',
  '这是 Windows 客户端的合成测试正文，并非散文原文。',
  '第二回　山路来信',
  ...Array.from({length:20},(_,i)=>'合成随笔第 '+(i+1)+' 段。山路绕过竹林，溪水在石头间慢慢流过，远处有人推着小车往桥边走去。'),
  '第三回　灯下',
  '合成故事结束。灯下只剩翻书的声音。'
].join('\n');
const books={'/api/reading/public/lib-24264':fakeBook,'/api/reading/public/lib-25192':companionBook};
// One question from the companion, answered with fixed text. Nothing reaches a model or a dispatcher.
const {readingQuestion}=await import('./live-website/reading/question.mjs');
let asked;
const readerHeaders=h=>h['x-public-business']==='1'&&h['x-buddy-chat']==='1';
async function askReader(req){
  const h=req.headers;
  if(asked||!loggedIn(req)||!readerHeaders(h)||h.origin!=='https://haoduoyu.xyz'||h['x-buddy-grant']!==grant||
    h['content-type']!=='application/json'||!/^\d{1,4}$/.test(h['content-length']))return;
  let raw='';
  for await(const chunk of req)raw+=chunk;
  const body=JSON.parse(raw),{id,model}=body;
  // Exactly the selected sentence, its location and the lookup question. No thoughts, notes or history.
  if(Object.keys(body).sort().join()!=='chapterTitle,id,model,question,quote,title'||
    typeof id!=='string'||!/^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/.test(id)||model!=='cli-astra'||
    body.title!=='浮生六记'||body.chapterTitle!=='第一回 雨后小院'||body.quote!=='霁，是雨停以后天色转晴。'||
    body.question!=='「霁」怎么读、什么意思、在这句里怎么讲？')return;
  const text=readingQuestion(body);
  if(!text)return;
  // The walk compares this synthetic text with the preview shown before sending.
  await writeFile(resolve(temp,'entry','reader-question.txt'),text);
  asked={id,model,reads:0};
  record('reader-ask',200,0);
  return {message:{id,model,role:'me',state:'queued',text}};
}
function readerReply(req,query){
  if(!loggedIn(req)||!readerHeaders(req.headers))return;
  if(!query.size)return {grant,models:['cli-astra','cli-opus']};
  if([...query.keys()].join()!=='id'||req.headers['x-buddy-grant']!==grant)return;
  const id=query.get('id');
  if(asked?.id!==id)return {id,found:false};
  // The first receipt is still being worked on. The page must ask again for the answer.
  const done=asked.reads++>0;
  record(done?'reader-answer':'reader-pending',200,0);
  return {id,found:true,model:asked.model,...(done?{state:'done',at:new Date().toISOString(),
    answer:'「霁」读 jì，指雨雪停止、天空放晴。这是合成回答，只供走查。'}:{state:'taken'})};
}
const files=JSON.parse(await readFile('live-website/reading/site-assets.json','utf8')).files;
const record=(kind,status,bytes)=>appendFileSync(resolve(temp,'entry','reading.ndjson'),JSON.stringify({kind,status,bytes,at:Date.now()})+'\n');
const reply=(res,data)=>res.writeHead(200,{'Content-Type':'application/json','Cache-Control':'private, no-store'}).end(JSON.stringify({data}));
// Supply only a connection report to the real settings GET. Simulate the monthly
// reference and a previously selected automatic mode in the response, never save.
async function aiSettings(req){
  if(!loggedIn(req))throw Error('Missing synthetic owner');
  const aiResourceBridge={list:async()=>[{owner,provider:'openai',kind:'cli',model:'gpt-6.3-astra',reported:true,checkedAt:Date.now()}]};
  const response=await worker.fetch(new Request(app.origin+'/api/v1/ai-providers',{headers:req.headers}),{...env,aiResourceBridge});
  if(!response.ok)throw Error('Settings read failed');
  const {data}=await response.json();
  const card=data.providers.find(item=>item.id==='openai'),todo=data.features.find(item=>item.id==='todo');
  if(data.providers.some(item=>item.keys.length)||card.resources.length!==1||!card.resources[0].reported||
    card.resources[0].verified!==false||todo.off||todo.now||todo.automatic.next||
    todo.automatic.reason!=='CLI 直聊没有自动使用的费用凭据')throw Error('Unexpected resource status');
  card.account.gift_usd=17;
  todo.automatic.enabled=true;
  record('synthetic-ai-resources',200,0);
  return data;
}
const server=createServer({pfx:await readFile(resolve(temp,'website-test.pfx')),passphrase:'runner-fixture'},async(req,res)=>{
  try{
    const url=new URL(req.url,app.origin);
    const path=url.pathname;
    if(req.socket.remoteAddress!=='127.0.0.1'||req.headers.host!=='haoduoyu.xyz'||url.origin!==app.origin){
      if(!['GET','HEAD'].includes(req.method))record('blocked-origin',403,0);
      return res.writeHead(403).end();
    }
    // The walk turns the site unreachable for a few seconds. Writes still take the refusing path below.
    if(['GET','HEAD'].includes(req.method)&&existsSync(resolve(temp,'companion-offline'))){
      record('offline-drop',0,0);
      return req.socket.destroy();
    }
    if(!['GET','HEAD'].includes(req.method)){
      // Never forward a POST. Only a synthetic owner view and one reader question can succeed.
      const match=req.method==='POST'&&/^\/api\/v1\/buddy\/chat\/(aya|erha)\/home$/.exec(req.url);
      if(match){
        const data=await readHome(req,match[1]).catch(()=>null);
        if(data)return reply(res,data);
        record('blocked-home',403,0);
        return res.writeHead(403).end();
      }
      if(req.method==='POST'&&req.url==='/api/v1/buddy/chat/reader'){
        const data=await askReader(req).catch(()=>null);
        if(data)return reply(res,data);
        record('blocked-reader',403,0);
        return res.writeHead(403).end();
      }
      // The todo page tries one automatic carry on entry. Still deny it.
      record(path==='/api/v1/todo-carry'&&req.method==='POST'?'denied-auto-todo-carry':'blocked-write',403,0);
      return res.writeHead(403).end();
    }
    if(path==='/api/v1/ai-providers'&&req.method==='GET'&&!url.search)return reply(res,await aiSettings(req));
    if(path==='/api/v1/ai-providers/models'){
      record('blocked-models',403,0);
      return res.writeHead(403).end();
    }
    if(path==='/api/v1/buddy/chat/reader'){
      const data=readerReply(req,url.searchParams);
      if(data)return reply(res,data);
      record('blocked-reader',403,0);
      return res.writeHead(403).end();
    }
    if(/^\/api\/v1\/(?:buddy\b|auth\/(?:ayah|buddy-chat)-devices|speech\b)/.test(path)){
      const data=loggedIn(req)&&syntheticBuddy(path);
      if(!data){
        record('blocked-buddy',403,0);
        return res.writeHead(403).end();
      }
      record(path,200,0);
      return reply(res,data);
    }
    const asset=path.startsWith('/reading/')?(path.slice(9)||'index.html'):null;
    if(asset&&!Object.hasOwn(files,asset))return res.writeHead(404).end();
    const api=path.startsWith('/api/reading/');
    const book=Object.hasOwn(books,path);
    if(api&&!book&&!['/api/reading/session','/api/reading/drive'].includes(path))return res.writeHead(404).end();
    const result=await worker.fetch(new Request(app.origin+(book?'/api/reading/session':path+url.search),
      {method:req.method,headers:req.headers}),env);
    if(book){
      if(!result.ok||req.headers['x-reading-owner']!==(await result.json()).scope) return res.writeHead(403).end();
      const text=books[path];
      record('synthetic-'+path.split('/').at(-1),200,Buffer.byteLength(text));
      return res.writeHead(200,{'Content-Type':'text/plain; charset=utf-8','Cache-Control':'private, no-store'}).end(text);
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
    if(path==='/'&&!data.toString().includes('name="haoduoyu-web-build" content="334"'))throw Error('Wrong web version');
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
