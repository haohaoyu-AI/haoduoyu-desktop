using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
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
        var keys=new RecordingKeys(recorder.Store);
        owner.AttachRecorder(recorder);
        var code=1;
        owner.Loaded+=async (_,_)=>{
            try{
                await Wait(()=>Children<Button>(owner).Any(b=>Equals(b.Content,"开始录音")));
                var label=Children<Button>(owner).First(b=>Equals(b.Content,"开始录音"));
                Shot(owner,evidence,"00-first-launch");
                var setup=owner.Dispatcher.InvokeAsync(()=>label.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                await Wait(()=>app.Windows.OfType<RecorderSettings>().Any());
                var w=app.Windows.OfType<RecorderSettings>().Single();
                Shot(w,evidence,"01-folder");
                Children<PasswordBox>(w).Single().Password="synthetic-first-a1b2";
                Click(w,"保存密钥");Shot(w,evidence,"02-key-saved");
                if(Children<PasswordBox>(w).Any() || !Children<TextBlock>(w).Any(t=>t.Text.Contains("已保存")))throw new IOException("Missing key receipt");
                Click(w,"开始录音");await setup;
                await Wait(()=>Equals(label.Content,"停止录音"));Shot(owner,evidence,"03-recording");
                label.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>library.List().Count(r=>r.Archived)==1);
                Shot(owner,evidence,"04-finished");
                var manager=new RecordingKeysWindow(keys){Owner=owner};manager.Show();
                Children<TextBox>(manager).Single().Text="备用号";
                Children<PasswordBox>(manager).Single().Password="synthetic-second-c3d4";
                Click(manager,"添加并使用");Shot(manager,evidence,"05-two-keys");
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
                if(current.Keys.Single(k=>k.Id==current.Current).Name!="备用号" || !current.Notice.Contains("自动切换"))throw new IOException("Quota did not switch keys");
                foreach(var row in library.List()){
                    var job=library.Read(row.Id);
                    var files=Directory.GetFiles(RecordingFolder.DirectoryFor(job.SyncRoot,job));
                    if(files.Length!=4)throw new IOException("Expected four archived files");
                }
                manager=new RecordingKeysWindow(keys){Owner=owner};manager.Show();
                Shot(manager,evidence,"07-auto-switch");
                Click(manager,"删除");Click(manager,"确认删除");Shot(manager,evidence,"08-key-deleted");
                if(keys.List().Keys.Count!=1)throw new IOException("Key not deleted");
                manager.Close();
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
        public bool RejectFirst;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel){
            if(RejectFirst && request.Headers.GetValues("x-goog-api-key").Single().EndsWith("a1b2"))
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)429));
            var text=JsonSerializer.Serialize(new {transcript="0:00 合成音轨",analysis="合成录音验收"});
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new {
                candidates=new[]{new {finishReason="STOP",content=new {parts=new[]{new {text}}}}}}))});
        }
    }
}
