using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Haoduoyu.OriginalUi;
using Microsoft.Web.WebView2.Wpf;

// Installed MSI, pinned web build and disposable D1 on the isolated Windows runner.
internal static class BridgeEvidence
{
    internal static async Task Check215(Func<string,Task<string>> js,Func<string,Task> wait,LiveCapture capture)
    {
        await wait("document.querySelector('meta[name=haoduoyu-web-build]')?.content==='215' && window.haoduoyuDesktop?.recordingIndex");
        await js("""
            (async()=>{
              const version=document.querySelector('meta[name=haoduoyu-shell-version]').content;
              if(version!=='1c56bd469fc9cb5c9d23e379ca1773ea492e1de8b47e00988d82e72b32181f6d')return;
              await navigator.serviceWorker.ready;
              const cache=await caches.open('haoduoyu-shell-v1-'+version);
              const response=await cache.match(location.origin+'/app.js');
              const hash=await crypto.subtle.digest('SHA-256',await response.arrayBuffer());
              window.checkedApp=Array.from(new Uint8Array(hash),b=>b.toString(16).padStart(2,'0')).join('');
            })()
            """);
        await wait("window.checkedApp==='0c65ac39fdd35396b8aca769cd0c89a95fe21df6bf6d88ca3490616ccadfefa8'");
        capture.Mark("Verified web 215 shell 1c56bd46 and cached /app.js SHA-256 "+await js("window.checkedApp"));
    }

