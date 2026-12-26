using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class Program {
    static string Dir="", Evidence="", Mode="";
    static readonly object Sync=new();
    static long Now=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    static void Trace(string stage,object? info=null) {
        lock(Sync) File.AppendAllText(Path.Combine(Evidence,"lifetime.ndjson"),
            JsonSerializer.Serialize(new {stage,at=Now,info})+Environment.NewLine);
    }
    [STAThread] static int Main(string[] args) {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || args.Length!=3)return 2;
        Dir=args[0]; Evidence=args[1]; Mode=args[2];
        AssemblyLoadContext.Default.Resolving+=(_,name)=>{
            var path=Path.Combine(Dir,name.Name+".dll");
            return File.Exists(path)?AssemblyLoadContext.Default.LoadFromAssemblyPath(path):null;
        };
        NativeLibrary.Load(Path.Combine(Dir,"WebView2Loader.dll"));
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",Dir+Path.DirectorySeparatorChar);
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>{
            if(e.ExceptionObject is Exception ex)Trace("unhandled",new{type=ex.GetType().Name,ex.HResult,site=ex.TargetSite?.Name});
        };
        AppDomain.CurrentDomain.ProcessExit+=(_,_)=>Trace("process-exit");
        return Run();
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Run() {
        var loaded=Path.GetFullPath(typeof(App).Assembly.Location);
        var version=FileVersionInfo.GetVersionInfo(loaded).FileVersion;
        var registered=string.Equals(loaded,Path.GetFullPath(Path.Combine(Dir,"Haoduoyu.OriginalUi.dll")),StringComparison.OrdinalIgnoreCase);
        var bundled=RuntimeEnvironment.GetRuntimeDirectory().StartsWith(Environment.GetEnvironmentVariable("DOTNET_ROOT_X64")!,StringComparison.OrdinalIgnoreCase);
        Trace("loaded",new{version,registered,Mode,bundled,runtime=Environment.Version.ToString(),wpf=FileVersionInfo.GetVersionInfo(typeof(Application).Assembly.Location).FileVersion});
        if(!registered || version!="3.11.9.0" || !bundled || Environment.Version.ToString()!="10.0.14")return 3;
        bool full=Mode.StartsWith("app-"), explicitExit=Mode.EndsWith("-explicit");
        Application app=full?new App():new Application();
        if(app is App production)typeof(App).GetMethod("InitializeComponent",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)?.Invoke(production,null);
        if(explicitExit)app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        Trace("start",new{full,shutdown=app.ShutdownMode.ToString()});
        app.Dispatcher.ShutdownStarted+=(_,_)=>Trace("dispatcher-stopping");
        app.Dispatcher.ShutdownFinished+=(_,_)=>Trace("dispatcher-stopped");
        app.DispatcherUnhandledException+=(_,e)=>Trace("dispatcher-error",new{type=e.Exception.GetType().Name,e.Exception.HResult});
        app.Exit+=(_,e)=>Trace("app-exit",e.ApplicationExitCode);
        app.Startup+=(_,_)=>{
            Trace("startup");
            if(!full){
                using var manifest=typeof(App).Assembly.GetManifestResourceStream("HostAssetManifest")!;
                using var buffer=new MemoryStream();manifest.CopyTo(buffer);
                var assets=AssetCatalog.Load(Path.Combine(Dir,"site"),buffer.ToArray());
                var root=Directory.CreateTempSubdirectory().FullName;
                var window=new OriginalUiWindow(assets,FileSystemTrust.PrepareProfile(root),Path.Combine(root,"Recovery"))
                    {Title="好多鱼工作台",LiveWebsite=true};
                window.StartRecorderQueue(root);
                window.Loaded+=(_,_)=>window.WatchUpdates(root);
                _=window.Ready.ContinueWith(_=>app.Dispatcher.InvokeAsync(window.WakeSystem),TaskScheduler.Default);
                app.MainWindow=window;
                window.Show();
            }
            app.Dispatcher.InvokeAsync(async ()=>{
                var owner=(OriginalUiWindow)app.MainWindow;
                bool? State(object? o,string field)=>o?.GetType().GetField(field,BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(o) as bool?;
                var recorder=typeof(OriginalUiWindow).GetField("widgetRecorder",BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(owner);
                owner.Closing+=(_,e)=>Trace("window-closing",new{e.Cancel,closing=State(recorder,"closing"),authorized=State(owner,"closeAuthorized")});
                owner.Closed+=(_,_)=>{
                    Trace("window-closed",new{closing=State(recorder,"closing"),authorized=State(owner,"closeAuthorized")});
                    if(explicitExit)app.Dispatcher.InvokeAsync(()=>{Trace("explicit-shutdown");app.Shutdown();Trace("explicit-return");});
                };
                await owner.Ready.WaitAsync(TimeSpan.FromSeconds(50));
                Trace("ready",new{webview=owner.Core.Environment.BrowserVersionString,owner.IsVisible,owner.IsActive});
                File.WriteAllText(Path.Combine(Evidence,"ready.txt"),"ready");
            }, DispatcherPriority.Normal);
        };
        int result=app.Run();
        Trace("app-return",result);
        return result;
    }
}
