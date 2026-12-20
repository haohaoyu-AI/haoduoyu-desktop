using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows.Automation;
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
        if(args[1]=="public-upgrade")return PublishedExe(args[0],args[2],args[3]);
        if (args[1] is "seed-recording" or "verify-recording"){
            if(args[1]=="seed-recording" && Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")=="pull_request")
                CheckInstalledDraft(args[0]);
            int result=CheckRecordingUpgrade(args[0],args[1],args[2],args[3]);
            if(result==0 && args[1]=="verify-recording")CheckFailedUpdateRelaunch(args[0],args[2]);
            return result;
        }
        if(string.Equals(args[0],Path.GetDirectoryName(args[2]),StringComparison.OrdinalIgnoreCase))
            return RunPublishedUpdater(args[0],args[1],args[3]);
        return Run(args[0],args[1],args[2],args[3]);
    }
    static int PublishedExe(string installed,string msi,string evidence){
        var cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HaoduoyuDesktop","v1","Updates",Path.GetFileName(msi));
        using var process=Process.Start(new ProcessStartInfo(Path.Combine(installed,"Haoduoyu.OriginalUi.exe")){
            UseShellExecute=false})!;
        var watch=Stopwatch.StartNew();
        while(watch.Elapsed<TimeSpan.FromMinutes(4)){
            System.Threading.Thread.Sleep(500);
            process.Refresh();
            if(process.HasExited)throw new IOException("3.11.1 exited before user confirmation");
            if(process.MainWindowHandle==IntPtr.Zero)continue;
            var root=AutomationElement.FromHandle(process.MainWindowHandle);
            var controls=root.FindAll(TreeScope.Descendants,System.Windows.Automation.Condition.TrueCondition).Cast<AutomationElement>().ToList();
            if(!controls.Any(c=>c.Current.Name=="3.11.1 → 3.11.2"))continue;
            var install=controls.FirstOrDefault(c=>c.Current.Name=="更新" && c.Current.ControlType==ControlType.Button && !c.Current.IsOffscreen);
            if(install==null)continue;
            if(!File.ReadAllBytes(cache).SequenceEqual(File.ReadAllBytes(msi)))throw new IOException("Updater bytes differ from published MSI");
            Console.WriteLine("Public EXE discovered 3.11.2, identical cached MSI after "+watch.Elapsed);
            Shot(evidence,"01-public-update");
            ((InvokePattern)install.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            if(!process.WaitForExit(60000))throw new IOException("3.11.1 did not hand off");
            return 0;
        }
        Shot(evidence,"01-missing-card");
        throw new IOException("Public update card not found, cache present="+File.Exists(cache));
    }
    // Launch the real old EXE in the disposable runner's default profile. After the MSI
    // handoff Test-StableUpgrade verifies the identical synthetic draft in the new EXE.
    static void CheckInstalledDraft(string installed){
        if(System.Net.Dns.GetHostAddresses("haoduoyu.xyz").Any(ip=>!System.Net.IPAddress.IsLoopback(ip)))
            throw new IOException("Expected isolated upgrade fixture");
        var evidence=Directory.CreateDirectory(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"update-evidence"));
        var start=new ProcessStartInfo(Path.Combine(installed,"Haoduoyu.OriginalUi.exe")){UseShellExecute=false};
        start.Environment.Remove("GH_TOKEN");
        start.Environment["HTTPS_PROXY"]="http://127.0.0.1:1";
        using var previous=Process.Start(start)??throw new IOException("Previous installation did not launch");
        try{
            var deadline=Stopwatch.StartNew();
            var edits=new PropertyCondition(AutomationElement.ControlTypeProperty,System.Windows.Automation.ControlType.Edit);
            while(deadline.Elapsed<TimeSpan.FromSeconds(75)){
                System.Threading.Thread.Sleep(400);
                previous.Refresh();
                if(previous.HasExited)throw new IOException("Previous installation exited");
                if(previous.MainWindowHandle==IntPtr.Zero)continue;
                var root=AutomationElement.FromHandle(previous.MainWindowHandle);
                foreach(AutomationElement edit in root.FindAll(TreeScope.Descendants,edits)){
                    if(!edit.TryGetCurrentPattern(ValuePattern.Pattern,out var value) ||
                        ((ValuePattern)value).Current.Value!="retained-offline-draft-38")continue;
                    Shot(evidence.FullName,"10-direct-3111-before");
                    Console.WriteLine("Installed 3.11.1 displayed the synthetic draft before upgrade.");
                    return;
                }
            }
            throw new IOException("No offline draft in the installed 3.11.1 window");
        }finally{
            if(!previous.HasExited){previous.Kill();previous.WaitForExit();}
        }
    }
    static int CheckRecordingUpgrade(string installed,string phase,string workspace,string tone)
    {
        // Load from the installed product in both phases, never the candidate reference DLL.
        if(!string.Equals(Path.GetFullPath(typeof(RecordingLibrary).Assembly.Location),
            Path.GetFullPath(Path.Combine(installed,"Haoduoyu.OriginalUi.dll")),StringComparison.OrdinalIgnoreCase))
            throw new IOException("Recording check loaded the wrong installer");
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
            Console.WriteLine("3.11.2 read back the 3.11.1 recording, identical MP3 and selected Windows credential.");
        }
        return 0;
    }
    static void CheckFailedUpdateRelaunch(string installedDirectory,string workspace){
        string directory=Directory.CreateDirectory(Path.Combine(workspace,"Updates")).FullName;
        string msi=Path.Combine(directory,"Haoduoyu.Desktop-3.11.3-win-x64.msi");
        string evidence=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"update-evidence");
        string exe=Path.Combine(installedDirectory,"Haoduoyu.OriginalUi.exe");
        foreach(bool locked in new[]{false,true}){
            File.WriteAllText(msi,"synthetic invalid MSI");
            using var held=locked?File.OpenRead(msi):null;
            var digest=locked?new string('0',64):Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(msi)));
            new StableUpdate(new Version(3,11,3),msi,digest).InstallAfterExit(int.MaxValue);
            Process? reopened=null;
            try{
                var deadline=Stopwatch.StartNew();
                while(deadline.Elapsed<TimeSpan.FromSeconds(60)){
                    System.Threading.Thread.Sleep(250);
                    reopened??=Process.GetProcessesByName("Haoduoyu.OriginalUi").FirstOrDefault(p=>
                        !p.HasExited && string.Equals(p.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase));
                    if(reopened==null)continue;
                    reopened.Refresh();
                    if(reopened.MainWindowHandle==IntPtr.Zero)continue;
                    var ui=AutomationElement.FromHandle(reopened.MainWindowHandle);
                    if(ui.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,"再试一次"))!=null)break;
                }
                var error=UpdateInstallFailure.Read(directory,new Version(3,11,2));
                if(reopened==null || deadline.Elapsed>=TimeSpan.FromSeconds(60) || error?.Version!=new Version(3,11,3) ||
                    (locked?error.Reason!="Invalid installer digest":!error.Reason.StartsWith("Installer failed (")) ||
                    File.Exists(msi)!=locked || (!locked && !File.Exists(msi+".failed")))
                    throw new IOException("Installed workspace did not reopen with a retry action and matching failure: "+error);
                Shot(evidence,locked?"10-failed-locked-reopened":"10-failed-msi-reopened");
                Console.WriteLine("Installed 3.11.2 reopened with 再试一次: "+error);
            }finally{if(reopened is {HasExited:false}){reopened.Kill();reopened.WaitForExit();}reopened?.Dispose();}
        }
        File.Delete(msi);
        File.Delete(msi+".failed");
        File.Delete(UpdateInstallFailure.Log(directory));
    }
    // Load and execute the actual updater assembly from the published 3.11.1 MSI. Only
    // GitHub transport is substituted because the candidate is not a public release yet.
    static int RunPublishedUpdater(string installedDir,string msi,string evidence){
        if(WorkbenchCaption.ProductVersion!="3.11.1")throw new IOException("Expected the published updater");
        string root=Directory.CreateTempSubdirectory().FullName;
        using var manifest=typeof(App).Assembly.GetManifestResourceStream("HostAssetManifest")!;
        using var bytes=new MemoryStream();
        manifest.CopyTo(bytes);
        var assets=AssetCatalog.Load(Path.Combine(installedDir,"site"),bytes.ToArray());
        var app=new Application{ShutdownMode=ShutdownMode.OnLastWindowClose};
        var window=new OriginalUiWindow(assets,FileSystemTrust.PrepareProfile(root),Path.Combine(root,"Recovery"),false)
            {Title="好多鱼工作台",LiveWebsite=true,IsolatedWebsiteFixture=true};
        // Feed the released WebView a login-only document. Its splash can stay up,
        // but the native card and the tray must both work without workbench readiness.
        var browser=(Microsoft.Web.WebView2.Wpf.WebView2CompositionControl)typeof(OriginalUiWindow)
            .GetField("browser",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
        bool loginLoaded=false;
        browser.CoreWebView2InitializationCompleted+=(_,args)=>{
            if(!args.IsSuccess)return;
            var core=browser.CoreWebView2;
            core.AddWebResourceRequestedFilter("https://haoduoyu.xyz/*",Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.Document);
            core.WebResourceRequested+=(_,e)=>{
                if(e.Request.Uri!="https://haoduoyu.xyz/")return;
                var html="""<meta name="haoduoyu-shell-version" content="fixture"><main id="main" class="minimal-login"><form id="login-form"><input type="password"></form></main>""";
                e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)),
                    200,"OK","Content-Type: text/html; charset=utf-8");
            };
            core.NavigationCompleted+=async (_,e)=>{
                if(e.IsSuccess && core.Source=="https://haoduoyu.xyz/")
                    loginLoaded=await core.ExecuteScriptAsync("!!document.querySelector('#login-form')")=="true";
            };
        };
        var fixture=new UpdateReleaseFixture(msi,"3.11.1","3.11.2"){Newer=true};
        using var http=new HttpClient(fixture);
        window.Loaded+=async (_,_)=>{
            try{
                window.WatchUpdates(root,http);
                var surface=(Panel)typeof(OriginalUiWindow).GetField("windowSurface",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
                var card=surface.Children.OfType<UpdateCard>().Single();
                using var menu=new Forms.ContextMenuStrip();
                window.AddUpdateMenuItem(menu);
                if(menu.Items.Count==0 || !menu.Items[0].Enabled)throw new IOException("No tray update entry");
                await Wait(()=>loginLoaded && card.Install.IsVisible && card.Message.Text=="3.11.1 → 3.11.2");
                if(window.Ready.IsCompletedSuccessfully || Panel.GetZIndex(card)<=0)throw new IOException("Expected login under update card");
                if(fixture.Downloads!=1)throw new IOException("Published updater download count: "+fixture.Downloads);
                Shot(evidence,"10-published-3111-ready");
                File.WriteAllText(Path.Combine(evidence,"update-directory.txt"),Path.Combine(root,"Updates"));
                card.Install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
        };
        window.Show();return app.Run();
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
    static async Task CheckDownloadPolicy(string root){
        // Exercise update transport without downloading another full candidate on the runner.
        string directory=Directory.CreateDirectory(Path.Combine(root,"policy-fixture")).FullName;
        var source=Path.Combine(directory,"source.msi");
        File.WriteAllText(source,"synthetic release");
        var handler=new UpdateReleaseFixture(source,"3.9.10","3.9.11");
        using var client=new HttpClient(handler);
        var installed=new Version(3,9,9);
        var failed=new Version(3,9,10);
        if(await StableUpdate.Check(client,directory,installed,default,suppressed:failed)!=null || handler.Downloads!=0)
            throw new IOException("Automatic check downloaded the failed version");
        string destination=Path.Combine(directory,"Haoduoyu.Desktop-3.9.10-win-x64.msi");
        File.WriteAllText(destination,"stale bytes");
        using(var held=File.OpenRead(destination)){
            try{
                await StableUpdate.Check(client,directory,installed,default);
                throw new InvalidOperationException("Expected a sharing violation");
            }catch(IOException ex) when(StableUpdate.Explain(ex).Contains("占用") && handler.Downloads==0){}
        }
        handler.Newer=true;
        var newer=await StableUpdate.Check(client,directory,installed,default,suppressed:failed);
        if(newer?.Version!=new Version(3,9,11) || handler.Downloads!=1)
            throw new IOException("A newer release did not supersede the failed one");
        // The last published installer wrote an unversioned error after its protected receipt.
        File.WriteAllText(Path.Combine(directory,"install.log.error"),"Installer failed (1618)");
        var legacy=UpdateInstallFailure.Read(directory,installed);
        if(legacy?.Version!=newer.Version || !legacy.Summary.Contains("其他软件") ||
            legacy.AlreadyShown(directory) || !legacy.AlreadyShown(directory))
            throw new IOException("Legacy failure was not associated with the release and shown exactly once");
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
        var handler=new UpdateReleaseFixture(msi,"3.9.9","3.9.10");
        using var http=new HttpClient(handler);
        int code=1;
        w.Loaded+=async (_,_)=>{
            try{
                await CheckDownloadPolicy(root);
                // Reuse a download from an earlier session, including its current-user DPAPI receipt.
                var installed=new Version(3,9,9);
                using var previousRelease=new HttpClient(new UpdateReleaseFixture(msi,"3.9.9","3.9.11"){Newer=true});
                _=await StableUpdate.Check(previousRelease,Path.Combine(root,"Updates"),installed,default)
                    ??throw new IOException("Could not seed a verified pending update");
                bool requestedInstall=false;
                w.WatchUpdates(root,http,installed,package=>{
                    if(!requestedInstall){Console.Error.WriteLine("Startup handed off before an install click");app.Shutdown(1);return;}
                    throw new System.ComponentModel.Win32Exception(1260,"Synthetic policy denial");
                });
                w.Closed+=(_,_)=>{
                    var blocked=UpdateInstallFailure.Read(Path.Combine(root,"Updates"),installed);
                    if(requestedInstall && blocked is {Reason:"launch 1260"} && blocked.Version==new Version(3,9,10)){
                        Console.WriteLine("Blocked helper was caught and saved for the next startup.");
                        code=0;
                    }
                    app.Shutdown(code);
                };
                var surface=(Panel)typeof(OriginalUiWindow).GetField("windowSurface",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(w)!;
                var card=surface.Children.OfType<UpdateCard>().Single();
                await Wait(()=>card.Install.IsVisible && card.Message.Text=="3.9.9 → 3.9.11");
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
                await Wait(()=>card.Install.IsVisible && card.Message.Text=="3.9.9 → 3.9.10",()=>$"'{card.Message.Text}' install={card.Install.IsVisible} downloads={handler.Downloads}");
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
