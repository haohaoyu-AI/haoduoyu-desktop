using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Net.Http;
using System.Windows;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Controls;
using Haoduoyu.OriginalUi;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class RecordingEvidence
{
    internal static async Task Check(OriginalUiWindow window,string root,string evidence,bool showUpdate=false)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        void Call(string name,params object[] args)=>typeof(OriginalUiWindow).GetMethod(name,flags)!.Invoke(window,args);
        const string newest="66660000000040008000000000000001";
        var store=Directory.CreateDirectory(Path.Combine(root,"WidgetRecordings")).FullName;
        var tone=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"recording-tone.mp3");
        var identity=typeof(OriginalUiWindow).GetField("recordingIdentity",flags)?.GetValue(window);
        var scope=identity?.GetType().GetProperty("Owner")?.GetValue(identity) as string;
        if(scope!=new string('3',64))throw new IOException("Missing verified recording owner from isolated login");
        void Seed(string id,string day,string title,string text)
        {
            var dir=Directory.CreateDirectory(Path.Combine(store,id)).FullName;
            File.WriteAllText(Path.Combine(dir,"job.json"),JsonSerializer.Serialize(new {Id=id,RecordingScope=scope,BusinessDay=day[..10],Mode=id==newest?"long":"diary",Started=day,Seconds=1,Phase="done",Library="done",
                DriveIds=new System.Collections.Generic.Dictionary<string,string>{{id,"synthetic-folder"}}}));
            File.Copy(tone,Path.Combine(dir,"音频.mp3"),true);
            File.WriteAllText(Path.Combine(dir,"AI整理.md"),"## "+title+"\n\n"+text);
            File.WriteAllText(Path.Combine(dir,"语音转文字.md"),"0:00 我想把三种叶片放进观察册。\n\n0:01 下次带上放大镜。");
        }
        Seed(newest,"2026-12-03T16:20:00+08:00","植物观察册的第一页","周末在温室采风。\n\n- 记录叶脉的形状\n- 用铅笔补一张侧面图");
        Seed("66660000000040008000000000000002","2026-12-02T09:11:00+08:00","周末展台安排","展品按颜色分组。");
        if (!showUpdate) Call("StartRecorderQueue",root);
        var target=Directory.CreateDirectory(Path.Combine(evidence,"recordings")).FullName;
        UpdateReleaseFixture? fixture=null;
        using var release=showUpdate?new HttpClient(fixture=new UpdateReleaseFixture(
            Directory.GetFiles(Path.Combine(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!,"release-assets"),"*.msi").Single(),
            "3.11.1","3.11.2"){Newer=true}):null;
        using var menu=new System.Windows.Forms.ContextMenuStrip();
        FrameworkElement? card=null;
        if(release!=null){
            // WindowEvidence also compiles against historical installers without an updater.
            var updateRoot=Directory.CreateTempSubdirectory().FullName;
            var cache=Directory.CreateDirectory(Path.Combine(updateRoot,"Updates")).FullName;
            File.WriteAllLines(Path.Combine(cache,"install.log.error"),new[]{"3.11.2","Installer failed (1625)"});
            File.WriteAllText(Path.Combine(cache,"Haoduoyu.Desktop-3.11.2-win-x64.msi.failed"),"rejected package");
            // An older published updater in this same job can leave an ungrouped toast.
            // Win32 cannot remove that old entry by tag. Check its original identity and
            // separately seed a candidate toast that failure handling must withdraw.
            var history=Windows.UI.Notifications.ToastNotificationManager.History;
            string Identity(Windows.UI.Notifications.ToastNotification t)=>t.Group+"|"+t.ExpirationTime?.UtcTicks+"|"+t.Content.GetXml();
            var oldToasts=history.GetHistory(App.ProductionWorkspaceName)
                .Where(t=>t.Tag=="desktop-update" && t.Group!="updates").Select(Identity).ToHashSet();
            Call("ShowUpdateNotification",new Version(3,11,2));
            for(int i=0;i<50 && !history.GetHistory(App.ProductionWorkspaceName).Any(t=>t.Tag=="desktop-update" && t.Group=="updates");i++)await Task.Delay(100);
            if(!history.GetHistory(App.ProductionWorkspaceName).Any(t=>t.Tag=="desktop-update" && t.Group=="updates"))
                throw new IOException("Windows did not store the candidate installation notification");
            Call("WatchUpdates",updateRoot,release,new Version(3,11,1),null!);
            Call("AddUpdateMenuItem",menu);
            var surface=(Panel)typeof(OriginalUiWindow).GetField("windowSurface",flags)!.GetValue(window)!;
            card=surface.Children.OfType<FrameworkElement>().Single(c=>c.GetType().Name=="UpdateCard");
            for(int i=0;i<200 && !card.IsVisible;i++)await Task.Delay(100);
            var action=(Button)card.FindName("Install");
            if(!card.IsVisible || (string)action.Content!="再试一次")throw new IOException("No recovery action for failed update");
            await window.Core.ExecuteScriptAsync("document.querySelector('[data-nav=settings]')?.click()");
            const string showsFailure="document.querySelector('#desktop-update-line')?.textContent.includes('1625') && document.querySelector('#desktop-update-line')?.textContent.includes('install.log.error') && document.querySelector('#desktop-update-retry')?.style.display!== 'none'";
            for(int i=0;i<200 && await window.Core.ExecuteScriptAsync(showsFailure)!="true";i++)await Task.Delay(100);
            if(await window.Core.ExecuteScriptAsync(showsFailure)!="true" || fixture!.Downloads!=0)
                throw new IOException("Failed release was downloaded again or settings did not explain the failure");
            bool HasInstallNotification()=>history.GetHistory(App.ProductionWorkspaceName)
                .Any(t=>t.Tag=="desktop-update" && !oldToasts.Contains(Identity(t)));
            for(int i=0;i<30 && HasInstallNotification();i++)await Task.Delay(100);
            if(HasInstallNotification())throw new IOException("Installer notification reappeared for the failed release");
            await new LiveCapture(window,target).Still("update-install-failed-settings",foreground:card);
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<300 && (string)action.Content!="更新";i++)await Task.Delay(100);
            if((string)action.Content!="更新" || fixture.Downloads!=1 || !File.Exists(Path.Combine(cache,"install.log.error")))throw new IOException("Manual retry did not prepare the candidate exactly once");
            ((Button)card.FindName("Dismiss")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        foreach(var mode in new[]{"light","dark"})
        {
            await window.Core.ExecuteScriptAsync(mode=="dark" ? "document.documentElement.dataset.skin='night'" : "delete document.documentElement.dataset.skin");
            Call("RecordingChanged",newest,"整理好了",true);
            await Task.Delay(250);
            if(await window.Core.ExecuteScriptAsync("document.querySelectorAll('[data-desktop-record]').length===1 && !!document.querySelector('[data-desktop-record]+[data-nav=settings]')")!="true")
                throw new IOException("Missing unique sidebar recorder");
            if(mode=="light")await new LiveCapture(window,target).Still("completion-"+mode);
            if(mode=="light")await window.Core.ExecuteScriptAsync("document.querySelector('[data-desktop-recordings]').click()");
            else {
                var actions=(string)typeof(App).GetProperty("ActivationDirectory",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
                Directory.CreateDirectory(actions);
                File.WriteAllText(Path.Combine(actions,newest+".action"),"");
                Call("OpenRecordingActions");
            }
            CoreWebView2? core=null;
            for(int n=0;n<120;n++)
            {
                var page=(IWebView2?)typeof(OriginalUiWindow).GetField("recordingPage",flags)!.GetValue(window);
                core=page?.CoreWebView2;
                if(core!=null && await core.ExecuteScriptAsync("document.querySelectorAll('#list button').length===2 && document.documentElement.style.colorScheme==='"+mode+"'")== "true")break;
                await Task.Delay(100);
            }
            if(core==null)throw new IOException("Recording page was not opened");
            async Task Check(string js)
            {
                if(await core.ExecuteScriptAsync(js)!="true")throw new IOException("Recording interaction failed: "+js);
            }
            async Task Shot(string name){
                await Task.Delay(150);
                using var image=File.Create(Path.Combine(target,name+"-"+mode+".png"));
                await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,image);
            }
            await Check("document.querySelector('#title').textContent==='植物观察册的第一页' && document.querySelector('article#body li')!==null && document.documentElement.style.colorScheme==='"+mode+"'");
            if(card!=null && mode=="light"){
                // A composed screenshot could paint a WPF card on top of an HWND that actually
                // blocks it. Require non-overlap in screen coordinates before capturing anything.
                var reader=(FrameworkElement)typeof(OriginalUiWindow).GetField("recordingPage",flags)!.GetValue(window)!;
                var height=reader.ActualHeight;
                menu.Items[0].PerformClick();
                var install=(Button)card.FindName("Install");
                var dismiss=(Button)card.FindName("Dismiss");
                for(int i=0;i<200 && (!install.IsVisible || reader.ActualHeight>=height);i++)await Task.Delay(100);
                if(!reader.IsVisible || reader.ActualHeight<=0 || !install.IsVisible || !dismiss.IsVisible ||
                    reader.PointToScreen(new Point(0,reader.ActualHeight)).Y>card.PointToScreen(new Point()).Y)
                    throw new IOException("Recording window obscures update controls");
                dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for(int i=0;i<50 && reader.ActualHeight!=height;i++)await Task.Delay(100);
                if(card.IsVisible || reader.ActualHeight!=height)throw new IOException("Reader did not reclaim update space");
            }
            if(mode=="dark"){
                Call("RecordingChanged",newest,"整理好了",true);
                await Task.Delay(250);
                var page=(IWebView2)typeof(OriginalUiWindow).GetField("recordingPage",flags)!.GetValue(window)!;
                await new LiveCapture(window,target).Still("completion-"+mode,page);
            }
            await Check("!document.querySelector('#record') && document.querySelector('h1').textContent==='录音库'");
            await core.ExecuteScriptAsync("document.querySelector('[data-filter=long]').click()");
            await Check("document.querySelectorAll('#list button').length===1 && document.querySelector('#title').textContent==='植物观察册的第一页'");
            await Shot("long-filter");
            await core.ExecuteScriptAsync("document.querySelector('[data-filter=long]').click()");
            await Shot("analysis");
            await core.ExecuteScriptAsync("document.querySelector('#full').click()");
            await Check("document.querySelector('article#body').offsetHeight>0 && document.querySelector('article#body').textContent.includes('放大镜')");
            await Shot("transcript");
            await core.ExecuteScriptAsync("document.querySelector('#search').value='展品';document.querySelector('#search').dispatchEvent(new Event('input'))");
            await Check("document.querySelectorAll('#list button').length===1 && document.querySelector('#title').textContent==='周末展台安排'");
            await Check("document.querySelector('#places').textContent.includes('算进 12月2日 的日记')");
            await Shot("list-search");
            for(int n=0;n<50 && await core.ExecuteScriptAsync("document.querySelector('audio').duration>0")!="true";n++)await Task.Delay(100);
            await Check("document.querySelector('audio').duration>0 && (document.querySelector('audio').currentTime=.4)>0");
            const string broken="66660000000040008000000000000009";
            string failedDir=Directory.CreateDirectory(Path.Combine(store,broken)).FullName;
            string syncRoot=Directory.CreateDirectory(Path.Combine(root,"synthetic-drive")).FullName;
            File.WriteAllText(Path.Combine(failedDir,"job.json"),JsonSerializer.Serialize(new {Id=broken,RecordingScope=scope,Started="2026-12-03T15:00:00+08:00",Seconds=1,Phase="audio",Paused=true,Attempts=1,
                Status="录音文件不完整，没法转成文字。",SyncRoot=""}));
            // Never carry a WebView reference over a reader open. Only accept the requested
            // row in the current reader of the same verified account.
            Call("ShowRecordings",broken);
            int reopenCount=0;
            bool reopening=false;
            for(int i=0;;i++){
                if(i==120)throw new IOException("The active recording reader never selected the failed job");
                var current=(IWebView2?)typeof(OriginalUiWindow).GetField("recordingPage",flags)!.GetValue(window);
                if(current!=null)reopening=false;
                if(current?.CoreWebView2 is {} live){
                    try{
                        if(await live.ExecuteScriptAsync($"document.querySelector('[data-recording-id=\"{broken}\"]')?.getAttribute('aria-current')==='true' && !document.querySelector('#retry').hidden")=="true"){
                            core=live;
                            break;
                        }
                    }catch(InvalidOperationException) when(!ReferenceEquals(current,typeof(OriginalUiWindow).GetField("recordingPage",flags)!.GetValue(window))){}
                }else if(current==null){
                    var active=typeof(OriginalUiWindow).GetField("recordingIdentity",flags)!.GetValue(window);
                    if(!Equals(active,identity))throw new IOException("Reader owner changed during selection");
                    // SidebarWidth is asynchronous. Count reopen attempts, not polls of the same open.
                    if(!reopening){
                        if(++reopenCount>1)throw new IOException("Recording reader closed repeatedly");
                        reopening=true;
                        Call("ShowRecordings",broken);
                    }
                }
                await Task.Delay(100);
            }
            await Check("!!document.querySelector('#list .list-retry') && !document.querySelector('#retry').hidden && document.querySelector('#status').classList.contains('failed')");
            await Check("document.querySelector('.tabs').hidden && document.querySelector('#body').textContent.includes('没整理成功')");
            await Shot("delete-1-failed");
            var recorder=typeof(OriginalUiWindow).GetField("widgetRecorder",flags)!.GetValue(window)!;
            var queue=recorder.GetType().GetField("queue",flags)!.GetValue(recorder)!;
            var gate=(System.Threading.SemaphoreSlim)queue.GetType().GetField("gate",flags)!.GetValue(queue)!;
            await gate.WaitAsync();
            try{
                await core.ExecuteScriptAsync("document.querySelector('#retry').click()");
                for(int i=0;i<50 && await core.ExecuteScriptAsync("document.querySelector('#status').textContent.includes('转写中')")!="true";i++)await Task.Delay(100);
                await Check("document.querySelector('#status').textContent.includes('转写中')");
                await Shot("retry-processing");
            }finally{gate.Release();}
            // 没选文件夹也照样整理。这条合成录音没有音频文件，重试后仍是失败，但不再要求先选文件夹。
            const string setupState="!document.querySelector('#list .needs-setup a') && document.querySelector('#status').textContent.startsWith('失败') && document.querySelector('#status').classList.contains('failed') && !document.querySelector('#retry').hidden";
            for(int i=0;i<80 && await core.ExecuteScriptAsync(setupState)!="true";i++)await Task.Delay(100);
            await Check(setupState);
            await core.ExecuteScriptAsync("document.querySelector('#delete').click()");
            await Check("document.querySelector('#confirmDelete').open && !document.querySelector('#deleteDrive').checked");
            await Shot(mode=="dark"?"delete-2-confirm-with-cloud":"delete-2-confirm-local-only");
            await gate.WaitAsync();
            try{
                await core.ExecuteScriptAsync("document.querySelector('#confirmButton').click()");
                await Check("document.querySelector('#confirmButton').disabled");
                await Shot("delete-3-busy");
            }finally{gate.Release();}
            for(int i=0;i<80 && await core.ExecuteScriptAsync("document.querySelector('#listNotice').textContent.includes('已删除')")!="true";i++)await Task.Delay(100);
            if(Directory.Exists(failedDir))throw new IOException("Failed recording still in queue after deletion");
            await Check("document.querySelector('#listNotice').textContent.includes('12-03 15:00')");
            // The pinned website predates the history capability. A denied probe
            // must leave this local reader usable and the optional entry hidden.
            await Check("!document.querySelector('#historyTab:not([hidden])')");
            await Shot("delete-4-removed");
            await core.ExecuteScriptAsync("document.querySelector('#back').click()");
            for(int n=0;typeof(OriginalUiWindow).GetField("recordingPage",flags)!.GetValue(window)!=null;n++){
                if(n>=80)throw new IOException("Reader did not close before navigation");
                await Task.Delay(50);
            }
            Call("ShowRecordings",newest);
            CoreWebView2? reopened=null;
            for(int i=0;i<100;i++){
                reopened=((IWebView2?)typeof(OriginalUiWindow).GetField("recordingPage",flags)!.GetValue(window))?.CoreWebView2;
                if(reopened!=null && await reopened.ExecuteScriptAsync("document.querySelectorAll('#list button').length===2")=="true")break;
                await Task.Delay(100);
            }
            core=reopened??throw new IOException("Recording list did not reopen");
            await Check("document.querySelectorAll('#list button').length===2 && !document.querySelector('#list').textContent.includes('12-03 15:00')");
            await Shot("delete-5-reopened");
            await core.ExecuteScriptAsync("document.querySelector('#back').click()");
            for(int n=0;typeof(OriginalUiWindow).GetField("recordingPage",flags)!.GetValue(window)!=null;n++){
                if(n>=80)throw new IOException("Reader did not close before navigation");
                await Task.Delay(50);
            }
            await window.Core.ExecuteScriptAsync("document.querySelector('[data-nav=settings]').click()");
            foreach(var (tab,id,prefix) in new[]{("ai","desktop-ai-settings","04"),("todo","desktop-widget-tags-settings","05")}){
                for(int n=0;;n++){
                    if(await window.Core.ExecuteScriptAsync($"!!document.getElementById('{id}')")=="true")break;
                    await window.Core.ExecuteScriptAsync($"document.querySelector('[data-action=settings-tab][data-tab={tab}]:not([aria-pressed=true])')?.click()");
                    if(n>70)throw new IOException("Missing desktop settings: "+tab+" "+await window.Core.ExecuteScriptAsync("document.querySelector('[data-action=settings-tab][aria-pressed=true]')?.outerHTML"));
                    await Task.Delay(120);
                }
                for(int n=0;n<40 && await window.Core.ExecuteScriptAsync("!!document.querySelector('#page-content .skeleton')")=="true";n++)
                    await Task.Delay(150);
                await window.Core.ExecuteScriptAsync($"document.getElementById('{id}').scrollIntoView({{block:'center'}})");
                await Task.Delay(200);
                await new LiveCapture(window,target).Still(prefix+"-settings-"+mode);
            }
            if(card!=null){
                menu.Items[0].PerformClick();
                // 卡片会先显示「正在检查更新…」，等到检查结果出来。
                for(int i=0;i<200 && (!card.IsVisible || ((TextBlock)card.FindName("Message")).Text!="3.11.1 → 3.11.2");i++)await Task.Delay(100);
                if(!card.IsVisible || ((TextBlock)card.FindName("Message")).Text!="3.11.1 → 3.11.2")
                    throw new IOException("The upgraded application did not offer the simulated next version");
                await Task.Delay(450);
                if((((System.Windows.Media.SolidColorBrush)((Border)card).Background).Color.R<128)!=(mode=="dark"))
                    throw new IOException("Update card did not follow the website skin");
                await new LiveCapture(window,target).Still("10-next-"+mode,foreground:card);
                ((Button)card.FindName("Dismiss")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        }
        if(fixture!=null)await CaptureUpdateSettings(window,fixture,menu,target);
    }
    static async Task CaptureUpdateSettings(OriginalUiWindow window,UpdateReleaseFixture fixture,System.Windows.Forms.ContextMenuStrip menu,string directory)
    {
        async Task Until(string js){
            for(int i=0;i<400;i++){
                if(await window.Core.ExecuteScriptAsync(js)=="true")return;
                await Task.Delay(50);
            }
            throw new IOException("Update settings did not reach "+js+" page said "+
                await window.Core.ExecuteScriptAsync("document.querySelector('#desktop-update-line')?.textContent||''"));
        }
        async Task Shot(string name){
            await window.Core.ExecuteScriptAsync("document.getElementById('desktop-update-settings')?.scrollIntoView({block:'center'})");
            await Task.Delay(250);
            await new LiveCapture(window,directory).Still(name);
        }
        try{
            var note=Windows.UI.Notifications.ToastNotificationManager.History.GetHistory(App.ProductionWorkspaceName)
                .FirstOrDefault(item=>item.Tag=="desktop-update" && item.Group=="updates");
            if(note==null)throw new IOException("Windows did not keep the update notification");
            File.WriteAllText(Path.Combine(directory,"update-notification.xml"),note.Content.GetXml());
            await window.Core.ExecuteScriptAsync("document.querySelector('[data-nav=settings]')?.click()");
            await Until("!!document.getElementById('desktop-update-settings')");
            fixture.Newer=false;
            fixture.HoldApi=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            menu.Items[0].PerformClick();
            await Until("document.querySelector('#desktop-update')?.classList.contains('is-checking')===true && document.querySelector('#desktop-update-label')?.textContent.includes('正在检查')");
            await Shot("update-checking");
            fixture.HoldApi.TrySetResult(true);
            await Until("(document.querySelector('#desktop-update-line')?.textContent||'').includes('已是最新（3.11.1）')");
            await Shot("update-latest");
            fixture.Newer=true;fixture.RejectDigest=true;
            fixture.StallDownload=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            menu.Items[0].PerformClick();
            await Until("(()=>{const t=document.querySelector('#desktop-update-line')?.textContent||'';const m=t.match(/下载中\\s+(\\d+)%/);return !!(m&&Number(m[1])>=20&&t.includes('3.11.2'));})()");
            var surface=(Panel)typeof(OriginalUiWindow).GetField("windowSurface",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
            var corner=surface.Children.OfType<FrameworkElement>().Single(c=>c.GetType().Name=="UpdateCard");
            var progress=(ProgressBar)corner.FindName("Progress");
            string Corner()=>((TextBlock)corner.FindName("Message")).Text;
            bool Downloading()=>corner.IsVisible && progress.IsVisible && progress.Value>=20 && Corner()==$"正在下载 3.11.2 · {(int)progress.Value}%" &&
                !((Button)corner.FindName("Install")).IsVisible;
            if(!Downloading())throw new IOException($"No download progress in the corner: '{Corner()}' {progress.Value}");
            await Shot("update-downloading");
            ((Button)corner.FindName("Dismiss")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(corner.IsVisible)throw new IOException("Dismiss did not hide the download progress");
            menu.Items[0].PerformClick();
            if(!Downloading())throw new IOException("Checking again did not bring the download progress back");
            fixture.StallDownload.TrySetResult(true);
            await Until("(document.querySelector('#desktop-update-line')?.textContent||'').includes('校验失败') && document.querySelector('#desktop-update-retry')?.style.display!=='none'");
            await Shot("update-failed-retry");
            fixture.RejectDigest=false;
            menu.Items[0].PerformClick();
            await Until("(document.querySelector('#desktop-update-line')?.textContent||'').includes('有可用更新 3.11.2')");
            await Shot("update-ready");
        }finally{
            fixture.HoldApi?.TrySetResult(true);
            fixture.StallDownload?.TrySetResult(true);
        }
    }
}
