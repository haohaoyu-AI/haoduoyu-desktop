using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class WebsiteEvidence
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr FindWindow(string className,string title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint process);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    static T? Find<T>(DependencyObject parent, Func<T,bool> match) where T : DependencyObject
    {
        if (parent is T value && match(value)) return value;
        for (var n = 0; n < VisualTreeHelper.GetChildrenCount(parent); n++)
            if (Find(VisualTreeHelper.GetChild(parent, n), match) is T found) return found;
        return null;
    }

#if WIDGET_ACCEPTANCE || LOGIN_ACCEPTANCE
    internal sealed class AcceptanceTone : Haoduoyu.OriginalUi.Recorder.IRecordingCapture
    {
        public Task Start(string directory)
        {
            var tone = Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!, "recording-tone.mp3");
            File.Copy(tone, Path.Combine(directory, Haoduoyu.OriginalUi.Recorder.RecordingFiles.Audio));
            return Task.CompletedTask;
        }
        public Task Stop() => Task.CompletedTask;
        public Task Pause() => Task.CompletedTask;
        public Task Resume() => Task.CompletedTask;
        public double? Level => .3;
        public void Dispose() { }
    }

    private sealed class IsolatedRecordingTransport : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,
            System.Threading.CancellationToken cancel) => Task.FromResult(new System.Net.Http.HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
#endif

    internal static int Run(Application app, AssetCatalog assets, string phase, string evidence)
    {
        if (Dns.GetHostAddresses("haoduoyu.xyz").Any(ip => !IPAddress.IsLoopback(ip))) throw new IOException("Live site is not isolated");
        var fresh = phase == "website-clean-install";
        var backupTest = phase is "website-backup-failure" or "website-backup-retry";
        var root = Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,
            backupTest ? "backup-retry-profile" : fresh ? "fresh-install-profile" : "live-website-profile");
        if (fresh && Directory.Exists(root)) throw new IOException("Fresh-install scenario requires a new user profile");
        var profile = FileSystemTrust.PrepareProfile(root);
        var focusFile=Path.Combine(Path.GetDirectoryName(profile)!,"System","focus-workspace.json");
        var focusStart=new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-1).AddHours(2),TimeSpan.Zero);
        var overlapId=Guid.NewGuid();
        if(phase=="website-replay"){
            // Reopen with the format written before overlap handling was introduced.
            object Record(Guid id,DateTimeOffset start)=>new {id,startedAt=start,endedAt=start.AddMinutes(1),
                focusedSeconds=60,label="合成离线补交"};
            var pending=new[]{Record(Guid.NewGuid(),focusStart),Record(overlapId,focusStart),Record(Guid.NewGuid(),focusStart.AddMinutes(2))};
            Directory.CreateDirectory(Path.GetDirectoryName(focusFile)!);
            File.WriteAllText(focusFile,JsonSerializer.Serialize(new {timer=new {minutes=30},pending}));
        }
        var backupFolder = Path.Combine(Path.GetDirectoryName(profile)!, "3.5-3.6 本机旧记录");
        if (phase == "website-backup-failure") File.WriteAllText(backupFolder,"保留合成原文");
        var window = new OriginalUiWindow(assets, profile, Path.Combine(profile,"Recovery"),false);
        // WindowEvidence also builds against the previous installed MSI.
        typeof(OriginalUiWindow).GetProperty("LiveWebsite", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window,true);
        typeof(OriginalUiWindow).GetProperty("IsolatedWebsiteFixture",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(window,true);
        var draftFile=Path.Combine(Path.GetDirectoryName(profile)!,"断网草稿.json");
        var syntheticFile=Path.Combine(evidence,"synthetic-draft.json");
        var submitDraft=phase is "website-updated" or "website-replay";
        if(submitDraft) File.Copy(syntheticFile,draftFile,true);
        var confirm=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(150)};
        if(submitDraft) {
            confirm.Tick+=(_,_)=>{
                var hwnd=FindWindow("#32770","将断网草稿交给网站，添加为待办？");
                if(hwnd!=IntPtr.Zero && GetWindowThreadProcessId(hwnd,out var process)!=0 && process==(uint)Environment.ProcessId)
                    PostMessage(hwnd,0x0111,(IntPtr)6,IntPtr.Zero);
            };
            confirm.Start();
        }
        int code = 1;
        window.Loaded += async (_, _) => {
            try {
                if (phase == "website-first-offline" || fresh) {
                    TextBox? editor = null;
                    for (int n=0;n<150 && editor == null;n++) {
                        await Task.Delay(200);
                        editor = Find<TextBox>(window, box=>box.MaxLength == 500);
                    }
                    if (editor == null) throw new IOException("Bundled offline editor missing: "+window.LastFailure);
                    var folder=Path.Combine(Path.GetDirectoryName(profile)!,"3.5-3.6 本机旧记录");
                    void Check(string file, string expected) {
                        if(!File.ReadAllText(Path.Combine(folder,file)).Contains(expected,StringComparison.Ordinal))throw new IOException("Missing migrated "+expected);
                    }
                    if (fresh) {
                        using var manifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder,"清单.json")));
                        if(manifest.RootElement.EnumerateObject().Any()) throw new IOException("Fresh-install profile contained old records");
                    } else {
                        Check("entities.jsonl","synthetic-old-note");Check("outbox.jsonl","synthetic-uncertain");
                        Check("conflicts.jsonl","preserve local");Check("conflicts.jsonl","preserve website");Check("本机编辑草稿.json","synthetic-editor-text");
                        if(!File.Exists(Path.Combine(Path.GetDirectoryName(profile)!,"挂件待确认","dada0000-0000-4000-8000-000000000001.json")))
                            throw new IOException("Historical note not retained in review");
                    }
                    editor.Text = "断网首装合成待办";
                    var draft=Path.Combine(Path.GetDirectoryName(profile)!,"断网草稿.json");
                    var bytes=File.ReadAllBytes(draft);
                    using var saved=JsonDocument.Parse(bytes);
                    if(saved.RootElement.GetProperty("Text").GetString()!=editor.Text) throw new IOException("Offline draft differed");
                    editor.UpdateLayout();
                    var bitmap=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
                    bitmap.Render(window);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using(var stream=File.Create(Path.Combine(evidence,phase+".png")))encoder.Save(stream);
                    // Keep the upgrade fixture draft aside while independently measuring the real service worker.
                    if(!fresh)File.Move(draft,syntheticFile,true);
                } else {
                    await window.Ready.WaitAsync(TimeSpan.FromSeconds(95));
                    if (new Uri(window.Core.Source).Host!="haoduoyu.xyz") throw new IOException("Wrong top-level origin");
                    async Task<JsonElement> Evaluate(string expression) {
                        var raw=await window.Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                            JsonSerializer.Serialize(new {expression,awaitPromise=true,returnByValue=true}));
                        using var json=JsonDocument.Parse(raw);
                        if(json.RootElement.TryGetProperty("exceptionDetails",out var error))throw new IOException(error.ToString());
                        return json.RootElement.GetProperty("result").GetProperty("value").Clone();
                    }
                    var version=(await Evaluate("document.querySelector('meta[name=haoduoyu-shell-version]').content")).GetString();
                    var oldVersion=Path.Combine(evidence,"website-A.txt");
                    if (phase == "website-backup-failure") {
                        await Evaluate("document.querySelector('[data-nav=settings]').click();true");
                        for(int n=0;n<70;n++){
                            if((await Evaluate("document.querySelector('#desktop-settings-info')?.textContent.includes('旧资料备份')===true")).GetBoolean())break;
                            if(n==69)throw new IOException("Website settings did not display the backup warning");
                            await Task.Delay(150);
                        }
                        if (Find<Button>(window,b=>b.Content as string=="旧资料待处理")!=null ||
                            File.ReadAllText(backupFolder)!="保留合成原文")
                            throw new IOException("Backup failure must preserve the original and show the warning while the site is usable");
                        File.Move(backupFolder,backupFolder+".fixture");
                    }
                    if (phase == "website-backup-retry" && (!File.Exists(Path.Combine(backupFolder,"清单.json")) ||
                        Find<Button>(window,b=>b.Content as string=="旧资料待处理")!=null))
                        throw new IOException("Backup did not succeed on restart");
                    if(phase=="website-online"){
                        await Evaluate("(async()=>{await navigator.serviceWorker.ready;return true})()");
                        File.WriteAllText(oldVersion,version);
                    }
                    if(phase=="website-offline-reopen" && version!=File.ReadAllText(oldVersion))throw new IOException("Offline shell changed");
                    if(phase=="website-refresh"){
                        if(!(await Evaluate("fetch('/api/v1/auth/me').then(r=>r.ok)")).GetBoolean())throw new IOException("Still offline");
                        var reloaded = new TaskCompletionSource<bool>();
                        void OnNavigation(object? sender, CoreWebView2NavigationCompletedEventArgs args) => reloaded.TrySetResult(args.IsSuccess);
                        window.Core.NavigationCompleted += OnNavigation;
                        try {
                            window.Core.Reload();
                            if (!await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(20))) throw new IOException("Reload navigation failed");
                        } finally { window.Core.NavigationCompleted -= OnNavigation; }
                        for (int attempt = 0; attempt < 100; attempt++) {
                            if ((await Evaluate("!!document.querySelector('.shell[data-user] #main')")).GetBoolean()) break;
                            await Task.Delay(150);
                        }
                        if(!(await Evaluate("!!document.querySelector('.shell[data-user] #main')")).GetBoolean())throw new IOException("Refresh failed");
                    }
                    if(phase is "website-update-check" or "website-bad-update-check"){
                        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"website-version.txt"),phase=="website-update-check"?"B":"C");
                        await Evaluate("(async()=>{const r=await navigator.serviceWorker.ready;await r.update();for(let n=0;n<100&&r.installing;n++)await new Promise(f=>setTimeout(f,100));return true})()");
                    }
                    if(phase=="website-cached-recovery" && version!=File.ReadAllText(Path.Combine(evidence,"website-B.txt")))
                        throw new IOException("Automatic cache recovery did not open the last ready shell");
                    if(submitDraft){
                        for(int i=0;i<100&&File.Exists(draftFile);i++)await Task.Delay(200);
                        if(File.Exists(draftFile))throw new IOException("The website did not acknowledge the offline draft");
                        using var draft=JsonDocument.Parse(File.ReadAllBytes(syntheticFile));
                        var date=draft.RootElement.GetProperty("Date").GetString();
                        var id=draft.RootElement.GetProperty("Id").GetGuid();
                        var day=await Evaluate("haoduoyuDesktop.readTodos("+JsonSerializer.Serialize(date)+")");
                        var matches=day.GetProperty("items").EnumerateArray().Where(row=>row.GetProperty("id").GetGuid()==id).ToArray();
                        if(matches.Length!=1 || matches[0].GetProperty("text").GetString()!="断网首装合成待办")
                            throw new IOException("Expected exactly one matching draft and its original text");
                    }
                    if(phase=="website-acceptance"){
#if WIDGET_ACCEPTANCE
                        using var transport = new System.Net.Http.HttpClient(new IsolatedRecordingTransport());
                        var recorder = new Haoduoyu.OriginalUi.Recorder.WidgetRecorder(root, _ => new AcceptanceTone(), transport);
                        window.AttachRecorder(recorder);
                        recorder.Keys.Add("验收音轨", "synthetic:widget-test", "可以用");
                        var key = recorder.Keys.List().Current;
                        var selection = Haoduoyu.OriginalUi.Recorder.RecordingFolder.SelectionFile(recorder.Store,recorder.Reporter.Identity.Owner);
                        File.WriteAllText(selection, Path.Combine(root,"unmounted-fixture"));
                        try {
                            await WidgetEvidence.Upgraded(window,evidence);
                            var saved = new Haoduoyu.OriginalUi.Recorder.RecordingLibrary(recorder.Store).List().Single();
                            if(!saved.Unclassified)throw new IOException("Widget audio must wait for classification");
                            typeof(OriginalUiWindow).GetMethod("CloseRecordings",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,null);
                            await recorder.Delete(saved.Id,false);
                        } finally {
                            recorder.Keys.Delete(key);
                            File.Delete(selection);
                        }
                        await RecordingEvidence.Check(window,root,evidence,showUpdate:true);
#else
                        throw new InvalidOperationException("Acceptance requires the current installed recorder.");
#endif
                    }
                    if(phase=="website-updated"){
                        if(version==File.ReadAllText(oldVersion))throw new IOException("Restart still shows the previous site");
                        if(!(await Evaluate("window.haoduoyuDesktop?.version===1")).GetBoolean())throw new IOException("Desktop bridge unavailable");
                        File.WriteAllText(Path.Combine(evidence,"website-B.txt"),version);
                        var media = await Evaluate("""
                            (async()=>{
                                const stream = await navigator.mediaDevices.getUserMedia({audio:true});
                                const audio = stream.getAudioTracks().some(track=>track.readyState==='live');
                                stream.getTracks().forEach(track=>track.stop());
                                try {
                                    const video = await navigator.mediaDevices.getUserMedia({video:true});
                                    video.getTracks().forEach(track=>track.stop());
                                    return false;
                                } catch (error) { return audio && error.name==='NotAllowedError'; }
                            })()
                            """);
                        if (!media.GetBoolean()) throw new IOException("Expected microphone access only on the trusted document");
                        File.WriteAllText(Path.Combine(evidence,"website-microphone.txt"),"顶层网页已取得合成麦克风音轨，摄像头请求被拒绝。");
                        await WebsiteParity.Compare(window.Core,evidence);
                        await WidgetEvidence.LiveWebsite(window,Evaluate,evidence);
                        await WebsiteMigrationEvidence.Verify(window,Evaluate);
                        await RecordingEvidence.Check(window,root,evidence);
                    }
                    if(phase=="website-replay"){
                        for(int n=0;;n++){
                            using var local=JsonDocument.Parse(File.ReadAllBytes(focusFile));
                            if(local.RootElement.GetProperty("pending").GetArrayLength()==0){
                                var skipped=local.RootElement.GetProperty("skipped").EnumerateArray().Single();
                                if(skipped.GetProperty("id").GetGuid()!=overlapId || skipped.GetProperty("code").GetString()!="FOCUS_OVERLAP")
                                    throw new IOException("Unexpected offline focus rejection log");
                                break;
                            }
                            if(n>=120)throw new IOException("Offline focus queue did not drain: "+local.RootElement);
                            await Task.Delay(250);
                        }
                        var filter=JsonSerializer.Serialize(new {period="day",date=focusStart.ToString("yyyy-MM-dd"),label="合成离线补交"});
                        var summary=await Evaluate("haoduoyuDesktop.focusSummary("+filter+")");
                        if(summary.GetProperty("total_seconds").GetInt32()!=120 || summary.GetProperty("session_count").GetInt32()!=2)
                            throw new IOException("Expected exactly two non-overlapping minutes");
                        File.WriteAllText(Path.Combine(evidence,"widget-focus-overlap.txt"),"三条离线专注重启后补交，重叠一条已记日志并出队，网站共计两条、120 秒。");
                    }
                    await using var image=File.Create(Path.Combine(evidence,phase+".png"));
                    await window.Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,image);
                }
                File.WriteAllText(Path.Combine(evidence,phase+".txt"),"通过 "+phase);
                code=0;
            } catch(Exception e){ File.WriteAllText(Path.Combine(evidence,phase+"-error.txt"),e.ToString());Console.Error.WriteLine(e); }
            confirm.Stop();
            typeof(OriginalUiWindow).GetField("closeAuthorized", BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(window,true);
            window.Close();
            app.Shutdown(code);
        };
        window.Show();
        app.Run();
        return code;
    }
}
