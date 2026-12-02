// Only used by the ephemeral Windows runner. Both shell versions use one synthetic Worker/D1.
import {createServer} from 'node:https';
import {readFile, writeFile, access} from 'node:fs/promises';
import {resolve, basename} from 'node:path';
import {comparisonFixture} from './fixture.mjs';

const [site, oldPublic, temp] = process.argv.slice(2);
if (process.env.GITHUB_ACTIONS !== 'true') throw Error('Windows CI fixture only');
const app = await comparisonFixture(site);
const types = {js:'text/javascript', html:'text/html', css:'text/css', json:'application/json',
  webmanifest:'application/manifest+json', svg:'image/svg+xml', png:'image/png'};
const server = createServer({pfx: await readFile(resolve(temp,'website-test.pfx')), passphrase:'runner-fixture'}, async (req,res)=>{
  try {
    if (await access(resolve(temp,'website-offline')).then(()=>true,()=>false)) { req.socket.destroy(); return; }
    const url = new URL(req.url, 'https://haoduoyu.xyz');
    if (req.headers.host !== 'haoduoyu.xyz') {res.writeHead(403).end();return;}
    if (url.pathname.startsWith('/api/v1/')) {
      const chunks=[];
      for await (const part of req) chunks.push(part);
      const result=await app.respond(url.pathname.slice(7)+url.search,req.method,
        chunks.length?JSON.parse(Buffer.concat(chunks).toString()):undefined,req.headers);
      res.writeHead(result.status,{'content-type':'application/json'}).end(Buffer.from(await result.arrayBuffer()));
      return;
    }
    const name=url.pathname==='/'?'index.html':basename(url.pathname);
    if(url.pathname!=='/' && url.pathname!=='/'+name) {res.writeHead(404).end();return;}
    const next=(await readFile(resolve(temp,'website-version.txt'),'utf8')).trim()==='B';
    const bytes=await readFile(resolve(next?resolve(site,'public'):oldPublic,name));
    res.writeHead(200,{'content-type':types[name.split('.').pop()]||'text/plain','cache-control':'no-store'}).end(bytes);
  } catch {res.writeHead(503).end();}
});
server.listen(443,'127.0.0.1',()=>writeFile(resolve(temp,'website-ready.txt'),'ready'));
