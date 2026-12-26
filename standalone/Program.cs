using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Drawing=System.Drawing;
using Forms=System.Windows.Forms;

internal static class Program {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    static string output="";
    static void Log(string phase,object? data=null) =>
        File.AppendAllText(Path.Combine(output,"lifetime.ndjson"),
            JsonSerializer.Serialize(new{phase,time=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),data})+Environment.NewLine);

    [STAThread] static int Main(string[] args) {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || args.Length!=2)return 2;
        output=args[0];
        string mode=args[1];
        bool byHost=mode.Contains("explicit");
        var app=new Application{ShutdownMode=byHost?ShutdownMode.OnExplicitShutdown:ShutdownMode.OnLastWindowClose};
        var root=new Grid();
        var window=new Window{Title="Independent WPF close control",Content=root,Top=40,Left=48,Width=860,Height=610,
            WindowStartupLocation=WindowStartupLocation.Manual,ResizeMode=ResizeMode.CanMinimize};
        app.MainWindow=window;
        var host=Process.GetCurrentProcess().ProcessName;
        Log("startup",new{host,mode,shutdown=app.ShutdownMode.ToString(),bundled=RuntimeEnvironment.GetRuntimeDirectory().StartsWith(Environment.GetEnvironmentVariable("DOTNET_ROOT_X64")!,StringComparison.OrdinalIgnoreCase),runtime=Environment.Version.ToString(),
            wpf=FileVersionInfo.GetVersionInfo(typeof(Application).Assembly.Location).FileVersion,os=Environment.OSVersion.VersionString});
        AppDomain.CurrentDomain.ProcessExit+=(_,_)=>Log("process-exit");
        app.Exit+=(_,e)=>Log("application-exit",e.ApplicationExitCode);
        IDisposable? lower=null,upper=null;
        bool ready=false;
        window.Closing+=(_,e)=>Log("window-closing",new{ready,e.Cancel});
        window.Closed+=(_,_)=>{
            Log("window-closed");
            lower?.Dispose();upper?.Dispose();
            Log("disposed");
            if(byHost)app.Dispatcher.InvokeAsync(()=>{Log("explicit-shutdown");app.Shutdown(ready?0:1);});
        };
        async Task Add(bool composed,bool overlay){
            var env=await CoreWebView2Environment.CreateAsync(null,Directory.CreateTempSubdirectory().FullName);
            CoreWebView2 core;
            if(composed){
                var view=new WebView2CompositionControl{AllowExternalDrop=false,AllowDrop=false};
                lower=view;root.Children.Add(view);await view.EnsureCoreWebView2Async(env);
                core=view.CoreWebView2;
            }else{
                var view=new WebView2{AllowExternalDrop=false,AllowDrop=false};
                upper=view;root.Children.Add(new Border{Margin=new Thickness(100,50,0,0),Child=view});
                await view.EnsureCoreWebView2Async(env);
                core=view.CoreWebView2;
            }
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.AreDevToolsEnabled=false;
            core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            var loaded=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted+=(_,e)=>loaded.TrySetResult(e.IsSuccess);
            core.NavigateToString("<!doctype html><html><body><h1>"+(overlay?"Upper HWND":"Composition")+" ready</h1><p>Only synthetic local text.</p></body></html>");
            if(!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(12)))throw new IOException("Local document not ready");
            Log("browser",new{composed,overlay,runtime=core.Environment.BrowserVersionString,sdk=core.GetType().Assembly.GetName().Version?.ToString()});
        }
        window.Loaded+=async (_,_)=>{
            try{
                if(mode.StartsWith("plain"))root.Children.Add(new TextBlock{FontSize=26,Text="Independent WPF, no browser"});
                else{
                    await Add(true,false);
                    if(mode.Contains("overlay"))await Add(false,true);
                }
                await Task.Delay(1700);
                var foreign=AppDomain.CurrentDomain.GetAssemblies().Count(a=>(a.GetName().Name??"").StartsWith("Haoduoyu",StringComparison.OrdinalIgnoreCase));
                var h=new WindowInteropHelper(window).Handle;
                var area=Forms.Screen.FromHandle(h).Bounds;
                bool front=GetForegroundWindow()==h;
                Log("ready",new{foreign,front,area.Width,area.Height,hwnd=(long)h});
                if(foreign!=0)throw new IOException("Application assembly detected");
                using(var image=new Drawing.Bitmap(area.Width,area.Height)){
                    using(var g=Drawing.Graphics.FromImage(image))g.CopyFromScreen(area.Location,Drawing.Point.Empty,area.Size);
                    image.Save(Path.Combine(output,"foreground.png"),Drawing.Imaging.ImageFormat.Png);
                }
                ready=true;File.WriteAllText(Path.Combine(output,"ready.txt"),front?"front":"background");
            }catch(Exception e){Log("error",new{type=e.GetType().Name,e.HResult});app.Shutdown(1);}
        };
        window.Show();
        window.Activate();
        var code=app.Run();
        Log("app-return",new{code,ready});
        return ready?code:1;
    }
}
