// Website and desktop run their own built entry points with separate browser storage.
import {chromium} from 'playwright';
import {PNG} from 'pngjs';
import {readFile,writeFile,mkdir} from 'node:fs/promises';
import {resolve,extname} from 'node:path';
import assert from 'node:assert/strict';
import {build} from '../../local-ui/node_modules/esbuild/lib/main.js';
import {comparisonFixture} from './fixture.mjs';

const [site,website,out]=process.argv.slice(2);
const fixture=await comparisonFixture(website);
const seed=await build({entryPoints:['desktop/screenshots/seed.mjs'],bundle:true,write:false});
const hostCSS=await readFile('desktop/original-web-workbench/src/Host/DesktopWorkbench.css','utf8');
const browser=await chromium.launch({args:['--disable-gpu','--force-color-profile=srgb','--num-raster-threads=1']});
const mime={'.js':'text/javascript','.css':'text/css','.html':'text/html','.svg':'image/svg+xml','.webmanifest':'application/manifest+json'};
const errors=[],results=[];
async function session(theme,desktop){
  const context=await browser.newContext({colorScheme:theme,viewport:{width:1440,height:960},
    locale:'zh-CN',timezoneId:'Asia/Shanghai',serviceWorkers:'block'});
  const origin=desktop?'https://haoduoyu.original-ui.invalid':'https://website.test';
  await context.route('**/*',async route=>{
    const req=route.request(),url=new URL(req.url());
    if(url.origin!==origin)return route.abort();
    if(url.pathname.startsWith('/api/v1/')){
      if(desktop)throw Error('Unexpected desktop network call '+url.pathname);
      const response=await fixture.respond(url.pathname.slice(7)+url.search,req.method(),req.postDataJSON()??undefined,req.headers());
      return route.fulfill({status:response.status,contentType:'application/json',body:await response.text()});
    }
    if(url.pathname==='/seed.html')return route.fulfill({contentType:'text/html',body:'<!doctype html><html></html>'});
    const file=url.pathname.slice(1)||'index.html';
    if(!/^[\w.-]+$/.test(file))return route.abort();
    try {await route.fulfill({contentType:mime[extname(file)]||'application/octet-stream',
      body:await readFile(resolve(desktop?site:resolve(website,'public'),file))});}
    catch {return route.fulfill({status:404,body:''});}
  });
  if(desktop){
    await context.exposeBinding('workspaceRead',async(_,{scope,method,path,body})=>{
      assert.equal(scope,fixture.data.scope);
      const res=await fixture.respond(path,method,method==='GET'?undefined:body,{'X-Public-Business':'1'});
      const json=await res.json();return res.ok?{data:json.data}:{status:res.status,code:json.error.code};
    });
    await context.addInitScript(css=>{
      const sheet=new CSSStyleSheet();sheet.replaceSync(css);document.adoptedStyleSheets=[sheet];
      const bridge=new EventTarget();bridge.postMessage=async message=>{
        if(message==='app-refresh')window.dispatchEvent(new Event('test-refresh-request'));
        if(!Array.isArray(message)||message[0]!=='workspace-edit')return;
        const [,id,scope,method,path,body]=message;
        const result=await window.workspaceRead({scope,method,path,body});
        bridge.dispatchEvent(new MessageEvent('message',{data:{kind:'workspace-result',id,result}}));
      };
      (window.chrome??={}).webview=bridge;
      window.__haoduoyuDesktopTodoSync=window.__haoduoyuDesktopVoice=window.__haoduoyuDesktopNoteSuggestions=true;
    },hostCSS);
  }
  const page=await context.newPage();
  page.setDefaultTimeout(9000);
  page.on('pageerror',e=>errors.push([theme,desktop?'desktop':'website',e.message]));
  await page.clock.setFixedTime(new Date(fixture.now));
  if(desktop){await page.goto(origin+'/seed.html');await page.addScriptTag({content:seed.outputFiles[0].text});
    await page.evaluate(data=>window.seedDesktop(data),fixture.data);}
  return {context,page,origin};
}
// Subpixel coverage is only meaningful along the boundary of a rounded DOM box.
function onRoundedEdge(x,y,layout){
  return layout.some(([,left,top,width,height,,,,radius])=>{
    const r=Math.min(parseFloat(radius),width/2,height/2);
    if(!r)return false;
    const dx=Math.min(x-left,left+width-x),dy=Math.min(y-top,top+height-y);
    return dx>=-2 && dy>=-2 && dx<=r+2 && dy<=r+2 && Math.abs(Math.hypot(r-dx,r-dy)-r)<=2;
  });
}
function compare(left,right,layout){
  const a=PNG.sync.read(left),b=PNG.sync.read(right);
  assert.equal(a.width,b.width);assert.equal(a.height,b.height);
  const pair=new PNG({width:a.width*2,height:a.height});
  PNG.bitblt(a,pair,0,0,a.width,a.height,0,0);PNG.bitblt(b,pair,0,0,b.width,b.height,a.width,0);
  let differences=0,maxChannelDelta=0,offEdgePixels=0;
  for(let i=0;i<a.data.length;i+=4){
    let delta=0;
    for(let channel=0;channel<4;channel++)delta=Math.max(delta,Math.abs(a.data[i+channel]-b.data[i+channel]));
    if(delta){
      differences++;maxChannelDelta=Math.max(maxChannelDelta,delta);
      if(!onRoundedEdge((i/4)%a.width+0.5,Math.floor(i/4/a.width)+0.5,layout))offEdgePixels++;
    }
  }
  return {image:PNG.sync.write(pair),differences,maxChannelDelta,offEdgePixels};
}
try{
  for(const theme of ['light','dark']){
    const dir=resolve(out,theme);await mkdir(dir,{recursive:true});
    const sessions=[await session(theme,false),await session(theme,true)];
    for(const [route,marker] of [['todos','核对本周复盘指标'],['notes','晨间读完了采访稿'],['ideas','梳理下一期访谈的大纲'],
      ['ai-reports','整理了访谈提纲'],['review','.review-stat']]){
      const images=[],layouts=[],texts=[];
      for(const [i,{page,origin}] of sessions.entries()){
        await page.bringToFront();await page.goto(origin+'/?page='+route);
        try {
          if(route==='ai-reports')await page.getByRole('button',{name:'日报',exact:true}).click();
          const locator=marker.startsWith('.')?page.locator(marker):page.getByText(marker,{exact:false}).filter({visible:true});
          await locator.first().waitFor();
          if(route==='ai-reports')await page.getByText('历史周报',{exact:true}).waitFor();
          if(route==='todos')await page.locator('input[type=checkbox]:checked').first().waitFor({state:'attached'});
          if(route==='notes')await page.locator('#daily-score-status').waitFor({state:'attached'});
        }catch(e){errors.push([theme,route,i?'desktop':'website',String(e)]);}
        await page.evaluate(()=>document.fonts.ready);
        await page.mouse.move(0,0);
        // Paint both final viewports from a fresh layout after their independent data loads.
        await page.setViewportSize({width:1441,height:960});await page.setViewportSize({width:1440,height:960});
        await page.waitForTimeout(500);
        texts.push(await page.locator('body').innerText());
        // Keep the true website/desktop images. Normalize only the outer frame in a separate
        // reference capture when checking for unintended page-content changes.
        if(i===0){
          await writeFile(resolve(dir,route+'-website.png'),await page.screenshot({animations:'disabled',caret:'hide'}));
          await page.addStyleTag({content:hostCSS});await page.evaluate(()=>document.fonts.ready);
        }
        layouts.push(await page.evaluate(()=>Array.from(document.querySelectorAll('#app *'))
          .filter(el=>el.checkVisibility() && el.getBoundingClientRect().width && el.getBoundingClientRect().height)
          .map(el=>{
            const r=el.getBoundingClientRect(),s=getComputedStyle(el);
            return [el.tagName,r.x,r.y,r.width,r.height,s.color,s.backgroundColor,s.font,s.borderRadius,s.boxShadow];
          })));
        await writeFile(resolve(dir,route+(i?'-desktop':'-website')+'.txt'),texts[i]);
        images.push(await page.screenshot({animations:'disabled',caret:'hide'}));
      }
      const {differences,maxChannelDelta,offEdgePixels}=compare(...images,layouts[0]);
      const rawSite=await readFile(resolve(dir,route+'-website.png'));
      const rawPair=new PNG({width:2880,height:960});
      for(const [i,bytes] of [rawSite,images[1]].entries()){
        const p=PNG.sync.read(bytes);PNG.bitblt(p,rawPair,0,0,p.width,p.height,i*p.width,0);
      }
      const image=PNG.sync.write(rawPair);
      const sameLayout=JSON.stringify(layouts[0])===JSON.stringify(layouts[1]),sameText=texts[0]===texts[1];
      results.push({theme,route,differences,maxChannelDelta,offEdgePixels,sameLayout,sameText});
      if(!sameLayout)await writeFile(resolve(dir,route+'-layout.json'),JSON.stringify(layouts,null,2));
      await writeFile(resolve(dir,route+'.png'),image);
      console.log(theme,route,differences,'differing pixels');
    }
    const {page}=sessions[1];
    await page.keyboard.press('Control+1');
    await page.locator('#site-nav .nav-item.active[data-nav=todos]').waitFor();
    await page.keyboard.press('Control+n');
    assert.equal(await page.locator('#todo-text').evaluate(el=>el===document.activeElement),true);
    await page.locator('#todo-text').fill('合成的未提交草稿');
    await page.evaluate(()=>{window.addEventListener('test-refresh-request',()=>window.refreshAcknowledged=true,{once:true});});
    await page.locator('#page-header h1').click();
    for (const chord of ['F5','Control+r','Control+1','Control+2','Control+3','Control+4','Control+5','Control+n','Control+Shift+n']) {
      await page.keyboard.press(chord);
      assert.equal(await page.locator('#todo-text').inputValue(),'合成的未提交草稿',chord);
      await page.locator('#site-nav .nav-item.active[data-nav=todos]').waitFor();
    }
    assert.equal(await page.evaluate(()=>Boolean(window.refreshAcknowledged)),false);
    await page.locator('#todo-text').fill('');
    await page.keyboard.press('F5');
    assert.equal(await page.evaluate(()=>window.refreshAcknowledged),true);
    await page.keyboard.press('Control+Shift+n');
    await page.waitForFunction(()=>document.activeElement?.matches('#notes-active-entry textarea'));
    await page.keyboard.press('Control+3');
    await page.locator('#site-nav .nav-item.active[data-nav=ideas]').waitFor();
    await page.keyboard.press('Control+4');
    await page.locator('#site-nav .nav-item.active[data-nav=ai-reports]').waitFor();
    await page.keyboard.press('Control+5');
    await page.locator('#site-nav .nav-item.active[data-nav=review]').waitFor();
    await page.keyboard.press('Control+k');
    const dialog=page.getByRole('dialog',{name:'命令面板'});
    await dialog.getByRole('searchbox').fill('Windows 设置');await page.keyboard.press('Enter');
    await page.getByRole('dialog',{name:'Windows 设置'}).waitFor();
    await page.keyboard.press('Escape');assert.equal(await page.getByRole('dialog').count(),0);
    await page.goto(sessions[1].origin+'/?page=todos');
    const row=page.locator('.daily-todo-row').filter({hasText:'核对本周复盘指标'});
    await row.getByRole('button',{name:'事项操作'}).click();
    await page.getByText('修改文字',{exact:true}).click();
    await page.getByLabel('待办内容',{exact:true}).fill('本机保留的待办原文');
    await page.getByRole('dialog').getByRole('button',{name:'保存',exact:true}).click();
    const edited=page.locator('.daily-todo-row').filter({hasText:'本机保留的待办原文'});
    const id=await edited.getAttribute('data-id');
    await page.addScriptTag({content:seed.outputFiles[0].text});
    await page.evaluate(id=>window.seedConflict(id),id);
    const conflict=page.getByRole('dialog',{name:'待办同步冲突'});
    await conflict.getByText('本机保留的待办原文',{exact:true}).waitFor();
    await conflict.getByText('网站保留的另一份原文',{exact:true}).waitFor();
    await conflict.getByRole('button',{name:'用线上'}).click();
    await page.getByText('网站保留的另一份原文',{exact:true}).waitFor();
    for(const {context} of sessions)await context.close();
  }
  await writeFile(resolve(out,'comparison.json'),JSON.stringify({website:'left',desktop:'right',results,errors},null,2));
  assert.deepEqual(errors,[]);
  // Chromium can round individual color channels differently along antialiased glass edges.
  // Keep the raw PNGs, pixel counts and largest delta, with exact geometry, styles and copy.
  assert.ok(results.every(r=>r.sameLayout && r.sameText && !r.offEdgePixels && r.differences<=32 && r.maxChannelDelta<255*0.01),
    'Website and desktop differ; inspect the paired PNGs, text and layout.');
}finally{await browser.close();await fixture.dispose();}
