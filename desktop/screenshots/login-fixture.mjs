// Windows runner only. The WebView and native HttpClient both resolve the site to loopback.
import {createServer} from 'node:https';
import {readFile, writeFile} from 'node:fs/promises';
import {resolve} from 'node:path';
if (process.env.GITHUB_ACTIONS !== 'true') throw Error('CI only');
const temp = process.env.RUNNER_TEMP;
const page = `<!doctype html><html lang="zh"><meta charset="utf-8">
<meta name="haoduoyu-shell-version" content="${'a'.repeat(64)}">
<style>body{background:#faf8f3;color:#292722;font:17px "Microsoft YaHei"}main{width:330px;margin:14vh auto}
input,button{box-sizing:border-box;display:block;width:100%;padding:12px;margin:15px 0;font:inherit}
button{background:#282622;color:white;border:0;border-radius:6px}small{color:#706960}</style>
<div id="app"></div><script>
const app=document.querySelector('#app');
const elapsed=()=> (performance.now()/1000).toFixed(1)+' 秒';
async function api(path,body){
 const r=await fetch('/api/v1/'+path,body?{method:'POST',body:JSON.stringify(body)}:{});
 const value=await r.json();
 if(!r.ok) throw Object.assign(new Error(),{status:r.status,code:value.error.code});
 return value.data;
}
function login(){
 app.innerHTML='<main id="main" class="minimal-login"><small>好多鱼 · 隔离验收</small><p id="timing"></p><div class="brand login-brand"><span class="brand-mark">图标</span><h1 class="brand-title">好多鱼工作台</h1></div><form id="login-form" aria-label="登录"><input placeholder="用户名"><input type="password" placeholder="密码"><button>登录</button></form></main>';
 const timing=document.querySelector('#timing');
 const timer=setInterval(()=>{if(timing.isConnected)timing.textContent='打开登录页后 '+elapsed();else clearInterval(timer)},100);
 fetch('/rejected').then(r=>r.json()).then(({data})=>{
   if(data) timing.insertAdjacentText('afterend','待办写入返回 '+data);
 });
 document.querySelector('form').onsubmit=async e=>{e.preventDefault();await signIn("a")};
}
let epoch=0;
async function signIn(user){
 window.loginStart=performance.now();
 await fetch('/login/'+user,{method:'POST'});
 const me=await api('auth/me');
 localStorage.setItem('haoduoyu.session.v1',JSON.stringify({me,accounts:[]}));
 app.innerHTML='<div class="shell" data-user="public-business" data-session="'+(++epoch)+'"><main id="main"><small>好多鱼 · 隔离验收 · 账号 '+user.toUpperCase()+'</small><h2>每日待办</h2>整理植物观察册<p id="counts"></p><p id="duration"></p><button onclick="logout()">退出</button></main></div>';
}
async function logout(){await fetch('/logout',{method:'POST'});login()}
window.haoduoyuDesktop={
 version:1,readTodos:date=>api('todos?date='+date),createTodo:row=>api('todos',row),
 readNotes:({date,category})=>({date,category,entries:[]}),todoTags:()=>({tags:{}}),
 widgetTags:()=>({tags:[]}),createNote:row=>api('notes',row),flushDrafts:()=>{},
 focusCurrent:()=>({today:{date:'',total_seconds:0},session:null})
};
login();
</script></html>`;
let authOffline=false, delay=false, setup=false, rotated=false, current='', rejected=0, counts={process:0,notes:0,library:0};
const server=createServer({pfx:await readFile(resolve(temp,'website-test.pfx')),passphrase:'runner-fixture'},async(req,res)=>{
 const u=new URL(req.url,'https://haoduoyu.xyz'), path=u.pathname;
 const chunks=[];for await(const chunk of req)chunks.push(chunk);
 res.setHeader('Cache-Control','no-store');
 if(path==='/delay-next'){delay=true;return res.end('ok')}
 if(path==='/'){
   if(delay){delay=false;await new Promise(resolve=>setTimeout(resolve,3400))}
   res.setHeader('Content-Type','text/html;charset=utf-8');return res.end(setup?page
   .replace('id="login-form" aria-label="登录"','id="setup-form" aria-label="设置用户名和密码"')
   .replace('>登录</button>','>创建账号</button>').replace('打开登录页后','打开设置页后'):page)}
 // Only the widget-only profile registers this worker. The server stops before offline reopening.
 if(path==='/sw.js'){
   res.setHeader('Content-Type','text/javascript');
   return res.end(`
     self.addEventListener('install',e=>e.waitUntil(caches.open('offline-workbench').then(c=>c.add('/cached'))));
     self.addEventListener('fetch',e=>{
       if(e.request.mode==='navigate')e.respondWith(caches.match('/cached'));
     });
   `);
 }
 if(path==='/cached'){
   res.setHeader('Content-Type','text/html;charset=utf-8');
   return res.end(`<!doctype html><meta charset="utf-8">
     <meta name="haoduoyu-shell-version" content="${'a'.repeat(64)}">
     <div id="app"><div class="shell" data-user="public-business" data-session="1"><main id="main" data-cached>离线工作台</main></div></div>
     <script>window.haoduoyuDesktop={version:1,readTodos:date=>({date,today:date,items:[]}),
       readNotes:({date,category})=>({date,category,entries:[]}),widgetTags:()=>({tags:[]})}</script>`);
 }
 const json=data=>res.end(JSON.stringify({data}));
 if(/^\/login\/[ab]$/.test(path)){
   current=path.at(-1).repeat(64);
   res.setHeader('Set-Cookie','matrix_session='+current+'; Path=/; Max-Age=7200; HttpOnly; Secure; SameSite=Strict');
   return json(true);
 }
 if(path==='/setup'){setup=true;rejected=0;return json(true)}
 if(path==='/rotate'){rotated=true;return json(true)}
 if(path==='/logout'){current='';return json(true)}
 // Drop the connection before logout can change the session. Keep the native
 // auth probe offline until the scenario reconnects this isolated account.
 if(path==='/reconnect'){authOffline=false;return json(true)}
 if(req.method==='POST' && path==='/api/v1/auth/sign-out' && u.searchParams.has('drop-before-commit')){
   authOffline=true;req.socket.destroy();return;
 }
 if(authOffline && path==='/api/v1/auth/me'){req.socket.destroy();return}
 // The server committed logout, but no response, cookie clearing or page transition reached the client.
 if(req.method==='POST' && ['/api/v1/auth/sign-out','/api/v1/auth/sign-out-everywhere','/api/v1/auth/logout'].includes(path)){
   current='';req.socket.destroy();return;
 }
 if(path==='/rejected')return json(rejected);
 if(path==='/counts')return json(counts);
 if(!current||req.headers.cookie!=='matrix_session='+current){
   if(path.endsWith('/todos')&&req.method==='POST')rejected=401;
   res.writeHead(401,{'Content-Type':'application/json'});
   return res.end(JSON.stringify({error:{code:'LOGIN_REQUIRED'}}));
 }
 const date=u.searchParams.get('date');
 const recordingScope=current[0]==='a'?'1'.repeat(64):'2'.repeat(64);
 if(path==='/api/v1/auth/me')return json({id:'public-business',username:'公开编辑',publicBusiness:true,login:true,recordingScope});
 if(/^\/api\/v1\/(recordings?|note-entries)(\/|$)/.test(path) && req.headers['x-recording-owner']!==recordingScope){
   res.writeHead(403);return res.end(JSON.stringify({error:{code:'RECORDING_OWNER_CHANGED'}}));
 }
 if(path.startsWith('/api/v1/note-entries/') && req.method==='PUT'){
   const body=JSON.parse(Buffer.concat(chunks));
   if(!body.text || body.save_id!==path.split('/').at(-1))throw Error('Wrong note contract');
   counts.notes++;return json({id:body.save_id,version:1});
 }
 if(path.endsWith('/scope'))return json({scope_only:true,complete:true,scope_id:rotated?'c'.repeat(64):'a'.repeat(64)});
 if(path.endsWith('/todos')&&req.method==='GET')return json({date,today:date,items:[
   {id:'11223344-5566-4788-9900-112233445566',text:'整理植物观察册',version:1,completed:false,deleted_at:null,date}]});
 if(path.endsWith('/todos'))return json({...JSON.parse(Buffer.concat(chunks)),version:1,completed:false,deleted_at:null});
 if(path.endsWith('/recording/process')){counts.process++;return json({transcript:'合成随手记',analysis:'观察叶脉'})}
 if(path.endsWith('/notes')){counts.notes++;return json(JSON.parse(Buffer.concat(chunks)))}
 if(path.endsWith('/recordings/enabled'))return json({enabled:true});
 if(path.endsWith('/recordings')){counts.library++;return json({version:1})}
 res.writeHead(404);res.end();
});
server.listen(443,'127.0.0.1',()=>writeFile(resolve(temp,'login-ready.txt'),'ready'));
