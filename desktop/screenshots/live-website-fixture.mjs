// Only used by the ephemeral Windows runner. Both shell versions use one synthetic Worker/D1.
import {createServer} from 'node:https';
import {appendFile, readFile, writeFile, access, readdir} from 'node:fs/promises';
import {pathToFileURL} from 'node:url';
import {resolve, basename} from 'node:path';
import {comparisonFixture} from './fixture.mjs';

const [site, oldPublic, temp] = process.argv.slice(2);
if (process.env.GITHUB_ACTIONS !== 'true') throw Error('Windows CI fixture only');
const app = await comparisonFixture(site);
// One old widget note already reached the site under another device's id.
const existingId='deed0000-0000-4000-8000-000000000002';
const today=new Date(Date.now()+8*3600000).toISOString().slice(0,10);
const yearPrefix=today.startsWith('2026-')?'':'2026年';
const existing=await app.respond('/note-entries/'+existingId,'PUT',{version:0,save_id:existingId,date:today,
  category:'life',text:`【${yearPrefix}12月3日补记】合成挂件记录`,labels:['生活']},{'X-Note-Labels-Version':'3','X-Public-Business':'1'});
if(!existing.ok)throw Error('Could not seed matching historical widget note: '+existing.status);
const {buildServiceWorkerAssets,shellAssetPaths}=await import(pathToFileURL(resolve(site,'scripts/service-worker-build.mjs')));
const fixtureAssets={};
const names=await readdir(resolve(site,'public'));
for(const name of names.filter(name=>name.endsWith('.css')||name==='skin-init.js'||shellAssetPaths.includes('/'+name)))
  fixtureAssets['/'+name]=await readFile(resolve(site,'public',name));
fixtureAssets['/app.js']=Buffer.from("document.body.textContent='合成故障：网站启动未完成'");
const broken=buildServiceWorkerAssets({indexHtml:await readFile(resolve(site,'public/index.html'),'utf8'),
  swSource:await readFile(resolve(site,'public/sw.js'),'utf8'),assets:fixtureAssets});
const types = {js:'text/javascript', html:'text/html', css:'text/css', json:'application/json',
  webmanifest:'application/manifest+json', svg:'image/svg+xml', png:'image/png'};
const server = createServer({pfx: await readFile(resolve(temp,'website-test.pfx')), passphrase:'runner-fixture'}, async (req,res)=>{
  try {
    if (await access(resolve(temp,'website-offline')).then(()=>true,()=>false)) { req.socket.destroy(); return; }
    const url = new URL(req.url, 'https://haoduoyu.xyz');
    if (req.headers.host !== 'haoduoyu.xyz') {res.writeHead(403).end();return;}
    // The pinned pre-login website fixture has no #422 gateway. Layer its signed response
    // over the same isolated D1 without ever forwarding the synthetic login to the Worker.
    const recordingScope='3'.repeat(64),cookie='matrix_session='+'e'.repeat(64);
    if(url.pathname==='/')res.setHeader('Set-Cookie',cookie+'; Path=/; Max-Age=7200; HttpOnly; Secure; SameSite=Strict');
    if(url.pathname==='/api/v1/auth/me' && req.headers.cookie?.includes(cookie)){
      res.writeHead(200,{'content-type':'application/json','cache-control':'no-store'}).end(JSON.stringify({
        data:{id:'public-business',username:'公开编辑',publicBusiness:true,login:true,recordingScope}
      }));return;
    }
    if(req.headers['x-recording-owner'] && (req.headers['x-recording-owner']!==recordingScope || !req.headers.cookie?.includes(cookie))){
      res.writeHead(403).end();return;
    }
    if(url.pathname==='/api/v1/speech/transcribe'){
      if(req.method!=='POST' || req.headers['x-recording-owner']!==recordingScope ||
         req.headers['content-type']!=='audio/mpeg'){res.writeHead(400).end();return;}
      let length=0;
      for await(const chunk of req)length+=chunk.length;
      await appendFile(resolve(temp,'speech-trace'),'audio\n');
      const mode=await readFile(resolve(temp,'reject-widget-note.speech'),'utf8').catch(()=>'');
      if(mode==='offline'){res.writeHead(503).end();return;}
      if(mode==='silent'){res.writeHead(200,{'content-type':'application/json'}).end(JSON.stringify({data:{text:'  '}}));return;}
      if(!length){res.writeHead(400).end();return;}
      res.writeHead(200,{'content-type':'application/json'}).end(JSON.stringify({data:{text:'合成语音：下次带上速写本'}}));
      return;
    }
    delete req.headers.cookie;
    if (url.pathname.startsWith('/api/v1/')) {
      if(req.method==='PUT' && url.pathname.startsWith('/api/v1/todo-tags/') &&
        await access(resolve(temp,'reject-widget-tag')).then(()=>true,()=>false)) {
        res.writeHead(400,{'content-type':'application/json'}).end(JSON.stringify({error:{code:'VALIDATION_ERROR',message:'合成标签不可用'}}));
        return;
      }
      if(req.method==='PUT' && url.pathname.startsWith('/api/v1/note-entries/') &&
        await access(resolve(temp,'reject-widget-note')).then(()=>true,()=>false)) {
        await appendFile(resolve(temp,'speech-trace'),'rejected\n');
        res.writeHead(503,{'content-type':'application/json'}).end(JSON.stringify({error:{code:'FIXTURE_UNAVAILABLE'}}));
        return;
      }
      const chunks=[];
      for await (const part of req) chunks.push(part);
      if(req.method==='PUT' && url.pathname.startsWith('/api/v1/note-entries/')){
        const note=JSON.parse(Buffer.concat(chunks).toString());
        if(note.text==='合成语音：下次带上速写本'){
          if(note.save_id===await readFile(resolve(temp,'reject-widget-note.speech'),'utf8').catch(()=>'')){
            await appendFile(resolve(temp,'speech-trace'),'conflict '+note.save_id+'\n');
            res.writeHead(409,{'content-type':'application/json'}).end('{}');return;
          }
          await appendFile(resolve(temp,'speech-trace'),note.save_id+' '+note.date+'\n');
          if(note.date!==new Date(Date.now()+8*3600000).toISOString().slice(0,10)){
            res.writeHead(400,{'content-type':'application/json'}).end(JSON.stringify({error:{code:'NOTES_TODAY_ONLY'}}));
            return;
          }
        }
      }
      const result=await app.respond(url.pathname.slice(7)+url.search,req.method,
        chunks.length?JSON.parse(Buffer.concat(chunks).toString()):undefined,req.headers);
      res.writeHead(result.status,{'content-type':'application/json'}).end(Buffer.from(await result.arrayBuffer()));
      return;
    }
    const name=url.pathname==='/'?'index.html':basename(url.pathname);
    if(url.pathname!=='/' && url.pathname!=='/'+name) {res.writeHead(404).end();return;}
    const version=(await readFile(resolve(temp,'website-version.txt'),'utf8')).trim();
    const bad=version==='C'?({'index.html':broken.indexHtml,'app.js':fixtureAssets['/app.js'],'sw.js':broken.swSource})[name]:null;
    const bytes=bad??await readFile(resolve(version==='A'?oldPublic:resolve(site,'public'),name));
    res.writeHead(200,{'content-type':types[name.split('.').pop()]||'text/plain','cache-control':'no-store'}).end(bytes);
  } catch {res.writeHead(503).end();}
});
server.listen(443,'127.0.0.1',()=>writeFile(resolve(temp,'website-ready.txt'),'ready'));
