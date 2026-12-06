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
        return Run(args[0],args[1]);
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
    static int Run(string installed,string evidence){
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
        var recorder=new WidgetRecorder(root,_=>new Tone(tone),http);
        var library=new RecordingLibrary(recorder.Store);
        var keys=recorder.Keys;
        owner.AttachRecorder(recorder);
        void KeyShots(string label){
            using var theme=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var old=theme.GetValue("AppsUseLightTheme");
            try{
                foreach(var mode in new[]{"Light","Dark"}){
                    theme.SetValue("AppsUseLightTheme",mode=="Light"?1:0);
                    var dialog=new RecordingKeysWindow(keys){Owner=owner};dialog.Show();
                    Shot(dialog,evidence,label+"-"+mode);dialog.Close();
                }
            }finally{if(old==null)theme.DeleteValue("AppsUseLightTheme");else theme.SetValue("AppsUseLightTheme",old);}
        }
        var code=1;
        owner.Loaded+=async (_,_)=>{
            try{
                await Wait(()=>Children<Button>(owner).Any(b=>Equals(b.Content,"录音 ▾")));
                var label=Children<Button>(owner).First(b=>Equals(b.Content,"录音 ▾"));
                Shot(owner,evidence,"00-first-launch");
                label.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));var menu=label.ContextMenu!;
                var start=(MenuItem)menu.Items[0];menu.IsOpen=false;
                var setup=owner.Dispatcher.InvokeAsync(()=>start.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));
                await Wait(()=>app.Windows.OfType<RecorderSettings>().Any());
                var w=app.Windows.OfType<RecorderSettings>().Single();
                Shot(w,evidence,"01-folder");
                Children<PasswordBox>(w).Single().Password="AIza00000000000000000000000000invalid";
                Click(w,"保存");Shot(w,evidence,"01b-key-checking");
                await Wait(()=>Children<TextBlock>(w).Any(t=>t.Text.Contains("这把钥匙用不了")));
                Shot(w,evidence,"01c-key-invalid");
                if(keys.List().Keys.Count!=0)throw new IOException("Rejected key was saved");
                Children<PasswordBox>(w).Single().Password="synthetic:key+first-a1b2";
                Click(w,"保存");await Wait(()=>!Children<PasswordBox>(w).Any());Shot(w,evidence,"02-key-saved");
                if(Children<PasswordBox>(w).Any() || !Children<TextBlock>(w).Any(t=>t.Text.Contains("已保存")))throw new IOException("Missing key receipt");
                KeyShots("01-added");
                Click(w,"开始录音");await setup;
                await Wait(()=>label.Content?.ToString()?.Contains("00:01")==true);Shot(owner,evidence,"03-recording");
                model.Hold=new(TaskCreationOptions.RunContinuationsAsynchronously);
                label.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>model.Processing);
                ((MenuItem)menu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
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
                await Wait(()=>library.List().Count(r=>r.Archived)==1);
                await StatusShots("整理好了","02-completed");
                await reader.ExecuteScriptAsync("document.getElementById('back').click()");
                Shot(owner,evidence,"04-finished");
                var manager=new RecordingKeysWindow(keys){Owner=owner};manager.Show();
                Children<TextBox>(manager).Single().Text="备用号";
                Children<PasswordBox>(manager).Single().Password="AIza00000000000000000000000000second-c3d4";
                Click(manager,"添加并使用");await Wait(()=>keys.List().Keys.Count==2);Shot(manager,evidence,"05-two-keys");
                Click(manager,"使用");Shot(manager,evidence,"06-switched");
                manager.Close();
                model.RejectFirst=true;
                for(int n=0;n<2;n++){
                    var job=new RecordingJob{Phase="queued",Status="已存本机 · 请在录音设置连接 Drive",Seconds=1,Started=DateTimeOffset.Now.AddMinutes(-n-1)};
                    string dir=Directory.CreateDirectory(library.DirectoryFor(job.Id)).FullName;
                    File.Copy(tone,Path.Combine(dir,RecordingFiles.Audio));job.Save(dir);
                }
                // Reopen the real recorder to exercise startup processing of both old jobs.
                await recorder.Shutdown();
                recorder=new WidgetRecorder(root,_=>new Tone(tone),http);
                await Wait(()=>library.List().Count(r=>r.Archived)==3);
                var current=keys.List();
                if(current.Keys.Single(k=>k.Id==current.Current).Name!="备用号" || !current.Notice.Contains("已自动换成「备用号」"))throw new IOException("Quota did not switch keys");
                foreach(var row in library.List()){
                    var job=library.Read(row.Id);
                    var files=Directory.GetFiles(RecordingFolder.DirectoryFor(job.SyncRoot,job));
                    if(files.Length!=4)throw new IOException("Expected four archived files");
                }
                manager=new RecordingKeysWindow(keys){Owner=owner};manager.Show();
                Shot(manager,evidence,"07-auto-switch");
                model.RejectAll=true;
                var extra=new RecordingJob{Phase="queued",Seconds=1};
                var extraDir=Directory.CreateDirectory(library.DirectoryFor(extra.Id)).FullName;
                File.Copy(tone,Path.Combine(extraDir,RecordingFiles.Audio));extra.Save(extraDir);
                await recorder.Retry(extra.Id);
                manager.Close();manager=new RecordingKeysWindow(keys){Owner=owner};manager.Show();
                if(!keys.List().Notice.Contains("所有钥匙"))throw new IOException("Missing exhausted key notice");
                Shot(manager,evidence,"07b-all-keys-exhausted");
                var toast=Windows.UI.Notifications.ToastNotificationManager.History.GetHistory(App.ProductionWorkspaceName)
                    .FirstOrDefault(t=>t.Tag=="recorder-keys" && t.Content.GetXml().Contains("所有钥匙"));
                if(toast==null)throw new IOException("No quota notification in Windows history");
                File.WriteAllText(Path.Combine(evidence,"quota-toast.xml"),toast.Content.GetXml());
                Click(manager,"删除");Shot(manager,evidence,"08a-confirm-key-deletion");Click(manager,"确认删除");Shot(manager,evidence,"08-key-deleted");
                if(keys.List().Keys.Count!=1)throw new IOException("Key not deleted");
                manager.Close();
                using(var theme=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")){
                    var old=theme.GetValue("AppsUseLightTheme");
                    try{
                        theme.SetValue("AppsUseLightTheme",0);
                        File.WriteAllText(Path.Combine(recorder.Store,"sync-folder.txt"),Path.Combine(root,"unmounted-drive"));
                        var missing=new RecorderSettings(recorder.Store,"",()=>{},keys){Owner=owner};missing.Show();
                        Shot(missing,evidence,"09-dark-folder-missing");missing.Close();
                        var darkKeys=new RecordingKeysWindow(keys){Owner=owner};darkKeys.Show();Shot(darkKeys,evidence,"10-dark-key-manager");
                        Click(darkKeys,"删除");Shot(darkKeys,evidence,"11-last-key-confirm");Click(darkKeys,"取消");darkKeys.Close();
                    }finally{if(old==null)theme.DeleteValue("AppsUseLightTheme");else theme.SetValue("AppsUseLightTheme",old);}
                }
                // Model a 3.9.1 credential previously rejected by the client-side format check.
                foreach(var entry in keys.List().Keys.ToArray())keys.Delete(entry.Id);
                keys.Add("原有钥匙","synthetic:legacy+restored","用不了");
                File.Delete(Path.Combine(recorder.Store,"key-check-392"));
                await recorder.Shutdown();
                recorder=new WidgetRecorder(root,_=>new Tone(tone),http);
                await Wait(()=>keys.List().Keys.Single().State=="可以用" && keys.List().Notice.Contains("重新检查"));
                KeyShots("01-restored");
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
        public bool RejectFirst,RejectAll;
        internal TaskCompletionSource? Hold;
        internal volatile bool Processing;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel){
            using var body=JsonDocument.Parse(await request.Content!.ReadAsStreamAsync(cancel));
            if(!body.RootElement.GetProperty("contents")[0].GetProperty("parts").EnumerateArray().Any(part=>part.TryGetProperty("inline_data",out _))){
                await Task.Delay(300,cancel);
                return new HttpResponseMessage(request.Headers.GetValues("x-goog-api-key").Single().Contains("invalid")?HttpStatusCode.BadRequest:HttpStatusCode.OK);
            }
            Processing=true;
            if(Hold!=null)await Hold.Task.WaitAsync(cancel);
            if(RejectAll || RejectFirst && request.Headers.GetValues("x-goog-api-key").Single().EndsWith("a1b2"))
                return new HttpResponseMessage((HttpStatusCode)429);
            var text=JsonSerializer.Serialize(new {transcript="0:00 合成音轨",analysis="合成录音验收"});
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new {
                candidates=new[]{new {finishReason="STOP",content=new {parts=new[]{new {text}}}}}}))};
        }
    }
}
