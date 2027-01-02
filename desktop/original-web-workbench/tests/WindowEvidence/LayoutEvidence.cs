using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Wpf;

// Load the exact installed assemblies. Use reflection for members absent in the legacy MSI.
internal static class LayoutEvidence
{
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    public static int Run(Application app,AssetCatalog assets,string installed,string data,string output,string phase)
    {
        if(Dns.GetHostAddresses("haoduoyu.xyz").Any(ip=>!IPAddress.IsLoopback(ip)))throw new IOException("Fixture not isolated");
        bool before=phase=="layout-before";
        var profile=FileSystemTrust.PrepareProfile(data);
        var window=new OriginalUiWindow(assets,profile,Path.Combine(data,"Recovery"),false){Title=before || phase=="layout-stable"?"好多鱼工作台":"好多鱼工作台 体验版"};
        var host=typeof(OriginalUiWindow);
        host.GetProperty("LiveWebsite",Members)!.SetValue(window,true);
        host.GetProperty("IsolatedWebsiteFixture",Members)!.SetValue(window,true);
        using var icon=System.Drawing.Icon.ExtractIcon(Path.Combine(installed,"Haoduoyu.OriginalUi.exe"),0,32);
        if(icon!=null)window.Icon=Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        // Exercise classification, a job without a folder, and archived audio. The isolated site has no transcriber.
        var scope=File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"layout-scope.txt"));
        string queued="";
        var tone=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"recording-tone.mp3");
        var offline=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"bridge-offline");
        bool restart=phase=="layout-bridge" && File.Exists(offline);
        var jobIndex=offline+".jobs";
        if(!restart && phase=="layout-bridge")File.WriteAllText(jobIndex,"");
        if(!restart)foreach(var stage in new[]{"unclassified","queued","done"}){
            var id=Guid.NewGuid().ToString("N");
            var dir=Directory.CreateDirectory(Path.Combine(data,"WidgetRecordings",id)).FullName;
            if(phase=="layout-bridge")File.AppendAllLines(jobIndex,new[]{dir});
            if(stage=="queued")queued=dir;
            File.Copy(tone,Path.Combine(dir,"音频.mp3"));
            if(stage=="done"){
                File.WriteAllText(Path.Combine(dir,"语音转文字.md"),"合成音轨的测试转写。");
                File.WriteAllText(Path.Combine(dir,"AI整理.md"),"合成录音归档");
            }
            File.WriteAllText(Path.Combine(dir,"job.json"),JsonSerializer.Serialize(new{
                Id=id,Phase=stage,Mode=stage=="unclassified"?"":"long",Seconds=1,RecordingScope=scope,
                Started=DateTimeOffset.UtcNow,NeedsClassification=stage=="unclassified",Paused=stage!="done",Library=stage=="done"?"done":"",
                Status=stage=="queued"?"已存本机 · 请选择录音保存文件夹":"合成录音"
            }));
        }
        host.GetMethod("StartRecorderQueue",Members)!.Invoke(window,new object[]{data});
        var capture=new LiveCapture(window,output);
        int exit=1;
        window.Loaded+=async (_,_)=>{
            try{
                LatestWebsiteEvidence.IconSheet(Path.Combine(installed,"Haoduoyu.OriginalUi.exe"),Path.Combine(output,"icons.png"));
                await window.Ready.WaitAsync(TimeSpan.FromSeconds(90));
                var browser=(IWebView2)host.GetField("browser",Members)!.GetValue(window)!;
                var core=window.Core;
                async Task<string> Js(string script)=>await core.ExecuteScriptAsync(script);
                async Task Wait(string expression){
                    for(int i=0;i<150;i++){
                        if(await Js("Boolean("+expression+")")=="true")return;
                        await Task.Delay(120);
                    }
                    throw new IOException("Timed out: "+expression);
                }
                bool systemInput=true;
                async Task Target(string selector,IWebView2? overlay=null,bool click=true,bool scroll=true){
                    var view=overlay??browser;
                    var web=view.CoreWebView2;
                    var query="document.querySelector("+JsonSerializer.Serialize(selector)+")";
                    // 这几个钮点下去，录音页自己就关了（交给网站），或者弹出系统的选文件窗口，不再回头问它「点到了没有」。
                    bool leaves=selector is "#history" or "#remote" or "#import" or "#transfers" or "#rl-transfer-layer .rl-tf-pick";
                    for(int i=0;i<50;i++){
                        var json=await web.ExecuteScriptAsync("""
                            (el=>{
                              if(!el?.offsetWidth||el.disabled||!el.checkVisibility({opacityProperty:true,visibilityProperty:true}))return null;
                              if(SCROLL)el.scrollIntoView({block:'nearest',inline:'nearest',behavior:'instant'});
                              const r=el.getBoundingClientRect(),x=r.left+r.width/2,y=r.top+r.height/2;
                              if(!el.contains(document.elementFromPoint(x,y)))return null;
                              window.trustedHit=false;
                              // Data refreshes can replace a calendar or focus button between hover and click.
                              // Check the actual trusted event path against the same selector.
                              if(CLICK)window.addEventListener('click',e=>window.trustedHit=e.isTrusted&&
                                e.composedPath().some(node=>node===el || node.matches?.(SELECTOR)),
                                {once:true,capture:true});
                              return [x,y];
                            })(ELEMENT)
                            """.Replace("ELEMENT",query).Replace("SELECTOR",JsonSerializer.Serialize(selector)).Replace("CLICK",click?"true":"false").Replace("SCROLL",scroll?"true":"false"));
                        if(JsonSerializer.Deserialize<double[]>(json) is { Length:2 } point){
                            if(!click){capture.Mark("Visible "+selector+" "+json);return;}
                            async Task<bool> Hovered()=>await web.ExecuteScriptAsync(query+"?.matches(':hover')")=="true";
                            async Task<bool> Hit(){
                                for(int n=0;n<20;n++){
                                    await Task.Delay(55);
                                    if(await web.ExecuteScriptAsync("window.trustedHit")=="true")return true;
                                }
                                return false;
                            }
                            // Give WPF a dispatcher turn to forward the mouse move before sending buttons.
                            if(systemInput){
                                capture.HoverAt(view,point[0],point[1]);
                                await Task.Delay(130);
                                if(await Hovered()){
                                    capture.ClickCursor();
                                    if(leaves || await Hit()){
                                        capture.Mark("Windows click "+selector+" "+json);
                                        return;
                                    }
                                }
                                systemInput=false;
                                capture.Mark("Windows pointer did not reach WebView2. Switching to browser input.");
                                continue;
                            }
                            // Hosted runners can move the Windows cursor without delivering a click.
                            // Route a pointer through WebView2 hit testing, never DOM activation.
                            foreach(double factor in new[]{1d,view.ZoomFactor}.Distinct()){
                                double x=point[0]*factor,y=point[1]*factor;
                                Task Mouse(string type)=>web.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                                    JsonSerializer.Serialize(new{type,x,y,button=type=="mouseMoved"?"none":"left",
                                        buttons=type=="mousePressed"?1:0,clickCount=type=="mouseMoved"?0:1}));
                                await Mouse("mouseMoved");
                                await Task.Delay(80);
                                if(!await Hovered())continue;
                                capture.Mark($"WebView2 pointer {selector} {x},{y}");
                                await Mouse("mousePressed");
                                try{await Mouse("mouseReleased");}
                                catch(Exception ex) when(leaves && ex is InvalidOperationException or System.Runtime.InteropServices.COMException){
                                    // The history action disposes its own WebView. The main view must show the result.
                                }
                                if(leaves || await Hit())return;
                                break;
                            }
                            throw new IOException("No trusted click: "+selector);
                        }
                        await Task.Delay(100);
                    }
                    throw new IOException("No visible hit target: "+selector);
                }
                bool passed=true;
                async Task Measure(string name,string expression){
                    var json=await Js(expression);
                    capture.Mark(name+" "+json);
                    await capture.Still(name);
                    if(window.ActualWidth<=SystemParameters.WorkArea.Width)
                        LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"screen-"+name+".png"));
                    using var result=JsonDocument.Parse(json);
                    if(!before && !result.RootElement.GetProperty("ok").GetBoolean())passed=false;
                }
                async Task Settings(string name,string tab){
                    await Wait("document.querySelector('[data-action=settings-tab][data-tab="+tab+"][aria-pressed=true]') && document.querySelector('#desktop-update-settings')");
                    await Task.Delay(400);
                    // A successful click can rebuild the group with its selected label outside the scrollport.
                    // Measure every label after paint, without scrolling it back into view.
                    await Measure(name,"""
                        (expected=>{
                          const box=s=>document.querySelector(s).getBoundingClientRect();
                          const edges=s=>[box(s).left,box(s).right];
                          const header=edges('#page-header'),tabs=edges('#main>.page-tabs'),card=edges('#desktop-update-settings');
                          const brand=box('#site-nav .brand').width, stop=box('[data-desktop-record] rect').width;
                          const compact=innerWidth<=767 && header[1]===header[0];
                          const group=document.querySelector('#main>.page-tabs'),bounds=group.getBoundingClientRect();
                          const inside=(r,b)=>r.width>0 && r.height>0 && r.left>=b.left-.1 && r.right<=b.right+.1 &&
                            r.top>=b.top-.1 && r.bottom<=b.bottom+.1;
                          const labels=[...group.querySelectorAll('[data-action=settings-tab]')].map(button=>{
                            const r=button.getBoundingClientRect(),range=document.createRange();
                            range.selectNodeContents(button);
                            const text=range.getBoundingClientRect(),font=parseFloat(getComputedStyle(button).fontSize);
                            const hit=(x,y)=>button.contains(document.elementFromPoint(x,y));
                            const visible=button.checkVisibility({opacityProperty:true,visibilityProperty:true}) &&
                              inside(text,r) && inside(r,bounds) && inside(r,{left:0,top:0,right:innerWidth,bottom:innerHeight}) &&
                              (innerWidth>767 || (r.height>=43.9 && r.width>=43.9 && font>=13.5)) &&
                              !button.disabled && hit(r.left+r.width/2,r.top+r.height/2) &&
                              hit(text.left+1,text.top+text.height/2) && hit(text.right-1,text.top+text.height/2);
                            return {tab:button.dataset.tab,selected:button.getAttribute('aria-pressed')==='true',
                              visible,font,button:r.toJSON(),text:text.toJSON()};
                          });
                          const selected=labels.filter(l=>l.selected);
                          const ok=!brand&&!stop&&tabs[1]>tabs[0]&&tabs[0]>=0&&tabs[1]<=innerWidth&&
                            tabs.every((x,i)=>(compact||Math.abs(x-header[i])<1)&&Math.abs(x-card[i])<1)&&
                            labels.length===4 && labels.every(l=>l.visible) && selected.length===1 && selected[0].tab===expected;
                          return {ok,innerWidth,header,tabs,card,brand,stop,labels};
                        })(EXPECTED)
                        """.Replace("EXPECTED",JsonSerializer.Serialize(tab)));
                }
                async Task Library(string prefix,bool narrow){
                    await Wait("document.documentElement.hasAttribute('data-desktop-library-ready') && document.querySelector('.library-link:enabled') && document.querySelector('[data-notes-view=recordings]')?.offsetWidth===0");
                    if(narrow && browser.ZoomFactor>1){
                        // Reproduce the site's mobile navigation rebuild after recording stops.
                        // Keep its actual controls and delegated event handlers, drop only our injection.
                        await Js("""
                            (()=>{const bar=document.querySelector('.mobile-nav');
                              bar.replaceChildren(...[...bar.children].filter(el=>!el.hasAttribute('data-desktop-compact-library')))})()
                            """);
                        await Wait("document.querySelector('.mobile-nav [data-desktop-compact-library]')?.offsetWidth");
                    }
                    await Measure(prefix+"library-entry","""
                        (()=>{
                            const entries=[...document.querySelectorAll('[data-desktop-recordings],[data-desktop-compact-library],.library-link,[data-notes-view=recordings]')]
                              .filter(el=>el.offsetWidth && el.offsetHeight);
                            const r=entries[0]?.getBoundingClientRect();
                            return {innerWidth,count:entries.length,rect:r?.toJSON(),ok:entries.length===1&&r.left>=0&&r.right<=innerWidth&&r.top>=0&&r.bottom<=innerHeight};
                        })()
                        """);
                    await Target(narrow?"[data-desktop-compact-library]":"[data-desktop-recordings]");
                    IWebView2? page=null;
                    for(int i=0;i<120;i++){
                        page=(IWebView2?)host.GetField("recordingPage",Members)!.GetValue(window);
                        if(page?.CoreWebView2 is {} library && await library.ExecuteScriptAsync("!!document.querySelector('#history:not([hidden])') && document.querySelectorAll('[data-recording-id]').length===3")=="true")break;
                        await Task.Delay(150);
                    }
                    if(page is not System.Windows.FrameworkElement { IsVisible:true })throw new IOException("Recording page hidden");
                    if(page.CoreWebView2 is not {} reader)throw new IOException("Recording page missing");
                    if(narrow)await Target("#back",page,false);
                    if(narrow && browser.ZoomFactor>1){
                        // Simulate a delayed site control while the local library stays open.
                        // No change to the session, permission flags or the synthetic recording data.
                        await Target("#history",page,false);
                        await Js("""
                            window.siteControls=[...document.querySelectorAll('.library-link:enabled,[data-notes-view=recordings]:enabled')];
                            window.siteControls.forEach(button=>button.disabled=true)
                            """);
                        try{
                            for(int i=0;i<50 && await reader.ExecuteScriptAsync("document.querySelector('#history').hidden")!="true";i++)
                                await Task.Delay(100);
                            if(await reader.ExecuteScriptAsync("document.querySelector('#history').hidden")!="true")
                                throw new IOException("Stale website history link");
                        }finally{
                            await Js("window.siteControls.forEach(button=>button.disabled=false);delete window.siteControls");
                        }
                        await Target("#history",page,false);
                        capture.Mark("Site history refreshed in the open local library");
                    }
                    foreach(var (filter,action) in new[]{("pending","classify"),("queue","retry")}){
                        await reader.ExecuteScriptAsync("document.querySelector('#backToList')?.click();document.querySelector('#recovery summary')?.scrollIntoView({block:'center'})");
                        if (filter=="pending") await Target("#recovery summary",page);
                        else await reader.ExecuteScriptAsync("if(!document.querySelector('#list .needs-setup [data-recording-id]')){document.querySelector('[data-filter=diary]')?.click();document.querySelector('.load-earlier')?.click()}");
                        var selector=filter=="pending"?"#recovery [data-recording-id]":"#list .needs-setup [data-recording-id]";
                        await Target(selector,page);
                        if(await reader.ExecuteScriptAsync("document.querySelectorAll('"+selector+"').length===1")!="true")
                            throw new IOException("Inaccessible recording: "+filter);
                        await Target("#"+action,page,false);
                        await capture.Still(prefix+"library-"+filter,page);
                        LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"screen-"+prefix+"library-"+filter+".png"));
                        if(action=="classify"){
                            await Target("#classify",page);
                            await Target("#cancelModes",page);
                        }else{
                            // Without a folder the job now goes to the isolated site first, which refuses audio here.
                            // The receipt already changes when the retry starts, so follow the page itself: it must
                            // show progress without a button, then the site's refusal with a usable retry.
                            if(Directory.EnumerateFiles(Path.Combine(data,"WidgetRecordings"),"sync-folder-*.txt").Any())
                                throw new IOException("Retry fixture must not have a sync destination");
                            var receipt=Path.Combine(queued,"job.json");
                            var modified=File.GetLastWriteTimeUtc(receipt);
                            await reader.ExecuteScriptAsync("""
                                (()=>{const status=document.querySelector('#status'),retry=document.querySelector('#retry');
                                window.retryStates=[];
                                new MutationObserver(()=>window.retryStates.push([status.textContent,retry.hidden])).observe(status,{childList:true})})()
                                """);
                            await Target("#retry",page);
                            const string refused="""
                                (()=>{const states=window.retryStates,last=states.at(-1);
                                return states.some(([text,hidden])=>text==='转写中' && hidden) &&
                                  last[0]==='失败 · 原音已保存，网站暂不可用，稍后自动整理' && !last[1] &&
                                  document.querySelector('#retry').textContent==='重试' &&
                                  document.querySelector('#status').classList.contains('failed')})()
                                """;
                            var waited=System.Diagnostics.Stopwatch.StartNew();
                            while(await reader.ExecuteScriptAsync(refused)!="true"){
                                if(waited.Elapsed>TimeSpan.FromSeconds(60))
                                    throw new IOException("Retry did not end with a reason and a button: "+
                                        await reader.ExecuteScriptAsync("window.retryStates")+" "+File.ReadAllText(receipt));
                                await Task.Delay(100);
                            }
                            capture.Mark($"Site refusal shown after {waited.ElapsedMilliseconds} ms");
                            if(File.GetLastWriteTimeUtc(receipt)==modified ||
                               !File.ReadAllBytes(Path.Combine(queued,"音频.mp3")).SequenceEqual(File.ReadAllBytes(tone)))
                                throw new IOException("Retry did not retain the synthetic audio and update the receipt");
                            await Target("#retry",page,false);
                            capture.Mark("Retried folderless job, original MP3 bytes unchanged");
                        }
                    }
                    await reader.ExecuteScriptAsync("document.querySelector('#backToList')?.click();document.querySelector('#recovery summary')?.scrollIntoView({block:'center'})");
                    await Target("#recovery summary",page);
                    if(await reader.ExecuteScriptAsync("document.querySelectorAll('[data-recording-id]').length>=2")!="true")
                        throw new IOException("Missing local history");
                    await capture.Still(prefix+"library",page);
                    LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"screen-"+prefix+"library.png"));
                    await Target("#history",page);
                    await Wait("document.querySelector('#notes-recordings')?.offsetWidth && !document.documentElement.hasAttribute('data-desktop-recordings-open')");
                    await Wait("[...document.querySelectorAll('#notes-recordings .rl-title')].some(t=>t.offsetWidth && t.textContent==='合成读书会纪要') && !document.querySelector('#notes-recordings [data-rl-action=reload]')");
                    capture.Mark("Visible synthetic history item in website library");
                    await Task.Delay(300);
                    await capture.Still(prefix+"website-history");
                    LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"screen-"+prefix+"website-history.png"));
                }
                await Wait("document.querySelector('#site-nav [data-desktop-recordings]')");
                window.WindowState=WindowState.Normal;
                window.Left=window.Top=0;
                window.Height=SystemParameters.WorkArea.Height;
                window.Width=SystemParameters.WorkArea.Width;
                window.Activate();
                await Task.Delay(500);
                if(phase=="layout-bridge-clean"){
                    await BridgeEvidence.Check215(Js,Wait,capture);
                    await capture.Still("00-clean-215");
                    await BridgeEvidence.FirstNavigation(window,Js,Wait,capture);
                }else if(phase=="layout-bridge"){
                    if(restart)await BridgeEvidence.Restart(window,offline,capture,Js,Wait,Target);
                    else await BridgeEvidence.Check(window,output,scope,capture,Js,Wait,Target);
                }else if(phase=="layout-import"){
                    await ImportEvidence.Check(window,output,capture,Js,Wait,Target);
                }else{
                await Target("#site-nav [data-nav=settings]");
                await Wait("document.querySelector('#desktop-update-settings')");
                await Task.Delay(650);
                LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"screen-settings.png"));
                capture.Mark($"Windows work area {SystemParameters.WorkArea}");
                foreach(var (width,zoom) in new[]{(1610,1d),(1050,1.25),(1920,1d),(400,1d),(400,1.25)}){
                    bool narrow=width==400;
                    if(before&&narrow)continue;
                    window.Width=width;
                    browser.ZoomFactor=zoom;
                    await Task.Delay(500);
                    var prefix=width+"-zoom"+Math.Round(100*zoom)+"-";
                    capture.Mark($"Installed window {window.ActualWidth} DIP, DPI scale {capture.NativeScale}, zoom {capture.Zoom}");
                    if(Math.Abs(window.ActualWidth-width)>1 || Math.Abs(browser.ZoomFactor-zoom)>0.01)
                        throw new IOException("Requested window or zoom not applied");
                    await Target(narrow?".mobile-bar [data-nav=settings]":"#site-nav [data-nav=settings]");
                    foreach(var tab in new[]{"appearance","todo","ai","security"}){
                        var selector="[data-action=settings-tab][data-tab="+tab+"]";
                        await Target(selector,scroll:before);
                        await Settings(prefix+tab,tab);
                    }
                    if(narrow && zoom>1){
                        // Keep Security selected across zoom and a round trip through the desktop breakpoint.
                        foreach(var (w,z) in new[]{(400,1d),(1050,1d),(400,1.25)}){
                            window.Width=w;
                            browser.ZoomFactor=z;
                            await Wait($"innerWidth==={Math.Round(w/z)}");
                            await Settings($"{w}-zoom{Math.Round(z*100)}-security-resized","security");
                        }
                    }
                    await Target(narrow?".mobile-nav [data-nav=notes]":"#site-nav [data-nav=notes]");
                    if(narrow){await Library(prefix,true);continue;}
                    const string saved="[...document.querySelectorAll('#notes-entry-list > .note-entry-saved')].find(el=>el.offsetWidth)";
                    await Wait(saved+" && document.querySelector('.notes-add-entry')?.offsetWidth");
                    await Task.Delay(500);
                    await Measure(prefix+"notes","""
                        (()=>{
                          const add=document.querySelector('.notes-add-entry').getBoundingClientRect().right;
                          const card=SAVED?.getBoundingClientRect().right;
                          return {innerWidth,add,card,ok:card>0&&Math.abs(add-card)<1};
                        })()
                        """.Replace("SAVED",saved));
                    await Target("#site-nav .nav-list [data-nav=review]");
                    await Wait("document.querySelector('[data-review-filter=metricsRange]')");
                    await Js("(()=>{const select=document.querySelector('[data-review-filter=metricsRange]');select.value='last';select.dispatchEvent(new Event('change',{bubbles:true}))})()");
                    await Wait("document.querySelectorAll('.review-quadrant-figure .review-trend-dot').length>=5");
                    await Js("document.querySelector('.review-quadrant-figure svg').scrollIntoView({block:'center',behavior:'instant'})");
                    await Task.Delay(450);
                    var point=JsonSerializer.Deserialize<double[]>(await Js("""
                        (()=>{const r=document.querySelector('.review-quadrant-figure .review-trend-dot').getBoundingClientRect();
                          return [r.x+r.width/2,r.y+r.height/2]})()
                        """))!;
                    await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",JsonSerializer.Serialize(new{type="mouseMoved",x=point[0],y=point[1]}));
                    await Task.Delay(180);
                    await Measure(prefix+"chart","""
                        (()=>{
                          const root=document.querySelector('.review-quadrant-figure');
                          const svg=root.querySelector('.review-trend-chart svg'),box=svg.getBoundingClientRect();
                          const dots=[...svg.querySelectorAll('.review-trend-dot')];
                          const labels=[...svg.querySelectorAll('text')].filter(t=>t.getBoundingClientRect().width);
                          const tip=root.querySelector('[data-trend-readout-target]').textContent;
                          const hover=dots.some(d=>d.dataset.trendReadout===tip);
                          const visible=dots.every(d=>{const r=d.getBoundingClientRect();return r.width&&r.height&&r.left>=0&&r.right<=innerWidth});
                          const clear=labels.every((l,i)=>{const r=l.getBoundingClientRect();return r.left>=0&&r.right<=innerWidth&&labels.slice(i+1).every(t=>{
                            const b=t.getBoundingClientRect();return b.left>=r.right||b.right<=r.left||b.top>=r.bottom||b.bottom<=r.top})});
                          return {innerWidth,width:box.width,height:box.height,dots:dots.length,hover,visible,clear,labels:labels.map(t=>t.textContent),
                            ok:box.height>=299&&labels.length>=4&&clear&&visible&&hover};
                        })()
                        """);
                    if(!before&&width==1920){
                        await Target("#site-nav [data-nav=notes]");
                        await Library(prefix,false);
                    }
                }
                }
                if(!passed)throw new IOException("Layout checks failed, see timeline");
                exit=0;
            }catch(Exception e){
                capture.Mark(e.ToString());
                try{
                    await capture.Still("failed");
                    LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"screen-failed.png"));
                }catch(Exception){}
            }
            host.GetField("closeAuthorized",Members)!.SetValue(window,true);
            window.Close();
            app.Shutdown(exit);
        };
        window.Show();app.Run();return exit;
    }
}
