using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using Haoduoyu.OriginalUi.Recorder;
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
        if (args[1] is "seed-recording" or "verify-recording"){
            int result=CheckRecordingUpgrade(args[1],args[2],args[3]);
            if(result==0 && args[1]=="verify-recording")CheckFailedUpdateRelaunch(args[0]);
            return result;
        }
        return Run(args[0],args[1],args[2],args[3]);
    }
    static int CheckRecordingUpgrade(string phase,string workspace,string tone)
    {
        const string id="39200000000040008000000000000001";
        const string name="升级验收合成钥匙";
        // Generated only in the isolated runner. The model endpoint resolves to loopback.
        string syntheticKey="AIza"+new string('0',35);
        string store=Directory.CreateDirectory(Path.Combine(workspace,"WidgetRecordings")).FullName;
        var library=new RecordingLibrary(store);
        var keys=new RecordingKeys(store);
        string dir=library.DirectoryFor(id);
        if (phase=="seed-recording") {
            Directory.CreateDirectory(dir);
            new RecordingJob {Id=id,Seconds=1,Phase="done"}.Save(dir);
            File.Copy(tone,Path.Combine(dir,RecordingFiles.Audio));
            keys.Add(name,syntheticKey);
        }
        var entry=library.List().Single(r=>r.Id==id);
        var list=keys.List();
        if (!entry.Archived || !entry.HasAudio || !File.ReadAllBytes(Path.Combine(dir,RecordingFiles.Audio)).SequenceEqual(File.ReadAllBytes(tone)) ||
            list.Keys.Single(k=>k.Id==list.Current).Name!=name || keys.Secret(list.Current)!=syntheticKey)
            throw new IOException("Recording or current Windows credential did not survive the upgrade");
        if (phase=="verify-recording") {
            if(Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="pull_request")keys.Delete(list.Current);
            Console.WriteLine("3.9.9 read back the 3.9.8 recording, identical MP3 and selected Windows credential.");
        }
        return 0;
    }
    static void CheckFailedUpdateRelaunch(string installedDirectory){
        // The installed UI was stopped after the successful upgrade. A verified download can
        // later fail the helper's second hash check and another process can prevent renaming it.
        var directory=Directory.CreateTempSubdirectory();
        string msi=Path.Combine(directory.FullName,"locked.msi");
        string error=Path.Combine(directory.FullName,"install.log.error");
        File.WriteAllText(msi,"changed after verification");
        try{
            using var held=File.OpenRead(msi);
            var update=new StableUpdate(new Version(9,0,0),msi,new string('0',64));
            update.InstallAfterExit(int.MaxValue); // Original host PID no longer exists.
            string exe=Path.Combine(installedDirectory,"Haoduoyu.OriginalUi.exe");
            var deadline=Stopwatch.StartNew();
            while(deadline.Elapsed<TimeSpan.FromSeconds(40)){
                System.Threading.Thread.Sleep(250);
                foreach(var process in Process.GetProcessesByName("Haoduoyu.OriginalUi")){
                    using(process){
                        if(process.MainWindowHandle==IntPtr.Zero ||
                            !string.Equals(process.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase))continue;
                        try{
                            if(!File.Exists(msi) || File.ReadAllText(error)!="Invalid installer digest")
                                throw new IOException("Missing evidence of the failed handoff");
                            Console.WriteLine("Reopened the installed workbench after installer verification and cache quarantine failed.");
                            return;
                        }finally{process.Kill();process.WaitForExit();}
                    }
                }
            }
            throw new IOException("Failed update did not reopen the installed workbench");
        }finally{directory.Delete(true);}
    }
    static void Shot(string dir,string name){
        var size=Forms.Screen.PrimaryScreen!.Bounds;
        using var bmp=new Bitmap(size.Width,size.Height);
        using(var g=Graphics.FromImage(bmp))g.CopyFromScreen(size.Location,System.Drawing.Point.Empty,size.Size);
        bmp.Save(Path.Combine(dir,name+".png"),ImageFormat.Png);
    }
    static async Task Wait(Func<bool> predicate,Func<string>? detail=null){
        for(int n=0;n<400;n++){if(predicate())return;await Task.Delay(50);}
        throw new IOException("Update evidence did not reach expected state"+(detail==null?"":": "+detail()));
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
        var handler=new UpdateReleaseFixture(msi,"3.9.8","3.9.9");
        using var http=new HttpClient(handler);
        int code=1;
        w.Loaded+=async (_,_)=>{
            try{
                // Reuse a download from an earlier session, including its current-user DPAPI receipt.
                var installed=new Version(3,9,8);
                using var previousRelease=new HttpClient(new UpdateReleaseFixture(msi,"3.9.8","3.9.10"){Newer=true});
                _=await StableUpdate.Check(previousRelease,Path.Combine(root,"Updates"),installed,default)
                    ??throw new IOException("Could not seed a verified pending update");
                bool requestedInstall=false;
                w.WatchUpdates(root,http,installed,package=>{
                    if(!requestedInstall){Console.Error.WriteLine("Startup handed off before an install click");app.Shutdown(1);return;}
                    File.WriteAllText(Path.Combine(evidence,"update-directory.txt"),Path.GetDirectoryName(package.FileName));
                    package.InstallAfterExit(Environment.ProcessId);
                    code=0;app.Shutdown();
                });
                var surface=(Panel)typeof(OriginalUiWindow).GetField("windowSurface",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(w)!;
                var card=surface.Children.OfType<UpdateCard>().Single();
                await Wait(()=>card.Install.IsVisible && card.Message.Text=="3.9.8 → 3.9.10");
                await Task.Delay(600);
                if(!w.IsVisible || handler.Downloads!=0)throw new IOException("Cached update interrupted startup");
                Shot(evidence,"10-cached-start-awaits-click");
                card.Dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!w.IsVisible || card.IsVisible)throw new IOException("Dismissing cached update closed the workspace");
                using var menu=TrayMenu.Build(new TraySnapshot("今天",0,[],[]),_=>{},()=>{},()=>{});
                w.AddUpdateMenuItem(menu);await Task.Delay(600);
                menu.Show(Forms.Cursor.Position=new System.Drawing.Point(380,260));
                await Task.Delay(250);Shot(evidence,"10-check-menu");menu.Close();menu.Items[0].PerformClick();
                await Wait(()=>card.IsVisible && card.Message.Text=="已是最新版");await Task.Delay(300);Shot(evidence,"10-current");
                handler.Newer=handler.RejectDigest=true;menu.Items[0].PerformClick();
                await Wait(()=>card.Message.Text.StartsWith("检查更新失败"));
                handler.RejectDigest=false;menu.Items[0].PerformClick();
                await Wait(()=>card.Install.IsVisible && card.Message.Text=="3.9.8 → 3.9.9",()=>$"'{card.Message.Text}' install={card.Install.IsVisible} downloads={handler.Downloads}");
                foreach(var mode in new[]{"light","dark"}){
                    w.Caption.ApplyPalette(mode=="dark"?Colors.Black:Colors.White,false);
                    await Task.Delay(250);Shot(evidence,"10-ready-"+mode);
                }
                card.Dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(card.IsVisible)throw new IOException("Dismiss did not hide the update");
                menu.Items[0].PerformClick();await Wait(()=>card.Install.IsVisible);
                if(handler.Downloads!=2)throw new IOException("Verified installer downloaded twice");
                try{
                    var note=Windows.UI.Notifications.ToastNotificationManager.History.GetHistory(App.ProductionWorkspaceName)
                        .FirstOrDefault(item=>item.Tag=="desktop-update");
                    if(note==null)throw new IOException("Windows did not keep the update notification");
                    File.WriteAllText(Path.Combine(evidence,"10-notification.xml"),note.Content.GetXml());
                }catch(Exception ex){File.WriteAllText(Path.Combine(evidence,"10-notification-error.txt"),ex.ToString());throw;}
                await Task.Delay(400);Shot(evidence,"10-notification");
                var actions=App.ActivationDirectory;
                Directory.CreateDirectory(actions);
                File.WriteAllText(Path.Combine(actions,OriginalUiWindow.UpdateInstallToken.ToString("N")+".action"),"");
                Shot(evidence,"10-install-from-notification");
                requestedInstall=true;
                w.WakeSystem();
            }catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}
        };
        w.Show();app.Run();return code;
    }
}
