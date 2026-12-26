#if LOGIN_ACCEPTANCE
using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Haoduoyu.NativeSticky;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using Haoduoyu.OriginalUi.Recorder;

internal static class LoginEvidence
{
    internal static int Run(Application app,AssetCatalog assets,string profile,string output,string phase)
    {
        if(Dns.GetHostAddresses("haoduoyu.xyz").Any(ip=>!IPAddress.IsLoopback(ip)))throw new IOException("Site not isolated");
        bool widgetOnly=phase is "login-widget" or "login-expired";
        var root=Path.GetDirectoryName(profile)!;
        var window=new OriginalUiWindow(assets,profile,Path.Combine(profile,"Recovery"),false)
            {LiveWebsite=true,IsolatedWebsiteFixture=true,Title="好多鱼工作台"};
        var capture=new LiveCapture(window,output);
        var clock=Stopwatch.StartNew();
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        object? Field(string name)=>typeof(OriginalUiWindow).GetField(name,flags)!.GetValue(window);
        var recorder=new WidgetRecorder(root,_=>new WebsiteEvidence.AcceptanceTone());
        window.AttachRecorder(recorder);
        static async Task Wait(Func<bool> done,string name,int seconds=5){
            for(int i=0;i<seconds*20;i++){if(done())return;await Task.Delay(50);}
            throw new IOException("Timeout: "+name);
        }
        bool LoginVisible()=>window.IsVisible && (bool)Field("loginPage")! && (bool)Field("revealed")! &&
            Field("websiteError")==null && !(bool)Field("loadingOffscreen")! && !window.Caption.Widget.IsEnabled;
        GlassTodoWindow? Widget()=>app.Windows.OfType<GlassTodoWindow>().FirstOrDefault();
        async Task Screen(Window target,string name){
            // A runner display mode change can leave CopyFromScreen with an all-black frame.
            // Give the actual surface time to paint and reject blank evidence.
            var file=Path.Combine(output,name+".png");
            for(int attempt=0;attempt<8;attempt++){
                LatestWebsiteEvidence.ShotAround(target,file);
                using var frame=new System.Drawing.Bitmap(file);
                int low=255,high=0;
                for(int y=24;y<frame.Height-24;y+=2)
                    for(int x=24;x<frame.Width-24;x+=2){
                        var pixel=frame.GetPixel(x,y).G;
                        low=Math.Min(low,pixel);high=Math.Max(high,pixel);
                        if(high-low>65)return;
                    }
                await Task.Delay(300);
            }
            throw new IOException("Blank screen: "+name);
        }
        async Task Shot(string name){
            var widget=Widget()!;
            widget.Activate();await Task.Delay(400);
            await Screen(widget,name);
        }
        const string audioA="11111111000040008000000000000001",audioB="22222222000040008000000000000002";
        var tone=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"recording-tone.mp3");
        string Original(string id)=>Path.Combine(recorder.Store,id,RecordingFiles.Audio);
        void Seed(RecordingJob item,string marker){
            var dir=Directory.CreateDirectory(Path.Combine(recorder.Store,item.Id)).FullName;
            item.Save(dir);
            File.Copy(tone,Original(item.Id));
            File.WriteAllText(Path.Combine(dir,RecordingFiles.Transcript),"原文"+marker);
            File.WriteAllText(Path.Combine(dir,RecordingFiles.Analysis),"## 观察册"+marker);
        }
        void SeedA(){
            if(recorder.Reporter.Identity is not {Owner.Length:64} who)throw new IOException("Missing A identity");
            Seed(new RecordingJob{Id=audioA,Phase="done",Seconds=1,RecordingScope=who.Owner,Scope=who.Scope},"银杏");
            Seed(new RecordingJob{Id=audioB,Phase="done",Seconds=1,Scope=who.Scope,RecordingScope=new string('2',64)},"水杉");
            Seed(new RecordingJob{Phase="done",Seconds=1},"无归属");
        }
        RecordingLibrary Reader()=>(RecordingLibrary?)Field("recordingLibrary")??throw new IOException("Missing reader");
        void Locked(){
            if(File.Exists(Path.Combine(root,"recording-session.txt")) || Field("recordingPage")!=null || Field("recordingLibrary")!=null || recorder.Reporter.Identity!=RecordingIdentity.Locked)
                throw new IOException("Loaded media or recording access survived logout");
        }
        async Task Library(string id,string own,string other,string name){
            // The raw migration index reproduces the previously shared Windows store.
            if(new RecordingLibrary(recorder.Store).List().Count<3 || Reader().List().Single().Id!=id)
                throw new IOException("Unexpected account filter");
            typeof(OriginalUiWindow).GetMethod("ShowRecordings",flags)!.Invoke(window,[id]);
            CoreWebView2? Page()=>(Field("recordingPage") as WebView2CompositionControl)?.CoreWebView2;
            await Wait(()=>Page()?.Source?.Contains("library.recordings.invalid")==true,"account reader",15);
            var page=Page()!;
            async Task Until(string js){
                for(int i=0;i<150;i++){
                    if(await page.ExecuteScriptAsync(js)=="true")return;
                    await Task.Delay(80);
                }
                throw new IOException("Account media assertion failed: "+name);
            }
            await Until($"document.querySelectorAll('[data-recording-id]').length===1 && document.querySelector('[data-recording-id]').dataset.recordingId==='{id}' && document.querySelector('audio').currentSrc.includes('{id}') && document.querySelector('audio').duration>0");
            await page.ExecuteScriptAsync("document.querySelector('#full').click()");
            // 历史阅读区也有 article。确认本机正文可见，另一个账号的内容连隐藏区都不能有。
            await Until($"document.querySelector('article#body').offsetHeight>0 && document.querySelector('article#body').textContent.includes('原文{own}') && !document.body.textContent.includes('{other}')");
            using(var file=File.Create(Path.Combine(output,name+".png")))
                await page.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
            await page.ExecuteScriptAsync($"document.querySelector('#search').value='{other}';document.querySelector('#search').dispatchEvent(new Event('input'))");
            await Until("!document.querySelector('[data-recording-id]') && !document.querySelector('audio').getAttribute('src')");
            await page.ExecuteScriptAsync("document.querySelector('#search').value='';document.querySelector('#search').dispatchEvent(new Event('input'))");
            await Until($"document.querySelector('audio').currentSrc.includes('{id}') && document.querySelector('audio').duration>0");
            var forbidden=id==audioA?audioB:audioA;
            await page.ExecuteScriptAsync($"window.probe=new Audio(document.querySelector('audio').currentSrc.replace('{id}','{forbidden}'));probe.load()");
            await Until("!!probe.error && !(probe.duration>0)");
            // Exercise a real, loaded player before logout, 401 and a same-alias account switch.
            await page.CallDevToolsProtocolMethodAsync("Runtime.evaluate",System.Text.Json.JsonSerializer.Serialize(new {
                expression="(()=>{const a=document.querySelector('audio');a.loop=true;a.muted=true;return a.play()})()",
                userGesture=true,awaitPromise=true
            }));
            await Until("!document.querySelector('audio').paused && document.querySelector('audio').currentTime>0");
        }
        async Task Offline(){
            await Wait(()=>!window.IsVisible && window.WidgetOpen,"cached widget-only launch",25);
            var pane=(GlassTodoView)Widget()!.Content;
            if(await window.Core.ExecuteScriptAsync("!!navigator.serviceWorker.controller && !!document.querySelector('#main[data-cached]')")!="true" ||
               (bool)Field("nativeQueuesReady")! ||
               !window.Caption.Widget.IsEnabled || ((Button)pane.FindName("LoginPrompt")).IsVisible)
                throw new IOException("Offline gate or cache failed");
            if(Reader().List().Single().Id!=audioA || !File.ReadAllBytes(Original(audioA)).SequenceEqual(File.ReadAllBytes(tone)))
                throw new IOException("Offline recording binding lost");
            await Shot("15-cached-widget");
            System.Windows.Forms.SendKeys.SendWait("^%n");
            var input=(TextBox)pane.FindName("DraftBox");
            await Wait(()=>input.IsKeyboardFocusWithin && pane.Model.NotesTab,"offline Ctrl+Alt+N");
            input.Text="断网碎碎念 · 观察叶脉";
            await Shot("16-offline-shortcut");
            // Deliver Return to the WPF editor, as in WidgetEvidence.LiveWebsite. The runner's
            // console can remain the Windows foreground window during an offscreen launch.
            input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(input)!,0,Key.Return)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent});
            var pendingFolder=Path.Combine(root,"挂件待确认");
            await Wait(()=>input.Text=="" && Directory.Exists(pendingFolder) && Directory.GetFiles(pendingFolder,"*.json").Length==1,"queued offline note");
            using var saved=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(pendingFolder,"*.json").Single()));
            if(saved.RootElement.GetProperty("text").GetString()!="断网碎碎念 · 观察叶脉")throw new IOException("Offline text changed");
            if(window.IsVisible || (bool)Field("nativeQueuesReady")!)throw new IOException("Unexpected workspace or replay");
            capture.Mark("断网缓存启动只显示挂件，Ctrl+Alt+N 保存了一条待传碎碎念");
            await Shot("17-offline-saved");
            var identity=recorder.Reporter.Identity!;
            var pending=new RecordingJob{Scope=identity.Scope,RecordingScope=identity.Owner,Seconds=1,NeedsClassification=true};
            pending.AwaitChoice();
            Seed(pending,"断网归类");
            await recorder.Classify(pending.Id,"diary",false,"");
            if(Reader().Read(pending.Id).Phase!="queued" || (bool)Field("nativeQueuesReady")! ||
                !File.ReadAllBytes(Original(pending.Id)).SequenceEqual(File.ReadAllBytes(tone)))
                throw new IOException("Offline classification lost the original or attempted replay");
            capture.Mark("缓存账号可离线读取自己的录音和归类，保留原音，联网前不补传");
        }
        async Task Check(){
            if(phase.StartsWith("login-splash-",StringComparison.Ordinal)){
                await SplashEvidence.Record(window,(Border)Field("splash")!,phase["login-splash-".Length..],LoginVisible);
                return;
            }
            if(phase is "login-expired-offline" or "login-lost-offline"){
                await window.Ready.WaitAsync(TimeSpan.FromSeconds(30));
                if(await window.Core.ExecuteScriptAsync("!!navigator.serviceWorker.controller && !!document.querySelector('#main[data-cached]')")!="true")
                    throw new IOException("Expired profile did not reopen its actual cached shell");
                typeof(OriginalUiWindow).GetMethod("ShowRecordings",flags)!.Invoke(window,[audioA]);
                await recorder.Toggle(window);
                await Task.Delay(400);
                Locked();
                if(recorder.IsRecording || !File.ReadAllBytes(Original(audioA)).SequenceEqual(File.ReadAllBytes(tone)))
                    throw new IOException("401 offline access or data loss");
                await Screen(window,phase=="login-expired-offline"?"23-expired-offline":"25-lost-logout-offline");
                capture.Mark("已撤销账号的同一缓存、同一登录 cookie 断网重开，无法打开音源或开录，原声仍一致");
                return;
            }
            if(phase=="login-offline"){await Offline();return;}
            await Wait(LoginVisible,"visible login");
            if(clock.ElapsedMilliseconds>5000)throw new IOException("Login took over five seconds");
            capture.Mark(phase=="login-setup"?"首次设置页已揭开":(widgetOnly?"只开挂件":"冷启动")+" 登录页已揭开");
            await Task.Delay(500);
            // Capture actual desktop pixels even before the workbench Ready task completes.
            async Task LoginShot(string name){
                if(((Grid)window.Content).Children.Contains((Border)Field("splash")!))
                    throw new IOException("Splash still covering login");
                await Screen(window,name);
            }
            var core=window.Core;
            if(await core.ExecuteScriptAsync("""
                (()=>{const title=document.querySelector('.login-brand h1');
                return !!title?.offsetWidth && !document.querySelector('.login-brand .brand-mark').offsetWidth &&
                  title.textContent===document.querySelector('form').getAttribute('aria-label') &&
                  !document.querySelector('#main').innerText.includes('好多鱼工作台')})()
                """)!="true")throw new IOException("Missing login purpose or duplicate caption");
            if(phase=="login-setup"){
                if(await core.ExecuteScriptAsync("!!document.querySelector('#setup-form')")!="true")throw new IOException("Missing setup");
                await LoginShot("14-setup");
                return;
            }
            if(phase=="login-lost"){
                var ready=await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate","""
                    {"expression":"navigator.serviceWorker.register('/sw.js').then(()=>navigator.serviceWorker.ready).then(()=>caches.match('/cached')).then(r=>!!r)","awaitPromise":true,"returnByValue":true}
                    """);
                using var registration=System.Text.Json.JsonDocument.Parse(ready);
                if(!registration.RootElement.GetProperty("result").GetProperty("value").GetBoolean())throw new IOException("Missing cached page");
                foreach(string endpoint in new[]{"logout","sign-out","sign-out-everywhere"}){
                    await core.ExecuteScriptAsync("signIn('a')");
                    await Wait(()=>window.Caption.Widget.IsEnabled && File.Exists(Path.Combine(root,"recording-session.txt")),"fresh login permit");
                    if(!File.Exists(Original(audioA)))SeedA();
                    await Library(audioA,"银杏","水杉","24-before-"+endpoint);
                    var lost=await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",System.Text.Json.JsonSerializer.Serialize(new {
                        expression="fetch('/api/v1/auth/"+endpoint+"',{method:'POST'}).then(()=>false,()=>true)",awaitPromise=true,returnByValue=true}));
                    using var result=System.Text.Json.JsonDocument.Parse(lost);
                    if(!result.RootElement.GetProperty("result").GetProperty("value").GetBoolean())throw new IOException("Sign-out response was not lost");
                    await Wait(()=>!window.Caption.Widget.IsEnabled,"dropped sign-out reply");
                    Locked();
                    if((bool)Field("loginPage")! || await core.ExecuteScriptAsync("!!document.querySelector('.shell[data-user]')")!="true")
                        throw new IOException("Sign-out must lock before any login page or 401");
                    capture.Mark(endpoint+" 丢回执，页面仍是旧工作台，播放已关闭，离线许可已撤销");
                }
                await Wait(()=>(bool)Field("loginPage")!,"committed logout must recheck and receive 401",15);
                Locked();
                capture.Mark("退出已生效，滞留的工作台经 auth/me 401 转回登录");
                return;
            }
            if(phase=="login-change"){
                var file=Path.Combine(root,"native-queue-scope.txt");
                await core.ExecuteScriptAsync("signIn('a')");
                await Wait(()=>window.Caption.Widget.IsEnabled && File.ReadAllText(file)==new string('1',64),"initial scope");
                SeedA();
                await core.ExecuteScriptAsync("fetch('/api/v1/auth/sign-out?drop-before-commit',{method:'POST'}).catch(()=>{})");
                await Wait(()=>!window.Caption.Widget.IsEnabled,"uncommitted logout locked");
                Locked();
                await Wait(()=>window.Caption.QueueNotice.Contains("退出未完成，请联网后重试"),"offline logout message",18);
                Locked();
                if((bool)Field("loginPage")!)throw new IOException("Network failure became a rejected login");
                await core.ExecuteScriptAsync("fetch('/reconnect')");
                await Wait(()=>window.Caption.Widget.IsEnabled && (bool)Field("nativeQueuesReady")! &&
                    recorder.Reporter.Identity.Owner==new string('1',64) &&
                    File.Exists(Path.Combine(root,"recording-session.txt")),"online revalidation without navigation",20);
                if(window.Caption.QueueNotice.Contains("退出未完成") || Reader().List().Single().Id!=audioA ||
                    !File.ReadAllBytes(Original(audioA)).SequenceEqual(File.ReadAllBytes(tone)))
                    throw new IOException("Failed sign-out did not restore A cleanly");
                capture.Mark("退出未送达，离线保持锁定并提示，联网核实同号后恢复挂件、许可和原声");
                var folderA=Path.Combine(root,"archive-A");
                var folderB=Path.Combine(root,"archive-B");
                var ownerA=recorder.Reporter.Identity.Owner;
                RecordingFolder.Select(recorder.Store,ownerA,folderA);
                await Library(audioA,"银杏","水杉","21-A-before-switch");
                await core.ExecuteScriptAsync("signIn('b')");
                await Wait(()=>recorder.Reporter.Identity?.Owner==new string('2',64) && recorder.Reporter.Scope==new string('a',64),"in-page account change");
                if(Field("recordingPage")!=null || Reader().List().Single().Id!=audioB)throw new IOException("Previous account still loaded");
                var ownerB=recorder.Reporter.Identity.Owner;
                if(RecordingFolder.Selected(recorder.Store,ownerB)!=null)throw new IOException("B inherited A's archive");
                RecordingFolder.Select(recorder.Store,ownerB,folderB);
                await core.ExecuteScriptAsync("fetch('/rotate').then(logout)");
                await Wait(LoginVisible,"rotate");
                await core.ExecuteScriptAsync("signIn('a')");
                await Wait(()=>window.Caption.Widget.IsEnabled && File.ReadAllText(file)==new string('1',64) && recorder.Reporter.Scope==new string('c',64),"scope updated");
                if(Reader().List().Single().Id!=audioA)throw new IOException("A lost its recording when scope changed");
                window.Caption.Widget.IsChecked=true;
                await Wait(()=>Widget()?.Model is {CanWrite:true,PendingCount:1},"widget after scope change");
                if(RecordingFolder.Selected(recorder.Store,recorder.Reporter.Identity.Owner)!=Path.Combine(folderA,"好多鱼录音"))
                    throw new IOException("A lost the original archive after signing in again");
                await recorder.Toggle(Widget()!);
                await Task.Delay(1200);
                if(!recorder.IsRecording || recorder.Reporter.Scope!=new string('c',64) || window.Caption.QueueNotice!="")
                    throw new IOException("Empty workspace blocked");
                capture.Mark("同账号工作区编号变化，空队列自动切换，挂件可写，已开始录音");
                await Shot("13-new-scope-recording");
                await recorder.Toggle(Widget()!);
                var local=Reader().List().Single(r=>r.Unclassified);
                await recorder.Classify(local.Id,"long",false,"合成归档检查");
                await recorder.Retry(local.Id);
                var original=Original(local.Id);
                var copy=Directory.EnumerateFiles(folderA,RecordingFiles.Audio,SearchOption.AllDirectories).Single();
                if(!File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(original)) ||
                    Directory.EnumerateFiles(folderB,"*",SearchOption.AllDirectories).Any())
                    throw new IOException("Archive crossed accounts or changed the original");
                capture.Mark("同别名换号 B 另选目录，A 重新登录并重试，A 目录中的原声逐字节一致，B 目录为空");
                return;
            }
            await LoginShot(phase=="login-expired"?"22-before-expiry":widgetOnly?"01-widget-launch":"03-cold-login");
            if(!widgetOnly){
                await Task.Delay(61000);
                if(!LoginVisible() || await core.ExecuteScriptAsync("!!document.querySelector('#login-form')")!="true")
                    throw new IOException("Login was replaced");
                await LoginShot("04-login-after-61-seconds");
            }
            await core.ExecuteScriptAsync("document.querySelector('form').requestSubmit()");
            await Wait(()=>window.Caption.Widget.IsEnabled,"widget enabled");
            if(!widgetOnly)window.Caption.Widget.IsChecked=true;
            await Wait(()=>Widget()?.Model is {CanWrite:true,PendingCount:1},"widget loaded");
            var widget=Widget()!;
            var model=widget.Model;
            if(phase!="login-expired")await Shot(widgetOnly?"02-widget-auto-open":"05-late-login-widget");
            SeedA();
            if(widgetOnly){
                // Wait for the worker to install its shell before this profile is closed.
                var ready=await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate","""
                    {"expression":"navigator.serviceWorker.register('/sw.js').then(()=>navigator.serviceWorker.ready).then(()=>caches.match('/cached')).then(r=>!!r)","awaitPromise":true,"returnByValue":true}
                    """);
                using var registration=System.Text.Json.JsonDocument.Parse(ready);
                if(!registration.RootElement.GetProperty("result").GetProperty("value").GetBoolean())
                    throw new IOException("Missing cached page");
                if(phase=="login-expired"){
                    if(!File.Exists(Path.Combine(root,"recording-session.txt")))throw new IOException("Offline permit was never granted");
                    await core.ExecuteScriptAsync("fetch('/logout',{method:'POST'}).then(()=>fetch('/api/v1/auth/me'))");
                    await Wait(()=>(bool)Field("loginPage")!,"browser 401 before offline restart");
                    Locked();
                }
                widget.Close();return;
            }
            model.Draft="合成草稿 · 观察叶脉";
            await Library(audioA,"银杏","水杉","18-A-local-audio");
            // Hold a delete behind the queue gate until the logout invalidates the requesting session.
            var queue=(RecordingQueue)typeof(WidgetRecorder).GetField("queue",flags)!.GetValue(recorder)!;
            var gate=(System.Threading.SemaphoreSlim)typeof(RecordingQueue).GetField("gate",flags)!.GetValue(queue)!;
            await gate.WaitAsync();
            var delayed=recorder.Delete(audioA,false);
            try{
                await core.ExecuteScriptAsync("logout()");
                await Wait(LoginVisible,"logout");
                Locked();
            }finally{gate.Release();}
            try{await delayed;throw new IOException("Stale delete ran");}catch(OperationCanceledException){}
            var view=(GlassTodoView)widget.Content;
            bool Covered()=>((Button)view.FindName("LoginPrompt")).IsVisible && !((Border)view.FindName("Surface")).IsVisible;
            if(!Covered() || model.Draft!="合成草稿 · 观察叶脉")throw new IOException("Logout privacy or draft failure");
            await Shot("06-logout-draft-retained");
            await core.ExecuteScriptAsync("signIn('a')");
            await Wait(()=>!Covered() && model.CanWrite,"same workspace");
            if(model.Draft!="合成草稿 · 观察叶脉")throw new IOException("Lost draft");
            await Shot("07-restored-draft");
            await Library(audioA,"银杏","水杉","19-A-restored");
            // Revoke on server without changing the current page, then write from the widget first.
            await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate","""{"expression":"fetch('/logout',{method:'POST'}).then(()=>true)","awaitPromise":true}""");
            await model.AddAsync();
            if(!model.CanWrite || !model.TryClose() || model.Draft!="合成草稿 · 观察叶脉" || !Covered())
                throw new IOException("401 left an unknown write or lost input: "+model.Status);
            await Shot("08-401-close-allowed");
            await Task.Delay(1800);
            widget.Close();
            if(Widget()!=null)throw new IOException("Widget could not close");
            await Wait(LoginVisible,"401 login");
            Locked();
            await Task.Delay(400);
            if(await core.ExecuteScriptAsync("document.body.innerText.includes('401')")!="true")
                throw new IOException("Missing server rejection");
            await LoginShot("08b-401-widget-closed");
            var job=new RecordingJob{RecordingScope=new string('1',64),Scope=new string('a',64),Seconds=1,Phase="audio",Mode="note",SyncRoot=Directory.CreateDirectory(Path.Combine(root,"archive")).FullName,
                RetryAfter=DateTimeOffset.UtcNow.AddHours(1),LibraryRetryAfter=DateTimeOffset.UtcNow.AddMinutes(15),
                Status="原音已保存，登录网站后自动整理"};
            var dir=Directory.CreateDirectory(Path.Combine(recorder.Store,job.Id)).FullName;
            File.Copy(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"recording-tone.mp3"),Path.Combine(dir,RecordingFiles.Audio));
            job.Save(dir);
            await core.ExecuteScriptAsync("signIn('b')");
            await Wait(()=>(bool)Field("websiteReady")!,"other account");
            await Task.Delay(1800);
            async Task Counts(int expected){
                var result=await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",System.Text.Json.JsonSerializer.Serialize(new {
                    expression="fetch('/counts').then(r=>r.json()).then(({data:c})=>{document.querySelector('#duration').textContent='登录后 '+((performance.now()-loginStart)/1000).toFixed(1)+' 秒';document.querySelector('#counts').textContent='转写 '+c.process+' · 碎碎念 '+c.notes+' · 录音库 '+c.library;return Object.values(c).every(n=>n==="+expected+")})",
                    awaitPromise=true,returnByValue=true}));
                using var doc=System.Text.Json.JsonDocument.Parse(result);
                if(!doc.RootElement.GetProperty("result").GetProperty("value").GetBoolean())throw new IOException("Unexpected upload count");
                await Task.Delay(250);
            }
            await Wait(()=>window.Caption.Widget.IsEnabled && window.Caption.QueueNotice.Contains("2 条"),"skipped recording and draft");
            await Counts(0);
            await capture.Still("09-other-account-no-replay");
            await Library(audioB,"水杉","银杏","20-B-local-audio");
            var pendingA=new RecordingJob{RecordingScope=new string('1',64),Scope=new string('a',64),Seconds=1,NeedsClassification=true};
            pendingA.AwaitChoice();
            Seed(pendingA,"待归类");
            try{Reader().Read(audioA);throw new IOException("B read A's transcript");}catch(RecordingIssue){}
            try{await recorder.Classify(pendingA.Id,"note",false,"");throw new IOException("B classified A's recording");}catch(RecordingIssue){}
            try{await recorder.Delete(audioA,true);throw new IOException("B deleted A's recording");}catch(RecordingIssue){}
            await recorder.Retry(job.Id);
            await Counts(0);
            await core.ExecuteScriptAsync("logout()");
            await Wait(LoginVisible,"second logout");
            await core.ExecuteScriptAsync("signIn('a')");
            await Wait(()=>new RecordingLibrary(recorder.Store).Read(job.Id).Library=="done","resume within 10 seconds",10);
            recorder.Resume();
            await Task.Delay(1200);
            await Counts(1);
            if(Reader().Read(audioA).Id!=audioA || !Reader().Read(pendingA.Id).NeedsClassification ||
                !File.ReadAllBytes(Original(audioA)).SequenceEqual(File.ReadAllBytes(tone)) ||
                !File.ReadAllBytes(Original(pendingA.Id)).SequenceEqual(File.ReadAllBytes(tone)))
                throw new IOException("Original audio or classification changed during account switch");
            capture.Mark("A、B 本机录音仅本人可见；跨账号搜索、原文、音源、归类、重试及删除被拦截，退出和 401 关闭播放器，迟到删除未执行，回到 A 原音逐字节一致");
            await capture.Still("10-same-account-once");
            window.Caption.Widget.IsChecked=true;
            await Wait(()=>Widget()?.Model is {CanWrite:true,Draft:"合成草稿 · 观察叶脉"},"draft reopened after 401");
            await Shot("11-401-draft-reopened");
            var reopened=Widget()!;
            await reopened.Model.AddAsync();
            if(!reopened.Model.CanWrite || reopened.Model.Draft!="" || reopened.Model.PendingCount!=2)
                throw new IOException("Write after login failed: "+reopened.Model.Status);
            await Shot("12-401-retry-saved");
            reopened.Close();
        }
        int code=1;
        window.Loaded+=async (_,_)=>{
            try {await Check();code=0;}
            catch(Exception e){
                Console.Error.WriteLine(e);
                File.WriteAllText(Path.Combine(output,"failure.txt"),e.ToString());
                capture.Mark($"{phase} failure={window.LastFailure} login={Field("loginPage")} revealed={Field("revealed")} offscreen={Field("loadingOffscreen")} recovery={Field("websiteError")!=null} enabled={window.Caption.Widget.IsEnabled}");
                if(Widget() is {} pane){
                    capture.Mark($"widget notes={pane.Model.NotesTab} draft={pane.Model.Draft.Length} status={pane.Model.Status} canWrite={pane.Model.CanWrite}");
                    await Shot("failure-widget");
                }
                if(window.Core is {} core){
                    capture.Mark(await core.ExecuteScriptAsync("[document.readyState,!!document.querySelector('#login-form'),!!document.querySelector('#setup-form'),!!window.haoduoyuDesktop]"));
                }
                if(window.IsVisible && !(bool)Field("loadingOffscreen")!)LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"failure.png"));
            }
            typeof(OriginalUiWindow).GetField("closeAuthorized",flags)!.SetValue(window,true);
            app.Shutdown(code);
        };
        if(widgetOnly || phase=="login-offline")window.LaunchForWidget();
        window.Show();
        app.Run();return code;
    }
}
#endif
