using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using Haoduoyu.OriginalUi.Recorder;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using System.Runtime.InteropServices;

internal static class Program
{
    [STAThread] static int Main(string[] args){
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true")return 2;
        AssemblyLoadContext.Default.Resolving+=(_,name)=>{
            var file=Path.Combine(args[0],name.Name+".dll");
            return File.Exists(file)?AssemblyLoadContext.Default.LoadFromAssemblyPath(file):null;
        };
        NativeLibrary.Load(Path.Combine(args[0],"WebView2Loader.dll"));
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",args[0]+Path.DirectorySeparatorChar);
        return Run(args[0],args[1],args[2]);
    }
    static IEnumerable<T> Children<T>(DependencyObject node) where T:FrameworkElement{
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){
            var child=VisualTreeHelper.GetChild(node,i);
            if(child is T match && match.IsVisible)yield return match;
            foreach(var next in Children<T>(child))yield return next;
        }
    }
    static void Click(Window w,string name)=>Children<Button>(w).First(b=>Equals(b.Content,name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void Shot(Window w,string evidence,string name){
        w.UpdateLayout();
        var image=new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth),(int)Math.Ceiling(w.ActualHeight),96,96,PixelFormats.Pbgra32);
        image.Render(w);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
        using var output=File.Create(Path.Combine(evidence,name+".png"));encoder.Save(output);
    }
    static async Task Wait(Func<bool> ready){
        for(int i=0;i<200;i++){if(ready())return;await Task.Delay(50);}
        throw new IOException("Expected recording setup state not reached");
    }
    static int Run(string installed,string evidence,string workspace){
        Directory.CreateDirectory(evidence);
        var root=Directory.CreateTempSubdirectory().FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        using var manifest=typeof(App).Assembly.GetManifestResourceStream("HostAssetManifest")!;
        using var stream=new MemoryStream();manifest.CopyTo(stream);
        var assets=AssetCatalog.Load(Path.Combine(installed,"site"),stream.ToArray());
        var owner=new OriginalUiWindow(assets,FileSystemTrust.PrepareProfile(root),Path.Combine(root,"Recovery"),false)
            {Title="好多鱼工作台",LiveWebsite=true,IsolatedWebsiteFixture=true};
        var tone=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"recording-tone.mp3");
        var model=new Model();
        using var http=new HttpClient(model);
        var recorder=new WidgetRecorder(workspace,_=>new Tone(tone),http);
        var library=new RecordingLibrary(recorder.Store);
        var keys=recorder.Keys;
        owner.AttachRecorder(recorder);
        RecordingFolder.Select(recorder.Store,Path.Combine(root,"同步文件夹"));
        var old=keys.List();
        if(old.Keys.Count==0 && workspace.EndsWith("preview-recording-walkthrough")){
            keys.Add("升级验收合成钥匙",Guid.NewGuid().ToString("N")+"1234");
            old=keys.List();
        }
        var local=old.Keys.Single();
        model.Expected=keys.Secret(local.Id);
        var code=1;
        owner.Loaded+=async (_,_)=>{
            try{
                await Wait(()=>Children<Button>(owner).Any(b=>Equals(b.Content,"\uE720")));
                var label=Children<Button>(owner).First(b=>Equals(b.Content,"\uE720"));
                Shot(owner,evidence,"00-first-launch");
                async Task Until(string expression){
                    for(int n=0;n<300;n++){
                        if(Children<WebView2CompositionControl>(owner).Any(b=>b.CoreWebView2!=null) && await owner.Core.ExecuteScriptAsync(expression)=="true")return;
                        await Task.Delay(100);
                    }
                    throw new IOException("Settings control did not reach expected state");
                }
                await Until("!!document.querySelector('[data-nav=settings]')");
                await owner.Core.ExecuteScriptAsync("document.querySelector('[data-nav=settings]').click()");
                await Until("!!document.querySelector('[data-action=settings-tab][data-tab=ai]')");
                await owner.Core.ExecuteScriptAsync("document.querySelector('[data-action=settings-tab][data-tab=ai]').click()");
                await Until("!!document.querySelector('#desktop-import-keys')?.offsetWidth");
                await owner.Core.ExecuteScriptAsync("document.querySelector('#desktop-ai-settings').scrollIntoView({block:'center'})");
                async Task PageShot(CoreWebView2 core,string name){
                    await Task.Delay(200);
                    using var f=File.Create(Path.Combine(evidence,name+".png"));
                    await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,f);
                }
                await PageShot(owner.Core,"01-待搬迁");
                var xy=JsonSerializer.Deserialize<double[]>(await owner.Core.ExecuteScriptAsync("(()=>{let r=document.querySelector('#desktop-import-keys').getBoundingClientRect();return [r.x+r.width/2,r.y+r.height/2]})()"))!;
                foreach(var type in new[]{"mousePressed","mouseReleased"})
                    await owner.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",JsonSerializer.Serialize(new{type,x=xy[0],y=xy[1],button="left",clickCount=1}));
                await Until("document.querySelector('#desktop-migration-notice').textContent.includes('已删除') && !document.querySelector('#desktop-import-keys').offsetWidth");
                if(keys.Secret(local.Id)!="" || keys.List().Keys.Count!=0)throw new IOException("Local copy still present");
                await PageShot(owner.Core,"02-已搬迁");
                label.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>label.Content?.ToString()?.Contains("00:01")==true);Shot(owner,evidence,"03-recording");
                model.Hold=new(TaskCreationOptions.RunContinuationsAsynchronously);
                label.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>model.Processing);
                typeof(OriginalUiWindow).GetMethod("ShowRecordings",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(owner,[null]);
                await Wait(()=>Children<WebView2CompositionControl>(owner).Any(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true));
                var reader=Children<WebView2CompositionControl>(owner).Single(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true).CoreWebView2;
                async Task StatusShots(string status,string label){
                    for(int n=0;;n++){
                        if(await reader.ExecuteScriptAsync("document.getElementById('status')?.textContent==="+JsonSerializer.Serialize(status))=="true")break;
                        if(n==100)throw new IOException("Recording reader did not reach "+status);
                        await Task.Delay(100);
                    }
                    foreach(var mode in new[]{"light","dark"}){
                        await reader.ExecuteScriptAsync("document.documentElement.style.colorScheme='"+mode+"'");
                        await Task.Delay(150);
                        using var file=File.Create(Path.Combine(evidence,label+"-"+mode+".png"));
                        await reader.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
                    }
                }
                try{await StatusShots("转写中","02-transcribing");}finally{model.Hold.TrySetResult();}
                await Wait(()=>library.List().Any(r=>r.Status.Contains("已改用 Gemini")));
                await StatusShots("整理好了 · 已改用 Gemini","05-整理好了");
                await reader.ExecuteScriptAsync("document.getElementById('back').click()");
                Shot(owner,evidence,"04-finished");
                var archived=library.Read(library.List().First(r=>r.Status.Contains("已改用 Gemini")).Id);
                if(Directory.GetFiles(RecordingFolder.DirectoryFor(archived.SyncRoot,archived)).Length!=4)
                    throw new IOException("Missing archived files");
                var folder=RecordingFolder.DirectoryFor(archived.SyncRoot,archived);
                using var explorer=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe"){ArgumentList={folder}});
                // Explorer starts asynchronously. Wait for its visible file rows before capturing the screen.
                var stems=new[]{"音频","本条说明","语音转文字","AI整理"};
                for(int i=0;;i++){
                    var visible=await Task.Run(()=>{
                        var explorerWindows=AutomationElement.RootElement.FindAll(TreeScope.Children,
                            new PropertyCondition(AutomationElement.ClassNameProperty,"CabinetWClass"));
                        foreach(AutomationElement window in explorerWindows){
                            var names=window.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem))
                                .Cast<AutomationElement>().Select(e=>e.Current.Name).ToArray();
                            if(stems.All(stem=>names.Any(n=>n==stem || n.StartsWith(stem+"."))))return true;
                        }
                        return false;
                    });
                    if(visible)break;
                    if(i==80)throw new IOException("Explorer did not display all four archived files");
                    await Task.Delay(250);
                }
                await Task.Delay(500);
                var bounds=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                using(var image=new System.Drawing.Bitmap(bounds.Width,bounds.Height)){
                    using(var g=System.Drawing.Graphics.FromImage(image))g.CopyFromScreen(bounds.Location,System.Drawing.Point.Empty,bounds.Size);
                    image.Save(Path.Combine(evidence,"06-同步文件夹.png"),System.Drawing.Imaging.ImageFormat.Png);
                }
                owner.Activate();model.Offline=true;
                label.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>label.Content?.ToString()?.Contains("00:01")==true);
                label.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>library.List().Any(r=>r.HasAudio && r.Status.Contains("等待网络恢复")));
                var pending=library.List().First(r=>r.Status.Contains("等待网络恢复"));
                typeof(OriginalUiWindow).GetMethod("ShowRecordings",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(owner,[pending.Id]);
                await Wait(()=>Children<WebView2CompositionControl>(owner).Any(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true));
                reader=Children<WebView2CompositionControl>(owner).Single(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true).CoreWebView2;
                await StatusShots(pending.Status,"07-断网待处理");
                await recorder.Shutdown();code=0;
            }catch(Exception e){Console.Error.WriteLine(e);File.WriteAllText(Path.Combine(evidence,"error.txt"),e.ToString());}
            finally{app.Shutdown(code);}
        };
        owner.Show();app.Run();return code;
    }
    sealed class Tone(string source):IRecordingCapture{
        public Task Start(string dir){File.Copy(source,Path.Combine(dir,RecordingFiles.Audio));return Task.CompletedTask;}
        public Task Stop()=>Task.CompletedTask;
        public void Dispose(){}
    }
    sealed class Model:HttpMessageHandler{
        internal string Expected="";
        internal bool Offline;
        internal TaskCompletionSource? Hold;
        internal volatile bool Processing;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel){
            HttpResponseMessage Ok(object data)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new {data}))};
            if(request.RequestUri!.Host!="haoduoyu.xyz")throw new IOException("Unexpected destination");
            switch(request.RequestUri.AbsolutePath){
                case "/api/v1/ai-keys":return Ok(new {keys=Array.Empty<object>(),serverDefaultOpenAi=true});
                case "/api/v1/ai-keys/import":
                    using(var json=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancel))){
                        var entry=json.RootElement.GetProperty("keys").EnumerateArray().Single();
                        if(entry.GetProperty("key").GetString()!=Expected)throw new IOException("Import value differs");
                        return Ok(new {keys=new[]{new {type="gemini",note=entry.GetProperty("note").GetString(),last4=Expected[^4..]}}});
                    }
                case "/api/v1/recording/process":
                    if(Offline)throw new HttpRequestException();
                    Processing=true;
                    if(Hold!=null)await Hold.Task.WaitAsync(cancel);
                    return Ok(new {transcript="0:00 合成音轨",analysis="合成录音验收",notice="已改用 Gemini"});
                default:throw new IOException("Unexpected endpoint");
            }
        }
    }
}
