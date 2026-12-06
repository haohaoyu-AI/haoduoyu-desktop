using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using Forms=System.Windows.Forms;

internal static class Program
{
    [STAThread] static int Main(string[] args){
        if(args.Length!=4 || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true")return 2;
        AssemblyLoadContext.Default.Resolving+=(_,name)=>{
            var file=Path.Combine(args[0],name.Name+".dll");
            return File.Exists(file)?AssemblyLoadContext.Default.LoadFromAssemblyPath(file):null;
        };
        NativeLibrary.Load(Path.Combine(args[0],"WebView2Loader.dll"));
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",args[0]+Path.DirectorySeparatorChar);
        return Run(args[0],args[1],args[2],args[3]);
    }
    sealed class Release(string msi):HttpMessageHandler{
        internal bool Newer;
        internal bool RejectDigest;
        internal int Downloads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel){
            var version=Newer?"3.9.2":"3.9.1";
            var name="Haoduoyu.Desktop-"+version+"-win-x64.msi";
            if(request.RequestUri!.Host=="api.github.com"){
                using var file=File.OpenRead(msi);
                var digest="sha256:"+(RejectDigest?new string('0',64):Convert.ToHexString(SHA256.HashData(file)));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{
                    draft=false,prerelease=false,tag_name="v"+version,assets=new[]{new{name,digest}}
                }))});
            }
            if(request.RequestUri.AbsoluteUri!="https://github.com/haohaoyu-AI/haoduoyu-desktop/releases/download/v"+version+"/"+name)
                throw new InvalidDataException("Unexpected update URL");
            Downloads++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(File.OpenRead(msi))});
        }
    }
    static void Shot(string dir,string name){
        var size=Forms.Screen.PrimaryScreen!.Bounds;
        using var bmp=new Bitmap(size.Width,size.Height);
        using(var g=Graphics.FromImage(bmp))g.CopyFromScreen(size.Location,System.Drawing.Point.Empty,size.Size);
        bmp.Save(Path.Combine(dir,name+".png"),ImageFormat.Png);
    }
    static async Task Wait(Func<bool> predicate){
        for(int n=0;n<400;n++){if(predicate())return;await Task.Delay(50);}
        throw new IOException("Update evidence did not reach expected state");
    }
    static int Run(string appDir,string msi,string exe,string evidence){
        var root=Directory.CreateTempSubdirectory().FullName;
        Directory.CreateDirectory(evidence);
        using var manifest=typeof(App).Assembly.GetManifestResourceStream("HostAssetManifest")!;
        using var bytes=new MemoryStream();manifest.CopyTo(bytes);
        var assets=AssetCatalog.Load(Path.Combine(appDir,"site"),bytes.ToArray());
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var w=new OriginalUiWindow(assets,FileSystemTrust.PrepareProfile(root),Path.Combine(root,"Recovery"),false)
            {Title="好多鱼工作台",LiveWebsite=true,IsolatedWebsiteFixture=true};
        var handler=new Release(msi);
        using var http=new HttpClient(handler);
        int code=1;
        w.Loaded+=async (_,_)=>{
            try{
                w.WatchUpdates(root,http,new Version(3,9,1),package=>{
                    File.WriteAllText(Path.Combine(evidence,"update-directory.txt"),Path.GetDirectoryName(package.FileName));
                    package.InstallAfterExit(Environment.ProcessId);
                    code=0;app.Shutdown();
                });
                var surface=(Panel)typeof(OriginalUiWindow).GetField("windowSurface",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(w)!;
                var card=surface.Children.OfType<UpdateCard>().Single();
                using var menu=TrayMenu.Build(new TraySnapshot("今天",0,[],[]),_=>{},()=>{},()=>{});
                w.AddUpdateMenuItem(menu);await Task.Delay(600);
                menu.Show(Forms.Cursor.Position=new System.Drawing.Point(380,260));
                await Task.Delay(250);Shot(evidence,"10-check-menu");menu.Close();menu.Items[0].PerformClick();
                await Wait(()=>card.IsVisible && card.Message.Text=="已是最新版");await Task.Delay(300);Shot(evidence,"10-current");
                handler.Newer=handler.RejectDigest=true;menu.Items[0].PerformClick();
                await Wait(()=>card.Message.Text.StartsWith("检查更新失败"));
                handler.RejectDigest=false;menu.Items[0].PerformClick();
                await Wait(()=>card.Install.IsVisible && card.Message.Text=="3.9.1 → 3.9.2");
                foreach(var mode in new[]{"light","dark"}){
                    w.Caption.ApplyPalette(mode=="dark"?Colors.Black:Colors.White,false);
                    await Task.Delay(250);Shot(evidence,"10-ready-"+mode);
                }
                card.Dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(card.IsVisible)throw new IOException("Dismiss did not hide the update");
                menu.Items[0].PerformClick();await Wait(()=>card.Install.IsVisible);
                if(handler.Downloads!=2)throw new IOException("Verified installer downloaded twice");
                card.Install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}
        };
        w.Show();app.Run();return code;
    }
}
