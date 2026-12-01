// Run on the Actions runner. Only loopback, each comparison gets a fresh IndexedDB.
import {chromium} from 'playwright';
import {createServer} from 'node:http';
import {readFile,mkdir} from 'node:fs/promises';
import {resolve,extname} from 'node:path';
import {pathToFileURL} from 'node:url';
import assert from 'node:assert/strict';
const [site,checkout,out,version]=process.argv.slice(2);
const {build}=await import(pathToFileURL(resolve(checkout,'local-ui/node_modules/esbuild/lib/main.js')).href);
const seed=await build({stdin:{contents:`
import {createLocalApi,LOCAL_DATABASE_NAME,LOCAL_SCOPE} from './api.mjs';
import {openOfflineDB} from '../offline/db.mjs';
import {beijingDay} from './common.mjs';
globalThis.seed=async()=>{
const db=await openOfflineDB({name:LOCAL_DATABASE_NAME}),api=createLocalApi({db}),date=beijingDay(Date.now());
for(const text of ['核对本周复盘指标','整理十二月的阅读笔记','安排明天的访谈'])await api('/todos',{method:'POST',body:{id:crypto.randomUUID(),date,text}});
await api('/note-entries/'+crypto.randomUUID(),{method:'PUT',body:{version:0,save_id:crypto.randomUUID(),date,category:'life',text:'散步时想到，下次访谈可以从读者的一天聊起。'}});
await db.transaction(['entities'],'readwrite',async tx=>{
  for(const [kind,value] of [
    ['review:articles',{id:'article-1',account:'V字',platform:'头条',title:'十二月访谈手记',published_at:date+'T05:00:00Z'}],
    ['review:snapshots',{id:'snapshot-1',article_id:'article-1',snapshot_date:date,reads:2680,likes:36,ctr:4.2}]
  ])await tx.put('entities',{key:JSON.stringify([LOCAL_SCOPE,kind,value.id]),scope:LOCAL_SCOPE,kind,id:value.id,value});
});
db.close();
};`,resolveDir:resolve(checkout,'local-ui/frontend/web/local')},bundle:true,write:false});
const mime={'.js':'text/javascript','.css':'text/css','.html':'text/html','.svg':'image/svg+xml','.webmanifest':'application/manifest+json'};
const server=createServer(async(req,res)=>{
  try {
    const file=new URL(req.url,'http://localhost').pathname.slice(1)||'index.html';
    if(!/^[\w.-]+$/.test(file))throw Error();
    const bytes=file==='seed.js'?seed.outputFiles[0].contents:await readFile(resolve(site,file));
    res.writeHead(200,{'Content-Type':mime[extname(file)]||'application/octet-stream'}).end(bytes);
  } catch {res.writeHead(404).end();}
});
await new Promise(done=>server.listen(0,'127.0.0.1',done));
const origin='http://127.0.0.1:'+server.address().port;
const browser=await chromium.launch();
const css=await readFile(resolve(checkout,'desktop/original-web-workbench/src/Host/DesktopWorkbench.css'),'utf8');
try {
  for(const theme of ['light','dark']){
    const context=await browser.newContext({colorScheme:theme,viewport:{width:1536,height:960},locale:'zh-CN'});
    await context.route('**/*',route=>new URL(route.request().url()).origin===origin?route.continue():route.abort());
    await context.addInitScript(css=>{const sheet=new CSSStyleSheet();sheet.replaceSync(css);document.adoptedStyleSheets=[sheet];},css);
    const page=await context.newPage();
    await page.goto(origin+'/?page=todos'); await page.addScriptTag({url:origin+'/seed.js'});await page.evaluate(()=>globalThis.seed());
    const dir=resolve(out,version,theme);await mkdir(dir,{recursive:true});
    for(const [route,name] of [['todos','today'],['notes','notes'],['review','review']]){
      await page.goto(origin+'/?page='+route);
      await page.locator('#page-content').waitFor();
      await page.getByText(route==='todos'?'核对本周复盘指标':route==='notes'?'散步时想到，下次访谈可以从读者的一天聊起。':'内容复盘',{exact:false}).first().waitFor();
      await page.evaluate(()=>document.fonts.ready);
      if(route==='review') {
        const stat=page.locator('.review-stat').first();
        await stat.waitFor();
        if(version==='after'&&theme==='dark'){
          assert.equal(await stat.evaluate(node=>getComputedStyle(node).backgroundColor),'rgb(57, 62, 70)');
        }
      }
      if(route==='todos'&&version==='after')await page.locator('.desktop-inspector h3').waitFor();
      await page.screenshot({path:dir+'/'+name+'.png',animations:'disabled'});
      if(route==='todos'){
        await page.keyboard.press('Control+k');
        if(version==='after'){
          await page.getByRole('dialog',{name:'命令面板'}).waitFor();
          await page.keyboard.press('ArrowDown');
          assert.equal(await page.evaluate(()=>document.activeElement.tagName),'BUTTON');
        }
        await page.screenshot({path:dir+'/ctrl-k.png',animations:'disabled'});await page.keyboard.press('Escape');
      }
    }
    if(version==='after'){
      await page.goto(origin+'/?page=todos');
      const row=page.locator('.daily-todo-row').first();
      await row.click({button:'right'});
      await page.getByRole('menuitem',{name:'修改文字'}).waitFor();
      await page.keyboard.press('Escape');
      await page.setViewportSize({width:900,height:800});
      await row.getByRole('button',{name:'详情'}).click();
      await page.locator('.desktop-inspector').getByRole('button',{name:'返回列表'}).click();
      await row.waitFor();
    }
    await context.close();
  }
} finally {await browser.close();server.close();}