    internal static async Task FirstNavigation(OriginalUiWindow window,Func<string,Task<string>> js,Func<string,Task> wait,LiveCapture capture)
    {
        // Delay only delivery of the real loopback response. The other navbar proves it was processed mid-press.
        var core=window.Core;
        await wait("document.querySelector('#site-nav [data-nav=diary]')");
        var script=await core.AddScriptToExecuteOnDocumentCreatedAsync("""
            if(self===top && location.origin==='https://haoduoyu.xyz'){
              const original=window.fetch,gate=new Promise(resolve=>window.releaseFlag=resolve);
              window.fetch=async function(url,init){
                const response=await original.call(this,url,init);
                if(new URL(url.url||url,location.href).pathname==='/api/v1/recordings/enabled'){
                  window.flagReady=response.ok;
                  await gate;
                }
                return response;
              };
            }
            """);
        core.Navigate("https://haoduoyu.xyz/?page=todos");
        await wait("window.flagReady && document.querySelector('#site-nav .nav-list [data-nav=notes]')?.offsetWidth && !document.querySelector('.mobile-nav [data-nav=diary]')");
        core.RemoveScriptToExecuteOnDocumentCreated(script);
        var point=JsonSerializer.Deserialize<double[]>(await js("""
            (()=>{
              const link=window.notesLink=document.querySelector('#site-nav .nav-list [data-nav=notes]');
              const r=link.getBoundingClientRect(),x=r.x+r.width/2,y=r.y+r.height/2;
              window.notesHit=()=>link.isConnected && link.contains(document.elementFromPoint(x,y));
              window.navEvents=[];
              for(const type of ['pointerdown','pointerup','click'])
                document.addEventListener(type,e=>navEvents.push(type+':'+e.target.closest('[data-nav]')?.dataset.nav+':'+e.isTrusted),true);
              return [x,y];
            })()
            """))!;
        Task Mouse(string type)=>core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
            JsonSerializer.Serialize(new{type,x=point[0],y=point[1],button="left",buttons=type=="mousePressed"?1:0,clickCount=1}));
        await Mouse("mousePressed");
        try{
            await wait("navEvents.join()==='pointerdown:notes:true'");
            await js("window.releaseFlag()");
            await wait("document.querySelector('.mobile-nav [data-nav=diary]')");
            if(await js("notesHit() && navEvents.length===1")!="true")throw new IOException("First navigation target moved during authorization");
            await capture.Still("01-nav-pressed");
        }finally{await Mouse("mouseReleased");}
        await wait("new URL(location.href).searchParams.get('page')==='notes' && document.querySelector('.notes-add-entry')?.offsetWidth");
        if(await js("navEvents.join()==='pointerdown:notes:true,pointerup:notes:true,click:notes:true'")!="true")
            throw new IOException("First navigation needed another click");
        capture.Mark("Recording flag processed between trusted pointerdown and pointerup, original notes link retained, one click opened notes");
        await capture.Still("02-first-click-notes");
    }

    internal static async Task Restart(OriginalUiWindow window,string offline,LiveCapture capture,
        Func<string,Task<string>> js,Func<string,Task> wait,Func<string,WebView2CompositionControl?,bool,bool,Task> target)
    {
        var expected=File.ReadAllText(offline+".version");
        const string shell="document.querySelector('meta[name=haoduoyu-shell-version]')?.content";
        await wait("navigator.serviceWorker.controller && document.querySelector('.shell[data-user]') && window.__haoduoyuRecordingSettings");
        if(await js(shell)!=JsonSerializer.Serialize(expected))throw new IOException("Wrong cached shell on restart");
        await js("fetch('/api/v1/auth/me',{cache:'no-store'}).catch(()=>window.wasOffline=true)");
        await wait("window.wasOffline");
        await Check215(js,wait,capture);
        await capture.Still("09-offline-restart");
        capture.Mark("Offline restart with candidate "+expected);
        File.Delete(offline);
        await js("fetch('/api/v1/auth/me',{cache:'no-store'}).then(r=>r.json()).then(r=>window.loginRestored=r.data?.login===true)");
        await wait("window.loginRestored");
        window.Core.Navigate("https://haoduoyu.xyz/");
        await wait("!window.loginRestored && document.documentElement.hasAttribute('data-desktop-library-ready') && window.__haoduoyuRecordingSettings && window.haoduoyuDesktop?.recordingIndex");
        if(await js(shell)!=JsonSerializer.Serialize(expected))throw new IOException("Cache reverted after reconnect");
        await Check215(js,wait,capture);
        await capture.Still("10-reconnected");
        var unclassified=File.ReadAllLines(offline+".jobs")[0];
        var id=Path.GetFileName(unclassified);
        if(!File.Exists(Path.Combine(unclassified,"音频.mp3")))throw new IOException("Unclassified audio lost on restart");
        await target("#site-nav [data-desktop-recordings]",null,true,true);
        for(int i=0;i<150;i++){
            if(typeof(OriginalUiWindow).GetField("recordingPage",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)
                is WebView2CompositionControl {CoreWebView2:not null} page &&
                await page.CoreWebView2.ExecuteScriptAsync("document.querySelector('#recovery:not([open]) summary')?.click();!!document.querySelector('[data-recording-id=\""+id+"\"]')")=="true"){
                await capture.Still("11-pending-after-restart",page);
                break;
            }
            if(i==149)throw new IOException("Pending job missing after offline restart");
            await Task.Delay(100);
        }
        capture.Mark("Login verified on loopback and candidate bridge restored after reconnect");
    }

    internal static async Task Check(OriginalUiWindow window,string output,string scope,LiveCapture capture,
        Func<string,Task<string>> js,Func<string,Task> wait,Func<string,WebView2CompositionControl?,bool,bool,Task> target)
    {
        var core=window.Core;
        Task Click(string selector,WebView2CompositionControl? page=null)=>target(selector,page,true,true);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        object? Field(string name)=>typeof(OriginalUiWindow).GetField(name,flags)!.GetValue(window);
        async Task Until(Func<bool> ready,string name,int attempts=150){
            for(int n=0;n<attempts;n++){if(ready())return;await Task.Delay(100);}
            throw new IOException("Missing "+name);
        }
        const string ready="window.__haoduoyuRecordingSettings===true && document.documentElement.hasAttribute('data-desktop-library-ready') && typeof window.haoduoyuDesktop?.recordingIndex==='function'";
        await wait("window.__haoduoyuRecordingSettings===true && window.haoduoyuDesktop?.version===1 && document.documentElement.hasAttribute('data-desktop-library-ready')");
        await wait("document.querySelector('meta[name=haoduoyu-web-build]')?.content==='211' && !window.haoduoyuDesktop.recordingIndex");
        const string version="document.querySelector('meta[name=haoduoyu-shell-version]')?.content";
        var previous=await js(version);
        if(previous!=JsonSerializer.Serialize("461e7819bc8fc26b6abd6d2b7f95d5ad0d468b2f4ba9b6cc4a7c4a9a5e931ea9"))
            throw new IOException("Not the published 211 shell");
        await js("navigator.serviceWorker.ready.then(()=>window.workerReady=true)");
        await wait("window.workerReady");
        await js("""
            (async()=>{
              const blob=await (await fetch('/__fixture/tone.wav')).blob();
              const open=indexedDB.open('haoduoyu-recording-outbox',1);
              open.onupgradeneeded=()=>open.result.createObjectStore('pending',{keyPath:'id'});
              open.onsuccess=()=>{
                const db=open.result,tx=db.transaction('pending','readwrite'),recordingId=crypto.randomUUID();
                tx.objectStore('pending').put({id:recordingId+':1',recordingId,mode:'long',localOnly:true,seq:1,startMs:0,
                  refused:{message:'合成失败'},title:'合成旧待传',startedAt:Date.now(),durationMs:90000,
                  owner:JSON.stringify(['login','SCOPE']),blob});
                tx.oncomplete=()=>{db.close();window.legacyReady=true};
              };
            })()
            """.Replace("SCOPE",scope));
        await wait("window.legacyReady");
        await capture.Still("00-before-upgrade");
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"website-version.txt"),"B");
        var host=typeof(OriginalUiWindow);
        for(int i=0;i<60 && Field("followTarget")==null;i++){
            host.GetField("nextFollowProbe",flags)!.SetValue(window,DateTime.MinValue);
            await (Task)host.GetMethod("FollowTickAsync",flags)!.Invoke(window,null)!;
            await Task.Delay(500);
        }
        if(Field("followTarget") is not string latest || await js(version)!=previous)
            throw new IOException("Website upgrade was not staged while foreground");
        window.WindowState=WindowState.Minimized;
        for(int i=0;i<375;i++){
            await Task.Delay(200);
            try{if(await js(version)==JsonSerializer.Serialize(latest))break;}catch(Exception){}
        }
        window.WindowState=WindowState.Normal;
        window.Activate();
        await wait(ready);
        await Check215(js,wait,capture);
        if(await js(version)!=JsonSerializer.Serialize(latest))throw new IOException("Did not activate candidate");
        capture.Mark("Cached website upgrade "+previous+" to "+latest);
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"bridge-offline.version"),latest);
        await capture.Still("00-after-upgrade");
        await Click("#site-nav [data-nav=settings]");
        await Click("[data-action=settings-tab][data-tab=todo]");
        const string button="[data-rl-action=desktop-settings]";
        await wait("document.querySelector('[data-rl-action=desktop-settings]')?.offsetWidth && [...document.querySelectorAll('button')].filter(el=>el.offsetWidth && el.textContent.trim()==='Windows 录音设置与用量').length===1");
        await target(button,null,false,true);
        await capture.Still("01-settings");
        await Click(button);
        Window? Settings()=>Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible && w.Title=="录音设置");
        await Until(()=>Settings()!=null,"recording settings dialog");
        await Task.Delay(350);
        LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"02-windows-settings.png"));
        Settings()!.Close();
        window.Activate();
        await Click("#site-nav [data-nav=diary]");
        await Click(".dj-acts [data-dj=calendar]");
        await wait("document.querySelector('.dj-calendar')?.offsetWidth");
        await Task.Delay(400);
        await capture.Still("03-calendar");
        capture.Mark("Calendar geometry "+await js("JSON.stringify([innerWidth,innerHeight,document.querySelector('.dj-calendar').getBoundingClientRect()])"));
        await Click(".dj-calendar [data-dj=unpick]");
        await wait("!document.querySelector('.dj-calendar')?.offsetWidth");

        await Click("#site-nav [data-nav=notes]");
        await Click(".notes-add-entry");
        await wait("document.querySelector('#notes-active-entry textarea')?.offsetWidth && document.querySelector('#app-voice-button')?.offsetWidth");
        await wait("document.querySelectorAll('#site-nav [data-desktop-record]').length===1 && !document.querySelector('#site-nav [data-rl-action=nav-record]')");
        await capture.Still("04-inputs");
        await Click("#site-nav [data-nav=todos]");
        await Click("#page-header [data-action=focus-open]");
        int signals=0;
        core.WebMessageReceived+=(_,e)=>{if(e.Source==core.Source && e.WebMessageAsJson=="\"focus-changed\"")signals++;};
        await Task.Delay(1100);
        await Click("#focus-panel [data-action=focus-start]");
        await Until(()=>signals>0 && Field("websiteFocusSession") is JsonElement {ValueKind:JsonValueKind.Object},"focus-changed and host session",50);
        var session=((JsonElement)Field("websiteFocusSession")!).GetProperty("id").GetString();
        await capture.Still("04-focus");
        await (Task)host.GetMethod("ToggleWidgetAsync",flags)!.Invoke(window,null)!;
        await Until(()=>Field("stickyWindow") is Window {IsVisible:true},"widget");
        var widget=(Window)Field("stickyWindow")!;
        var view=(FrameworkElement)widget.Content;
        Button Control(string name)=>(Button)view.FindName(name);
        void Press(string name)=>Control(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>Control("FocusPause").IsVisible,"widget running");
        widget.Activate();
        await js("""
            (()=>{
              const original=window.fetch,gate=new Promise(resolve=>window.releaseStats=resolve);
              window.resumeWrites=[];window.resumeEvents=[];
              window.restoreFetch=()=>window.fetch=original;
              window.fetch=async function(url,init){
                const path=new URL(url.url||url,location.href).pathname;
                if(path.endsWith('/resume') && init?.method==='POST')window.resumeWrites.push(path);
                const response=await original.call(this,url,init);
                if(path==='/api/v1/focus/summary')await gate;
                return response;
              };
            })()
            """);
        Press("FocusPause");
        await wait("document.querySelector('#focus-panel [data-action=focus-resume]')?.offsetWidth");
        await capture.Still("04-paused-from-widget");
        window.Activate();
        // The first pointer contact after returning from the widget must survive a real summary redraw.
        var point=JsonSerializer.Deserialize<double[]>(await js("""
            (()=>{
              const button=window.resumeTarget=document.querySelector('#focus-panel [data-action=focus-resume]');
              const rect=window.resumeRect=button.getBoundingClientRect();
              window.oldStats=document.querySelector('#focus-panel .focus-stats');
              for(const kind of ['pointerdown','pointerup','click'])
                button.addEventListener(kind,e=>{if(e.isTrusted)window.resumeEvents.push(e.type)});
              return [rect.x+rect.width/2,rect.y+rect.height/2];
            })()
            """))!;
        Task Mouse(string type)=>core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
            JsonSerializer.Serialize(new{type,x=point[0],y=point[1],button="left",buttons=type=="mousePressed"?1:0,clickCount=1}));
        await Mouse("mousePressed");
        try{
            await wait("window.resumeEvents.join()==='pointerdown'");
            await js("window.releaseStats()");
            await wait("!window.oldStats.isConnected && document.querySelector('#focus-panel .focus-bar-fill')");
            if(await js("""
                (()=>{
                  const r=resumeTarget.getBoundingClientRect(),old=resumeRect;
                  return resumeTarget.isConnected && ['x','y','width','height'].every(k=>r[k]===old[k]) &&
                    resumeTarget.contains(document.elementFromPoint(old.x+old.width/2,old.y+old.height/2)) &&
                    resumeEvents.join()==='pointerdown' && !resumeWrites.length;
                })()
                """)!="true")throw new IOException("Summary moved or replaced the pressed resume button");
            await capture.Still("04-resume-while-pressed");
        }finally{await Mouse("mouseReleased");}
        await Until(()=>Equals(Control("FocusPause").Content,"暂停") &&
            ((JsonElement)Field("websiteFocusSession")!).GetProperty("id").GetString()==session,"same session resumed");
        await wait("document.querySelector('#focus-panel [data-action=focus-pause]')?.offsetWidth");
        if(await js("resumeEvents.join()==='pointerdown,pointerup,click' && resumeWrites.length===1 && resumeWrites[0]==='/api/v1/focus/sessions/"+session+"/resume'")!="true")
            throw new IOException("Expected a single resume write for the original session");
        await js("window.restoreFetch()");
        capture.Mark("One trusted pointerdown, statistics redraw at unchanged coordinates, pointerup and one resume POST for "+session);
        widget.Activate();await Task.Delay(350);
        LatestWebsiteEvidence.ShotAround(widget,Path.Combine(output,"04-widget-resumed.png"));
        Press("FocusEnd");
        await wait("document.querySelector('#focus-panel [data-action=focus-start]')?.offsetWidth");
        await Until(()=>signals>=2 && Field("websiteFocusSession") is JsonElement {ValueKind:JsonValueKind.Null},"ended session",50);
        capture.Mark("Web start, widget pause, web resume and widget finish in same session");
        Task Network(bool offline)=>core.CallDevToolsProtocolMethodAsync("Network.emulateNetworkConditions",
            JsonSerializer.Serialize(new {offline,latency=0,downloadThroughput=-1,uploadThroughput=-1}));
        await core.CallDevToolsProtocolMethodAsync("Network.enable","{}");
        Guid replayId=Guid.Empty;
        await Network(true);
        try{
            await wait("!navigator.onLine");
            await js("""
                (async()=>{
                  const version=document.querySelector('meta[name=haoduoyu-shell-version]').content;
                  const cache=await caches.open('haoduoyu-shell-v1-'+version);
                  const html=await cache.match(location.origin+'/');
                  window.offlineReady=(await html.text()).includes(version) && !!(await cache.match(location.origin+'/app.js'));
                })()
                """);
            await wait("window.offlineReady");
            await Click("#focus-panel [data-action=focus-start]");
            await wait("document.querySelector('#focus-panel').innerText.includes('仅本机')");
            await capture.Still("04-offline");
            await Click("#focus-panel [data-action=focus-pause]");
            await Click("#focus-panel [data-action=focus-resume]");
            await Click("#focus-panel [data-action=focus-finish]");
            await wait("document.querySelector('#focus-panel [data-action=focus-start]')?.offsetWidth");
            capture.Mark("Before offline start: "+Control("FocusStart").IsVisible+" / "+Field("websiteFocusKnown"));
            Press("FocusStart");
            await Task.Delay(500);
            capture.Mark("Offline timer: "+((TextBlock)view.FindName("FocusToday")).Text+" / "+Field("websiteFocusKnown"));
            await Until(()=>((TextBlock)view.FindName("FocusToday")).Text=="仅本机","local widget timer");
            widget.Activate();await Task.Delay(1350);
            LatestWebsiteEvidence.ShotAround(widget,Path.Combine(output,"04-widget-offline.png"));
            var active=Field("localFocusRecord") ?? throw new IOException("No offline focus id");
            replayId=(Guid)active.GetType().GetProperty("Id")!.GetValue(active)!;
            Press("FocusEnd");
            await Until(()=>Field("pendingFocus") is System.Collections.ICollection {Count:1},"queued offline focus");
        }finally{await Network(false);}
        await wait("navigator.onLine");
        await js("haoduoyuDesktop.focusCurrent().then(r=>window.reconnected=r.session===null)");
        await wait("window.reconnected");
        await Until(()=>Field("websiteFocusKnown") is true && Field("pendingFocus") is System.Collections.ICollection {Count:0},"offline replay",250);
        await js($"fetch('/__fixture/focus-count?id={replayId:D}',{{cache:'no-store'}}).then(r=>r.json()).then(r=>window.focusCount=r.n)");
        await wait("window.focusCount===1");
        capture.Mark("One finished D1 record for the offline widget session id "+replayId);
        widget.Close();window.Activate();
        await capture.Still("04-recovered");
        await Click("#overlay [data-action=close-modal]");
        capture.Mark("Offline shell assets readable, local timers ended and replay drained without a shared session");

        await js("""
            (async()=>{
              const wave=(await (await fetch('/__fixture/tone.wav')).arrayBuffer()).slice(0,44+3*16000);
              const header=new DataView(wave);
              header.setUint32(4,wave.byteLength-8,true);
              header.setUint32(40,wave.byteLength-44,true);
              // Simulate an interrupted 211 choice left by another tab after the upgrade.
              await new Promise(resolve=>{
                const legacy=indexedDB.open('haoduoyu-recording-outbox',1);
                legacy.onsuccess=()=>{
                  const db=legacy.result,tx=db.transaction('pending','readwrite'),recordingId=crypto.randomUUID();
                  tx.objectStore('pending').put({id:recordingId+':1',recordingId,mode:'pick',pick:'ask',localOnly:true,
                    seq:1,startMs:0,title:'合成旧待归类',startedAt:Date.now(),durationMs:3000,
                    owner:JSON.stringify(['login','SCOPE']),blob:new Blob([wave],{type:'audio/wav'})});
                  tx.oncomplete=()=>{db.close();resolve()};
                };
              });
              const open=indexedDB.open('haoduoyu-recording-outbox-212',1);
              open.onupgradeneeded=()=>open.result.createObjectStore('pending',{keyPath:'id'});
              open.onsuccess=()=>{
                const db=open.result,tx=db.transaction('pending','readwrite'),recordingId=crypto.randomUUID();
                for(const seq of [2,1])tx.objectStore('pending').put({id:recordingId+':'+seq,recordingId,pick:'hold',mode:'pick',localOnly:true,seq,startMs:(seq-1)*3000,
                  title:'合成网页待归类',startedAt:Date.now(),durationMs:3000,owner:JSON.stringify(['login','SCOPE']),
                  blob:new Blob([wave],{type:'audio/wav'})});
                tx.oncomplete=()=>{db.close();window.seeded=true};
              };
            })()
            """.Replace("SCOPE",scope));
        await wait("window.seeded");
        // The full library refresh runs the site's legacy outbox protection.
        await js("window.haoduoyuDesktop.openRecordingTools().then(()=>window.toolsReady=true)");
        await wait("window.toolsReady && document.querySelector('#notes-recordings')?.innerText.includes('合成旧待归类')");
        await js("""
            const check=setInterval(()=>{
              const open=indexedDB.open('haoduoyu-recording-outbox');
              open.onsuccess=()=>{
                const db=open.result,rows=db.transaction('pending').objectStore('pending').getAll();
                rows.onsuccess=()=>{
                  db.close();
                  if(rows.result.some(row=>row.finish && row.guard212?.stage==='hold' && !row.owner)){
                    clearInterval(check); window.guarded=true;
                  }
                };
              };
            },200)
            """);
        await wait("window.guarded");
        async Task<WebView2CompositionControl> Open(){
            await Click("#site-nav [data-desktop-recordings]");
            await Until(()=>Field("recordingPage") is WebView2CompositionControl {CoreWebView2:not null},"library");
            var page=(WebView2CompositionControl)Field("recordingPage")!;
            for(int n=0;n<150;n++){
                if(await page.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('[data-recording-id]').length===10 && ['合成归档第2页','合成旧待归类','合成旧待传','合成次页录音','合成网页待归类'].every(t=>document.querySelector('#list').textContent.includes(t)) && !/合成最早录音|合成归档第3页/.test(document.querySelector('#list').textContent) && document.querySelector('#catalogNotice').textContent.includes('最近删除与管理')")== "true")return page;
                await Task.Delay(100);
            }
            await capture.Still("missing-cards",page);
            throw new IOException("Missing local or web recording cards");
        }
        var page=await Open();
        await capture.Still("05-catalog",page);
        // 这一版合成网站还不报「能导入」和标签：录音页顶栏不摆导入，来源里没有「导入」，和以前一样。
        if(await page.CoreWebView2.ExecuteScriptAsync("['#import','#transfers','#origin [value=import]','#labelFilter'].every(s=>document.querySelector(s).hidden)")!="true")
            throw new IOException("Old site must not reveal import or labels on the recordings page");
        await Click("#recovery summary",page);
        if(await page.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('#recovery [data-recording-id]').length===3")!="true")
            throw new IOException("Expected both local and web pending cards");
        await capture.Still("06-pending",page);
        await page.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('[data-recording-id]')].find(b=>b.textContent.includes('合成网页待归类')).click()");
        await Click("#remote",page);
        const string listen="[data-rl-action=listen-local]";
        await wait("!document.documentElement.hasAttribute('data-desktop-recordings-open') && document.querySelector('[data-rl-action=listen-local]')?.offsetWidth");
        await Click(listen);
        await wait("document.querySelector('[data-rl-action=listen-local]')?.textContent.includes('第 1 段')");
        await capture.Still("06-audio-first");
        await Click(listen);
        await wait("document.querySelector('[data-rl-action=listen-local]')?.textContent==='继续回听'");
        await Click(listen);
        await wait("document.querySelector('[data-rl-action=listen-local]')?.textContent.includes('第 2 段')");
        await capture.Still("06-audio-second");
        await wait("document.querySelector('[data-rl-action=listen-local]')?.textContent==='回听本机原声'");
        capture.Mark("Pending WAV playback progressed from part 1 through pause and resume to part 2 and stopped");
        page=await Open();
        await Click("#recovery summary",page);
        await page.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('[data-recording-id]')].find(b=>b.textContent.includes('合成旧待归类')).click()");
        await Click("#remote",page);
        await wait("document.querySelector('.rl-detail')?.innerText.includes('合成旧待归类') && document.querySelector('[data-rl-action=listen-local]')?.offsetWidth");
        await Click(listen);
        await wait("document.querySelector('[data-rl-action=listen-local]')?.textContent.includes('暂停回听')");
        await capture.Still("06-legacy-audio");
        await wait("document.querySelector('[data-rl-action=listen-local]')?.textContent==='回听本机原声'");
        page=await Open();
        await page.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('[data-recording-id]')].find(b=>b.textContent.includes('合成读书会纪要')).click()");
        await Click("#remote",page);
        await wait("!document.documentElement.hasAttribute('data-desktop-recordings-open') && document.querySelector('.rl-detail')?.innerText.includes('合成读书会纪要')");
        await capture.Still("07-detail");
        page=await Open();
        await Click("#history",page);
        await wait("!document.documentElement.hasAttribute('data-desktop-recordings-open') && document.querySelector('#notes-recordings')?.offsetWidth");
        await wait("document.querySelector('#notes-recordings').innerText.includes('合成归档第3页')");
        await capture.Still("08-tools");
        await wait("document.querySelector('[data-rl-action=more]')?.offsetWidth");
        await Click("[data-rl-action=more]");
        await wait("document.querySelector('#notes-recordings').innerText.includes('合成次页录音')");
        await Click("[data-rl-action=more]");
        await wait("document.querySelector('#notes-recordings').innerText.includes('合成最早录音')");
        await js("document.querySelector('#notes-recordings').scrollIntoView({block:'end'})");
        await capture.Still("08-earlier");
        await js("""
            Promise.all(['','-212'].map(suffix=>new Promise(resolve=>{
              const open=indexedDB.open('haoduoyu-recording-outbox'+suffix);
              open.onsuccess=()=>{
                const db=open.result,rows=db.transaction('pending').objectStore('pending').getAll();
                rows.onsuccess=()=>{db.close();resolve(rows.result.filter(r=>!r.finish).map(r=>r.title))};
              };
            }))).then(([old,next])=>window.queuesIntact=old.length===2 && old.includes('合成旧待传') && old.includes('合成旧待归类') &&
              next.length===2 && next.every(t=>t==='合成网页待归类'))
            """);
        await wait("window.queuesIntact");
        // Simulate a second 211 tab leaving a choice when even a minimal guard no longer fits.
        await js("""
            const openRisk=indexedDB.open('haoduoyu-recording-outbox');
            openRisk.onsuccess=()=>{
              const db=openRisk.result,tx=db.transaction('pending','readwrite'),store=tx.objectStore('pending');
              const rows=store.getAll();
              rows.onsuccess=()=>{
                const part=rows.result.find(r=>r.title==='合成旧待归类'),recordingId=crypto.randomUUID();
                store.put({...part,recordingId,id:recordingId+':1',title:'合成空间不足'});
              };
              tx.oncomplete=()=>{
                db.close();
                window.originalTx=IDBDatabase.prototype.transaction;
                IDBDatabase.prototype.transaction=function(...args){
                  if(this.name==='haoduoyu-recording-outbox' && args[1]==='readwrite'){
                    window.deniedWrites++;
                    throw new DOMException('Synthetic full disk','QuotaExceededError');
                  }
                  return window.originalTx.apply(this,args);
                };
                window.deniedWrites=0;
                window.dispatchEvent(new Event('online'));
                document.querySelector('#notes-recordings .rl-search').dispatchEvent(new Event('input',{bubbles:true}));
              };
            };
            """);
        await wait("window.deniedWrites>=2");
        await wait("document.querySelector('#rl-held-notice')?.textContent.includes('旧版自动上传')");
        await Click("#site-nav [data-desktop-recordings]");
        await Until(()=>Field("recordingPage") is WebView2CompositionControl {CoreWebView2:not null},"risk overlay");
        page=(WebView2CompositionControl)Field("recordingPage")!;
        for(int n=0;n<100;n++){
            if(await page.CoreWebView2.ExecuteScriptAsync("document.querySelector('#storageNotice')?.offsetHeight>0 && document.querySelector('#storageNotice').innerText.includes('旧版自动上传')")=="true")break;
            if(n==99)throw new IOException("Missing legacy storage warning over recording window");
            await Task.Delay(100);
        }
        await capture.Still("08-storage-warning",page);
        await js("IDBDatabase.prototype.transaction=window.originalTx;window.dispatchEvent(new Event('online'))");
        await wait("!document.querySelector('#rl-held-notice')");
        await Until(()=>Field("siteRecordingIds")!=null,"tools after storage recovery");
        var doneDir=File.ReadAllLines(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"bridge-offline.jobs"))[2];
        var doneId=Path.GetFileName(doneDir);
        var cloudId=Guid.ParseExact(doneId,"N").ToString("D");
        var snapshot=JsonSerializer.Serialize(new {cloud=new[]{
            new {id=cloudId,source="desktop",mode="long",title="合成待删除"},
            new {id="keep",source="web",mode="diary",title="合成保留"}
        }});
        async Task PageWait(string expression){
            for(int i=0;i<100;i++){
                if(await page.CoreWebView2.ExecuteScriptAsync(expression)=="true")return;
                await Task.Delay(100);
            }
            throw new IOException("Library timeout: "+expression);
        }
        page.CoreWebView2.PostWebMessageAsJson(snapshot);
        await PageWait("document.querySelector('#list').innerText.includes('合成保留') && document.querySelectorAll('[data-recording-id]').length===4");
        await Click("[data-recording-id='"+doneId+"']",page);
        await Click("#delete",page);
        var block=Directory.CreateDirectory(Path.Combine(doneDir,"synthetic-block")).FullName;
        await Click("#confirmButton",page);
        await PageWait("document.querySelector('#deleteError').textContent.length>0 && document.querySelectorAll('[data-recording-id]').length===4");
        await capture.Still("08-delete-failed",page);
        Directory.Delete(block);
        await Click("#confirmButton",page);
        await PageWait("!document.querySelector('#confirmDelete').open && document.querySelectorAll('[data-recording-id]').length===3");
        page.CoreWebView2.PostWebMessageAsJson(snapshot);
        await Task.Delay(300);
        await PageWait("!document.querySelector('#list').innerText.includes('合成待删除') && document.querySelector('#list').innerText.includes('合成保留') && document.querySelectorAll('[data-recording-id]').length===3");
        await capture.Still("08-delete-success",page);
        await Click("#history",page);
        await wait("!document.querySelector('#rl-held-notice') && !document.documentElement.hasAttribute('data-desktop-recordings-open')");

        if(File.Exists(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"unexpected-upload")))
            throw new IOException("Unexpected recording upload during local playback");
    }
}
