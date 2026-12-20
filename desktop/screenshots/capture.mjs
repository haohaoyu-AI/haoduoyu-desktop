// Website and desktop run their own built entry points with separate browser storage.
import {chromium} from 'playwright';
import {PNG} from 'pngjs';
import {readFile,writeFile,mkdir} from 'node:fs/promises';
import {resolve,extname} from 'node:path';
import assert from 'node:assert/strict';
import {build} from '../../local-ui/node_modules/esbuild/lib/main.js';
import {comparisonFixture} from './fixture.mjs';
import {exerciseDeferredSpeech} from './speech-lifecycle.mjs';

const [site,website,out]=process.argv.slice(2);
const fixture=await comparisonFixture(website);
// Both renderers use the same immutable review data. Read the actual isolated
// Worker once, before timing page loads, just as for the seeded daily reports.
const reviewPath='/review/ai?account='+encodeURIComponent('V字');
const review=await fixture.respond(reviewPath,'GET',undefined,{'X-Public-Business':'1'});
assert.ok(review.ok,'Cannot read the isolated review fixture: '+review.status);
const reviewBody=await review.text();
assert.ok(JSON.parse(reviewBody).data);
function respond(path,method,body,headers){
  if(method==='GET' && path===reviewPath)return new Response(reviewBody,{headers:{'Content-Type':'application/json'}});
  return fixture.respond(path,method,body,headers);
}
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
      const response=await respond(url.pathname.slice(7)+url.search,req.method(),req.postDataJSON()??undefined,req.headers());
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
      const res=await respond(path,method,method==='GET'?undefined:body,{'X-Public-Business':'1'});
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
      window.__haoduoyuDesktopLocalSpeech=window.__haoduoyuDesktopTodoSync=window.__haoduoyuDesktopVoice=window.__haoduoyuDesktopNoteSuggestions=true;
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
// Compare the page content against the untouched website at its actual available inner width.
// The separately saved raw pairs retain the different window surrounds at the same screen size.
async function contentLayout(page) {
  return page.locator('#main').evaluate(main => {
    const origin=main.getBoundingClientRect();
    return [main,...main.querySelectorAll('*')].filter(el=>el.checkVisibility() && el.getBoundingClientRect().width && el.getBoundingClientRect().height)
      .map(el=>{
        const r=el.getBoundingClientRect(),s=getComputedStyle(el);
        // Chromium resolves CSS layout on a 1/64 px grid. SVG transforms can differ by
        // a floating-point ULP when the same shape is painted at another window origin.
        const layoutUnit=n=>Math.round(n*64)/64;
        return {tag:el.tagName,x:layoutUnit(r.x-origin.x),y:layoutUnit(r.y-origin.y),w:layoutUnit(r.width),h:layoutUnit(r.height),color:s.color,
          background:s.backgroundColor,image:s.backgroundImage,font:s.font,shadow:s.boxShadow,border:s.borderColor,
          radius:el.matches('.daily-todo-row')?'straight desktop divider':s.borderRadius};
      });
  });
}
async function interactiveStyles(page,route) {
  const styles=selector=>page.locator(selector).first().evaluate(async el=>{
    // Focus uses the website's animated border and background. Compare the settled style.
    await Promise.all(el.getAnimations().filter(a=>a instanceof CSSTransition).map(a=>a.finished));
    const s=getComputedStyle(el);
    return {background:s.backgroundColor, outline:s.outline, offset:s.outlineOffset, shadow:s.boxShadow, border:s.borderColor};
  });
  if(route==='todos'){
    const due='#todo-due .todo-due-row:not(.is-over)',late='#todo-due .todo-due-row.is-over';
    await page.locator(due).first().waitFor();await page.locator(late).first().waitFor();
    await page.locator('#todo-text').focus();
    const result={due:await styles(due),late:await styles(late),focus:await styles('#todo-text')};
    assert.notEqual(result.due.background,result.late.background,'due and overdue cues must be distinguishable');
    return result;
  }
  if(route==='notes'){
    await page.locator('[data-notes-action=new]:visible').click();
    const field='#notes-active-entry textarea';
    await page.locator(field).first().focus();
    return {focus:await styles(field)};
  }
  return {};
}
try{
  for(const theme of ['light','dark']){
    const dir=resolve(out,theme);await mkdir(dir,{recursive:true});
    const sessions=[await session(theme,false),await session(theme,true)];
    for(const [route,marker] of [['todos','核对本周复盘指标'],['notes','晨间读完了采访稿'],['ideas','梳理下一期访谈的大纲'],
      ['ai-reports','整理了访谈提纲'],['review','.review-stat']]){
      const images=[],layouts=[],texts=[],states=[];
      let innerWidth;
      for(const [i,{page,origin}] of sessions.entries()){
        await page.bringToFront();await page.goto(origin+'/?page='+route);
        try {
          if(route==='ai-reports')await page.getByRole('button',{name:'日报',exact:true}).click();
          const locator=marker.startsWith('.')?page.locator(marker):page.getByText(marker,{exact:false}).filter({visible:true});
          await locator.first().waitFor();
          if(route==='ai-reports'){
            // The current site keeps the weekly tab but no longer has the footer.
            const reports=page.locator('#ai-reports');
            await reports.locator('[data-ai-daily-tab=reports][aria-pressed=true]').waitFor();
            await reports.getByRole('button',{name:'周报',exact:true}).waitFor();
            await reports.locator('#ai-report-list').getByText('合成日报：整理了访谈提纲。',{exact:true}).waitFor();
            // The reminder request can finish after the report list, especially on a cold runner.
            await reports.locator('#ai-reminder-list .ai-decision-done').waitFor();
            // The provenance-pinned pair still renders an asynchronous archive.
            // Never compare two loading placeholders, or accept an error as ready.
            const archive=reports.locator('#ai-experiments');
            if(await archive.count())await archive.locator('.review-weekly-page > details > summary').waitFor();
          }
          if(route==='todos')await page.locator('input[type=checkbox]:checked').first().waitFor({state:'attached'});
          if(route==='notes')await page.locator('#daily-score-status').waitFor({state:'attached'});
        }catch(e){errors.push([theme,route,i?'desktop':'website',String(e)]);}
        await page.evaluate(()=>document.fonts.ready);
        await page.mouse.move(0,0);
        // Paint both final viewports from a fresh layout after their independent data loads.
        await page.setViewportSize({width:1441,height:960});await page.setViewportSize({width:1440,height:960});
        await page.waitForTimeout(500);
        texts.push(await page.locator('body').innerText());
        const image=await page.screenshot({animations:'disabled',caret:'hide'});
        images.push(PNG.sync.read(image));
        await writeFile(resolve(dir,route+(i?'-desktop':'-website')+'.txt'),texts[i]);
        if(i===0){
          await writeFile(resolve(dir,route+'-website.png'),image);
          innerWidth=await page.locator('.shell').evaluate(el=>el.clientWidth);
        }else{
          await page.setViewportSize({width:innerWidth,height:960});
          await page.waitForTimeout(220);
        }
        layouts.push(await contentLayout(page));
        states.push(await interactiveStyles(page,route));
        if(route==='todos'||route==='notes')await writeFile(resolve(dir,route+'-focus-'+(i?'desktop':'website')+'.png'),await page.screenshot({animations:'disabled',caret:'hide'}));
        if(i===1)await page.setViewportSize({width:1440,height:960});
      }
      const pair=new PNG({width:2880,height:960});
      images.forEach((img,i)=>PNG.bitblt(img,pair,0,0,img.width,img.height,i*img.width,0));
      const image=PNG.sync.write(pair);
      const sameLayout=JSON.stringify(layouts[0])===JSON.stringify(layouts[1]),sameText=texts[0]===texts[1];
      const sameInteractiveStyles=JSON.stringify(states[0])===JSON.stringify(states[1]);
      results.push({theme,route,innerWidth,sameLayout,sameText,sameInteractiveStyles,states});
      if(!sameLayout)await writeFile(resolve(dir,route+'-layout.json'),JSON.stringify(layouts,null,2));
      await writeFile(resolve(dir,route+'.png'),image);
      console.log(theme,route,{sameLayout,sameText,sameInteractiveStyles});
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
    await page.locator('#main .review-stat').first().waitFor();
    // Model an ordinary review form without a local draft journal. The actual page and
    // shortcuts remain active, so replacing its DOM would destroy this form.
    await page.locator('#main').evaluate(main=>{
      const field=document.createElement('textarea');
      field.id='fixture-review-edit';
      main.append(field);
    });
    const reviewField=page.locator('#fixture-review-edit');
    await reviewField.fill('复盘中还没有提交的文字');
    await page.locator('#page-header h1').click();
    assert.ok(await page.evaluate(()=>window.haoduoyuDesktopClose.snapshot().some(e=>!e.journaled && e.text==='复盘中还没有提交的文字')));
    for (const chord of ['F5','Control+r','Control+1','Control+2','Control+3','Control+4','Control+5','Control+n','Control+Shift+n']) {
      await page.keyboard.press(chord);
      assert.equal(await reviewField.inputValue(),'复盘中还没有提交的文字',chord);
    }
    await reviewField.fill('');
    await page.keyboard.press('Control+k');
    const dialog=page.getByRole('dialog',{name:'命令面板'});
    const commandSearch=dialog.getByRole('searchbox');
    // The unfiltered palette already contains Windows settings. Let its
    // animation-frame focus handlers finish before exercising keyboard selection.
    await page.waitForFunction(()=>document.activeElement?.matches('#desktop-command-query'));
    await commandSearch.fill('Windows 设置');
    await dialog.locator('#desktop-command-list > button:only-child').waitFor();
    await dialog.getByRole('button',{name:'Windows 设置',exact:true}).waitFor();
    assert.equal(await commandSearch.evaluate(input=>document.activeElement===input),true);
    await commandSearch.press('Enter');
    const settings=page.getByRole('dialog',{name:'Windows 设置'});
    await settings.waitFor({timeout:20000});
    const speech=settings.getByRole('region',{name:'语音识别方式'});
    await speech.getByRole('radio',{name:/本地/}).waitFor({timeout:20000});
    assert.ok(await speech.getByRole('radio',{name:/本地/}).isChecked());
    await speech.getByRole('radio',{name:/云端/}).check();
    assert.equal(await page.evaluate(()=>localStorage.getItem('haoduoyu.desktop.speechMode')),'cloud');
    await speech.getByRole('radio',{name:/本地/}).check();
    assert.equal(await page.evaluate(()=>localStorage.getItem('haoduoyu.desktop.speechMode')),null);
    await writeFile(resolve(dir,'windows-speech-settings.png'),await settings.screenshot({animations:'disabled'}));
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
  const deferred=[];
  for(const mode of ['local','cloud']){
    const fresh=await session('light',true);
    try { deferred.push(await exerciseDeferredSpeech(fresh,mode)); }
    finally { await fresh.context.close(); }
  }
  await writeFile(resolve(out,'speech-composition-hide.json'),JSON.stringify(deferred,null,2));
  assert.ok(deferred.every(result=>result.preserved),'Host stop must discard all unseen recognition text still waiting for compositionend: '+JSON.stringify(deferred));
  assert.deepEqual(errors,[]);
  assert.ok(results.every(r=>r.sameLayout && r.sameText && r.sameInteractiveStyles),
    'Desktop content diverges from the original website. Inspect comparison.json and the raw pairs.');
}finally{await browser.close();await fixture.dispose();}
