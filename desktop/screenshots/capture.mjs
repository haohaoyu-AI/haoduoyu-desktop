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
let at=Date.parse('2026-12-01T01:20:00Z');
const db=await openOfflineDB({name:LOCAL_DATABASE_NAME}),api=createLocalApi({db,now:()=>at}),date=beijingDay(at);
for(const text of ['核对本周复盘指标','整理十二月的阅读笔记','安排明天的访谈']){at+=1000;await api('/todos',{method:'POST',body:{id:crypto.randomUUID(),date,text}});}
const finished=await api('/todos',{method:'POST',body:{id:crypto.randomUUID(),date,text:'汇总本周的讨论记录'}});
await api('/todos/'+finished.id,{method:'PATCH',body:{version:finished.version,completed:true}});
const first=(await api('/todos?date='+date)).items.find(row=>row.text==='核对本周复盘指标');
await api('/todos/'+first.id+'/note',{method:'PATCH',body:{version:first.version,note:'0/3 次 · 核对阅读量、收藏和访谈反馈。'}});
await api('/note-entries/'+crypto.randomUUID(),{method:'PUT',body:{version:0,save_id:crypto.randomUUID(),date,category:'life',text:'晨间读完了上周的采访稿，圈出三处想追问的细节。'}});
at=Date.parse('2026-12-01T08:43:00Z');
await api('/note-entries/'+crypto.randomUUID(),{method:'PUT',body:{version:0,save_id:crypto.randomUUID(),date,category:'life',text:'散步时想到，下次访谈可以从读者的一天聊起。'}});
const dated=(await api('/todos?date='+date)).items;
await db.transaction(['entities','meta'],'readwrite',async tx=>{
  for(const row of dated.filter(row=>row.text!=='安排明天的访谈'))
    await tx.put('meta',{key:JSON.stringify([LOCAL_SCOPE,'desktop-auto-todos-v1','row',row.id]),value:{through:row.version,server:row}});
  for(const [kind,value] of [
    ['note_entry',{id:'a455fd32-ca3e-44fe-ad71-bc3c04a2f7ad',date,category:'work',text:'梳理下一期访谈的大纲',labels:['想法池'],created_at:new Date(at).toISOString(),updated_at:new Date(at).toISOString(),version:1}],
    ['work-reminder',{id:'example-work',date,source_key:'grok',summary:'## 待你拍板\\n- 是否确认下周访谈时间？',version:1,created_at:new Date(at).toISOString()}],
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
    const errors=[];page.on('pageerror',e=>errors.push(e.message));
    await page.clock.setFixedTime(new Date('2026-12-01T09:00:00Z'));
    await page.goto(origin+'/?page=todos');await page.addScriptTag({url:origin+'/seed.js'});await page.evaluate(()=>globalThis.seed());
    const dir=resolve(out,version,theme);await mkdir(dir,{recursive:true});
    async function checkContrast(selector) {
      const ratio=await page.locator(selector).first().evaluate(node=>{
        const luminance=rgb=>{
          const channels=rgb.match(/[0-9.]+/g).slice(0,3).map(Number).map(v=>{
            const s=v/255;return s<=.04045?s/12.92:((s+.055)/1.055)**2.4;
          });
          return channels[0]*.2126+channels[1]*.7152+channels[2]*.0722;
        };
        let bg=node;
        while(bg && getComputedStyle(bg).backgroundColor==='rgba(0, 0, 0, 0)')bg=bg.parentElement;
        const x=luminance(getComputedStyle(node).color),y=luminance(getComputedStyle(bg).backgroundColor);
        return (Math.max(x,y)+.05)/(Math.min(x,y)+.05);
      });
      assert.ok(ratio>=4.5,selector+' contrast '+ratio);
    }
    const shot=name=>page.screenshot({path:dir+'/'+name+'.png',animations:'disabled'});
    await page.addInitScript(()=>{
      if(new URL(location.href).searchParams.get('page')!=='review')return;
      const bridge=new EventTarget(),scope='a'.repeat(64),articleId='example-article',reportId='example-report';
      const draftKey=JSON.stringify(['desktop-review-draft',scope,'daily',articleId,'2026-12-01']);
      localStorage.setItem(draftKey,JSON.stringify({values:{reads:'99127'}}));
      window.dailyMetricTest={draftKey,calls:[]};
      bridge.postMessage=message=>{
        if(!Array.isArray(message)||message[0]!=='workspace-edit')return;
        const [,id,,method,path]=message;
        window.dailyMetricTest.calls.push([method,path]);
        let data;
        if(path==='/workbench-snapshot/scope')data={scope_id:scope};
        else if(path.startsWith('/articles?'))data=[{id:articleId,account_id:'example',title:'合成文章'}];
        else if(path.startsWith('/daily-metrics?'))data=[{account_id:'example',article_id:articleId,metrics:{reads:0}}];
        else if(path.startsWith('/review/reports?'))data={items:[{id:reportId,title:'合成复盘'}]};
        else if(path==='/review/reports/'+reportId)data={summary_md:'合成复盘正文',content_hash:'example-hash'};
        else if(path==='/ideas')data={items:[],readOnly:true};
        else return;
        queueMicrotask(()=>bridge.dispatchEvent(new MessageEvent('message',{data:{kind:'workspace-result',id,result:{data}}})));
      };
      (window.chrome??={}).webview=bridge;
    });
    for(const route of ['todos','notes','review','ideas']){
      await page.goto(origin+'/?page='+route);
      await page.locator('.desk-toolbar').waitFor();
      await page.evaluate(()=>document.fonts.ready);
      if(route==='todos'){
        const row=page.locator('#todo-items .daily-todo-row').filter({hasText:'核对本周复盘指标'});
        await row.getByRole('button',{name:'核对本周复盘指标',exact:true}).click();
        await page.locator('.desk-edit-title').waitFor();
        await row.getByRole('checkbox',{name:'标记完成：核对本周复盘指标'}).waitFor();
        assert.equal(await row.evaluate(el=>el.getBoundingClientRect().height),38);
        assert.equal(await page.locator('#todo-date').isVisible(),false);
        assert.equal(await row.locator('.desktop-row-status').count(),0);
        await page.locator('#todo-items .desktop-row-status[title*="待传"]').waitFor();
        for(const selector of ['.desk-search','.desk-properties dt','#site-nav .nav-item.active','.desktop-selected .desk-open-task'])await checkContrast(selector);
        await page.mouse.move(2,2);await shot('today');
        await page.keyboard.press('Control+k');
        const palette=page.getByRole('dialog',{name:'命令面板'});
        await palette.getByRole('heading',{name:'待办',exact:true}).waitFor();
        await page.keyboard.press('ArrowDown');await shot('ctrl-k');
        await palette.getByRole('textbox').fill('阅读');
        assert.equal(await palette.locator('mark').textContent(),'阅读');
        await page.keyboard.press('Escape');
        await page.setViewportSize({width:1100,height:800});
        await page.locator('.desk-back').click();
        const link=page.locator('#site-nav .nav-item[data-nav=todos]');
        assert.ok(await link.evaluate(el=>el.querySelector('.nav-label').getBoundingClientRect().right<=el.getBoundingClientRect().right));
        await shot('today-1100');
        await row.getByRole('button',{name:'核对本周复盘指标',exact:true}).click();
        const note=page.getByRole('textbox',{name:'备注',exact:true});
        await page.getByRole('textbox',{name:'待办标题'}).fill('核对本周复盘指标（已编辑）');
        await note.fill('已核对合成备注');await page.getByRole('button',{name:'保存修改'}).click();
        await page.getByText('修改已保存到本机',{exact:true}).waitFor();
        await page.getByRole('button',{name:'更多操作'}).click();
        await page.getByRole('menuitem',{name:'删除',exact:true}).waitFor();await page.keyboard.press('Escape');
        await page.locator('.desk-back').click();
        await row.click({button:'right'});await page.getByRole('menuitem',{name:'修改文字'}).waitFor();await page.keyboard.press('Escape');
        await page.setViewportSize({width:1536,height:960});
        await page.getByRole('button',{name:/已完成 \(1\)/}).click();
        await page.getByRole('button',{name:'汇总本周的讨论记录',exact:true}).waitFor();
        await page.locator('.desk-open-task').first().focus();await page.keyboard.press('n');
        assert.equal(await page.locator('#todo-text').evaluate(el=>el===document.activeElement),true);
        await page.locator('#todo-text').fill('合成键盘待办');await page.keyboard.press('Enter');
        await page.getByRole('button',{name:'合成键盘待办',exact:true}).waitFor();
        await page.getByRole('button',{name:'打开月历'}).click();
        await page.getByRole('button',{name:'2026-12-02',exact:true}).click();
        await page.locator('.desk-task-empty:visible').waitFor();
        await page.locator('.desk-fold').click();assert.equal(await page.locator('#site-nav .nav-label').first().isVisible(),false);
        await page.locator('.desk-fold').click();
      } else if(route==='notes'){
        await page.getByText('散步时想到，下次访谈可以从读者的一天聊起。',{exact:true}).waitFor();
        await page.locator('.desk-score-status').waitFor();await checkContrast('#notes-entry-list .note-entry-time');await shot('notes');
        assert.equal(await page.getByRole('slider').isDisabled(),true);
        await page.getByRole('textbox',{name:'写一条碎碎念'}).focus();
        assert.ok(await page.locator('#notes-active-entry textarea').evaluate(el=>el===document.activeElement));
        await page.locator('#notes-active-entry textarea').fill('合成时间轴记录');
        await page.getByRole('button',{name:'发送',exact:true}).click();
        await page.getByText('合成时间轴记录',{exact:true}).first().waitFor();
      } else if(route==='ideas'){
        await page.locator('.idea-title-text').filter({hasText:'梳理下一期访谈的大纲'}).waitFor();
        await shot('ideas');
        await page.getByRole('button',{name:'工作提醒',exact:true}).click();
        const reminders=page.getByRole('region',{name:'工作提醒'});
        await reminders.getByText(/是否确认下周访谈时间/).waitFor();
        await shot('work-reminders');await reminders.getByRole('button',{name:'返回'}).click();
        await page.getByRole('button',{name:'AI 待拍板',exact:true}).click();
        const decisions=page.getByRole('region',{name:'AI 待拍板'});
        await decisions.getByText('是否确认下周访谈时间？',{exact:true}).waitFor();await shot('decisions');
      } else {
        await page.locator('.review-stat').first().waitFor();await shot('review');
        await page.getByRole('button',{name:'文章指标与复盘',exact:true}).click();
        const editor=page.getByRole('dialog',{name:'文章指标与复盘'});
        await editor.getByText('每日指标只读，请在网页上修改。',{exact:true}).waitFor();
        await editor.locator('dd').first().waitFor();
        assert.deepEqual((await editor.locator('dd').allTextContents()).slice(0,2),['0','—']);
        assert.equal(await editor.getByRole('spinbutton').count(),0);
        assert.equal(await editor.getByRole('button',{name:'保存到网站'}).count(),0);
        await editor.getByLabel('类型').selectOption('reports');
        await editor.getByRole('textbox',{name:'复盘正文'}).waitFor();
        assert.equal(await editor.getByRole('button',{name:'保存到网站'}).isEnabled(),true);
        const {draft,calls}=await page.evaluate(()=>({draft:JSON.parse(localStorage.getItem(dailyMetricTest.draftKey)),calls:dailyMetricTest.calls}));
        assert.equal(draft.values.reads,'99127');
        assert.ok(calls.every(([method])=>method==='GET'));
        await editor.getByRole('button',{name:'关闭',exact:true}).click();
      }
    }
    assert.deepEqual(errors,[]);await context.close();
  }
} finally {await browser.close();server.close();}
