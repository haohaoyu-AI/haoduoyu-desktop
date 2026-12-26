using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;

internal static class Program {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr obj,int info,StringBuilder buffer,int size,out int needed);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("dwmapi.dll")] static extern int DwmIsCompositionEnabled(out bool enabled);
    static string Mode="partial",Version="standalone",Evidence="";
    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    static void Trace(object obj){
        string line=JsonSerializer.Serialize(obj);
        Console.WriteLine(line);
        File.AppendAllText(Path.Combine(Evidence,Mode+".ndjson"),line+Environment.NewLine);
    }
    [STAThread] static int Main(string[] args) {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || !OperatingSystem.IsWindows())return 2;
        Evidence=args[0];
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        int code=1;
        app.Startup+=async (_,_)=>{
            try{
                foreach(var host in new[]{"hwnd","composition","layered-composition","layered-hwnd"})
                    foreach(var full in new[]{false,true})await Independent(host,full);
                code=0;
            }catch(Exception e){Console.Error.WriteLine(e.GetType().Name+" "+e.Message+" "+e.StackTrace);}
            finally{Trace(new{stage="before-app-shutdown",code});app.Shutdown(code);}
        };
        app.Run();
        Trace(new{stage="after-app-shutdown",code});
        return code;
    }
    static void EnvironmentReport(Window w,CoreWebView2 core){
        var desktop=new StringBuilder(128);
        GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,desktop,256,out _);
        var h=new WindowInteropHelper(w).Handle;
        DwmIsCompositionEnabled(out var composition);
        Trace(new {stage="environment",Mode,Version,at=Now,interactive=Environment.UserInteractive,
            os=Environment.OSVersion.VersionString,desktop=desktop.ToString(),session=Process.GetCurrentProcess().SessionId,
            consoleSession=WTSGetActiveConsoleSessionId(),remote=Forms.SystemInformation.TerminalServerSession,
            monitors=Forms.Screen.AllScreens.Select(s=>new{s.DeviceName,s.Primary,s.Bounds.Width,s.Bounds.Height,s.BitsPerPixel}),
            dpi=GetDpiForWindow(h),composition,tier=RenderCapability.Tier>>16,foreground=GetForegroundWindow()==h,
            runtime=core.Environment.BrowserVersionString,sdk=typeof(CoreWebView2).Assembly.GetName().Version?.ToString()});
    }
    static void Screen(Window w,string name,long start){
        var h=new WindowInteropHelper(w).Handle;
        var area=Forms.Screen.FromHandle(h).Bounds;
        var pointer=Forms.Cursor.Position;
        long at=Now;
        using var image=new Drawing.Bitmap(area.Width,area.Height);
        using(var g=Drawing.Graphics.FromImage(image))g.CopyFromScreen(area.Location,Drawing.Point.Empty,area.Size);
        image.Save(Path.Combine(Evidence,name+".png"),Drawing.Imaging.ImageFormat.Png);
        Trace(new {stage="screen",name,at,elapsed=at-start,foreground=GetForegroundWindow()==h,mouseX=pointer.X,mouseY=pointer.Y});
    }
    static async Task Observe(Window w,string name,long start){
        foreach(int s in new[]{3,12,20}){
            await Task.Delay((int)Math.Max(1,start+1000*s-Now));
            Screen(w,name+"-"+s,start);
        }
    }
    static async Task Browser(CoreWebView2 core,string name){
        using var file=File.Create(Path.Combine(Evidence,name+"-browser.png"));
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file).WaitAsync(TimeSpan.FromSeconds(12));
    }
    // No app assembly or site. A single small mutation in the lower half of a stationary document.
    // Compare native HWND and composition, each with and without a separate web surface behind it.
    static async Task Independent(string host,bool full){
        var kind=host+(full?"-full":"-partial");
        var root=new Grid { Width=976, Height=640 };
        var w=new Window { Title="Independent local text - "+kind, Content=root, Left=10, Top=10,
            SizeToContent=SizeToContent.WidthAndHeight, WindowStartupLocation=WindowStartupLocation.Manual };
        w.Show();w.Activate();
        async Task<CoreWebView2> Add(bool composed,string html){
            var env=await CoreWebView2Environment.CreateAsync(null,Directory.CreateTempSubdirectory().FullName);
            CoreWebView2 core;
            if(composed){
                var control=new WebView2CompositionControl {AllowExternalDrop=false,AllowDrop=false};
                root.Children.Add(control);
                await control.EnsureCoreWebView2Async(env);
                core=control.CoreWebView2;
            }else{
                var control=new WebView2 {AllowExternalDrop=false,AllowDrop=false};
                root.Children.Add(control);
                await control.EnsureCoreWebView2Async(env);
                core=control.CoreWebView2;
            }
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.AreDevToolsEnabled=false;
            core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted+=(_,e)=>ready.TrySetResult(e.IsSuccess);
            core.NavigateToString(html);
            if(!await ready.Task.WaitAsync(TimeSpan.FromSeconds(20)))throw new IOException("Local navigation failed");
            return core;
        }
        if(host.StartsWith("layered"))await Add(true,"<!doctype html><body style='background:gray'>Static underlay</body>");
        var core=await Add(host.EndsWith("composition"),"""
            <!doctype html><meta charset="utf-8"><style>
            body {font:21px/1.45 Segoe UI;margin:20px;background:#f7f6f3}
            main{display:grid;grid-template-columns:310px 590px;gap:16px}
            section{background:#efece6;border-radius:12px;height:505px;overflow:auto;padding:12px}
            hr{margin:12px 0} p{padding:8px} #target{margin-top:210px;color:#92111e}
            #target.done{color:#116c42} #change{margin-top:330px;color:#92111e} #change.done{color:#116c42}
            </style>
            <h3>Local timer only. Expect two green READY messages after 2 seconds.</h3>
            <main><section>Unchanged header A<hr><p id="change">A - WAIT</p></section>
              <section>Unchanged header B<hr><p>Fixed text. This area stays unchanged.</p>
              <div id="target">B - WAIT</div></section>
            </main>
            <script>
            window.once=(whole)=>{window.started=Date.now();setTimeout(()=>{
                const a=document.getElementById('change'),b=document.getElementById('target');
                a.textContent='A - READY';a.className='done';
                b.textContent='B - READY. Text in the bottom portion of this window should be visible without movement.';
                b.className='done';
                if(whole){
                    document.body.style.background='#cff7ed';
                    for(const section of document.querySelectorAll('section'))section.style.background='#e2f7eb';
                }
                window.readyAt=Date.now();
            },2000);};
            </script>
            """);
        await Task.Delay(2250);
        EnvironmentReport(w,core);
        var surface=(FrameworkElement)root.Children[root.Children.Count-1];
        var xy=surface.PointToScreen(new Point(0,0));
        Trace(new{stage="geometry",kind,surface.ActualWidth,surface.ActualHeight,surface.IsVisible,xy.X,xy.Y,
            surface.IsKeyboardFocusWithin,foreground=GetForegroundWindow()==new WindowInteropHelper(w).Handle});
        Screen(w,kind+"-initial",Now);
        long start=Now;
        await core.ExecuteScriptAsync(full?"once(true)":"once(false)");
        await Observe(w,kind,start);
        var state=await core.ExecuteScriptAsync("""
            ({readyAt:window.readyAt,start:window.started,visible:document.visibilityState,focus:document.hasFocus(),
              width:innerWidth,height:innerHeight,dpr:devicePixelRatio,scroll:scrollY,
              targets:[...document.querySelectorAll('.done')].map(el=>{
                const {left,top,right,bottom}=el.getBoundingClientRect();
                return {left,top,right,bottom,hit:document.elementFromPoint(left+10,top+10)===el};
              })})
            """);
        var info=JsonSerializer.Deserialize<JsonElement>(state);
        Trace(new {stage="control-dom",kind,start,at=Now,state=info});
        if(info.GetProperty("targets").GetArrayLength()!=2)throw new IOException("Expected both local text updates");
        await Browser(core,kind);
        await Task.Delay(1200);
        Screen(w,kind+"-after-preview",start);
        foreach(var view in root.Children.OfType<IDisposable>().Reverse().ToArray())view.Dispose();
        w.Close();
    }
}
