using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using Haoduoyu.OriginalUi.Recorder;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;

internal static partial class Program {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr obj,int info,StringBuilder buffer,int size,out int needed);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("dwmapi.dll")] static extern int DwmIsCompositionEnabled(out bool enabled);
    static string Dir="",Mode="",Version="",Evidence="";
    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    static void Trace(object obj){
        string line=JsonSerializer.Serialize(obj);
        Console.WriteLine(line);
        File.AppendAllText(Path.Combine(Evidence,Mode+".ndjson"),line+Environment.NewLine);
    }
    [STAThread] static int Main(string[] args) {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || !OperatingSystem.IsWindows())return 2;
        Dir=args[0];Evidence=args[1];Mode=args[2];Version=args[3];
        AssemblyLoadContext.Default.Resolving+=(_,name)=>{
            var path=Path.Combine(Dir,name.Name+".dll");
            return File.Exists(path)?AssemblyLoadContext.Default.LoadFromAssemblyPath(path):null;
        };
        NativeLibrary.Load(Path.Combine(Dir,"WebView2Loader.dll"));
        if(Mode=="client")AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",Dir+Path.DirectorySeparatorChar);
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>{if(e.ExceptionObject is Exception ex)Trace(new{stage="unhandled",type=ex.GetType().Name,ex.HResult,site=ex.TargetSite?.Name});};
        AppDomain.CurrentDomain.ProcessExit+=(_,_)=>Trace(new {stage="process-exit",at=Now});
        return Run();
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Run(){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        int code=1;
        app.Startup+=async (_,_)=>{
            try{
                await Installed();
                code=0;
            }catch(Exception e){Console.Error.WriteLine(e.GetType().Name+" "+e.Message+" "+e.StackTrace);}
            finally{Trace(new{stage="before-app-shutdown",code});app.Shutdown(code);Trace(new{stage="app-shutdown-called",code});}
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
    static IEnumerable<T> Children<T>(DependencyObject root) where T:FrameworkElement {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T element && element.IsVisible)yield return element;
            foreach(var inner in Children<T>(child))yield return inner;
        }
    }
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr extra);
    static async Task Installed(){
        var loaded=Path.GetFullPath(typeof(App).Assembly.Location);
        var version=FileVersionInfo.GetVersionInfo(loaded).FileVersion;
        var registered=string.Equals(loaded,Path.GetFullPath(Path.Combine(Dir,"Haoduoyu.OriginalUi.dll")),StringComparison.OrdinalIgnoreCase);
        Trace(new{stage="application",version,registered,requested=Version,runtime=Environment.Version.ToString()});
        if(!registered || version==null || (version!=Version && !version.StartsWith(Version+".")))throw new IOException("Loaded application mismatch");
        var root=Directory.CreateTempSubdirectory().FullName;
        using var manifest=typeof(App).Assembly.GetManifestResourceStream("HostAssetManifest")!;
        using var stream=new MemoryStream();
        manifest.CopyTo(stream);
        var assets=AssetCatalog.Load(Path.Combine(Dir,"site"),stream.ToArray());
        var owner=new OriginalUiWindow(assets,FileSystemTrust.PrepareProfile(root),Path.Combine(root,"Recovery"),false){
            Title="好多鱼工作台",LiveWebsite=true,IsolatedWebsiteFixture=true};
        var recorder=new WidgetRecorder(Path.Combine(root,"recordings"),_=>throw new IOException("No microphone in fixture"));
        owner.AttachRecorder(recorder);
        owner.Show();owner.Activate();
        await owner.Ready.WaitAsync(TimeSpan.FromSeconds(70));
        await Task.Delay(5500);
        var site=owner.Core;
        EnvironmentReport(owner,site);
        if(recorder.Reporter.Scope?.Length!=64)throw new IOException("Isolated synthetic fixture not ready");
        Screen(owner,"01-home",Now);
        // Same temporary 75% test viewport as 18-sidebar-settings, no saved preferences or website changes.
        var main=Children<WebView2CompositionControl>(owner).Single(b=>b.CoreWebView2==site);
        var hwnd=new WindowInteropHelper(owner).Handle;
        if(Mode.EndsWith("-75"))main.ZoomFactor=0.75;
        await Task.Delay(1500);
        var origin=main.PointToScreen(new Point(0,0));
        var zoom=main.ZoomFactor;
        Trace(new{stage="viewport",origin.X,origin.Y,zoom,main.ActualHeight,main.ActualWidth});
        int Readers()=>Children<FrameworkElement>(owner).OfType<IWebView2>()
            .Count(c=>c.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true);
        async Task<long> Click(string selector){
            var point=await site.ExecuteScriptAsync("(()=>{const e=document.querySelector("+JsonSerializer.Serialize(selector)+");if(!e?.offsetWidth)return null;const r=e.getBoundingClientRect();return [r.left+r.width/2,r.top+r.height/2]})()");
            var css=JsonSerializer.Deserialize<double[]>(point)??throw new IOException("Navigation item not found");
            var x=(int)(origin.X+zoom*css[0]);
            var y=(int)(origin.Y+zoom*css[1]);
            if(GetForegroundWindow()!=hwnd || !Forms.Screen.PrimaryScreen!.Bounds.Contains(x,y) || !SetCursorPos(x,y))
                throw new IOException("No foreground control");
            await Task.Delay(160);
            mouse_event(2,0,0,0,UIntPtr.Zero);
            await Task.Delay(80);
            var at=Now;
            mouse_event(4,0,0,0,UIntPtr.Zero);
            Trace(new {stage="click",selector,x,y,at});
            return at;
        }
        await Click("#site-nav [data-nav=todos]");
        await Task.Delay(2800);
        await Task.Delay(4900);
        int before=Readers();
        Screen(owner,"02-before-settings",Now);
        int arrivals=0,redraws=0;
        long press=0;
        bool react=Mode.StartsWith("once-");
        void Ready(object? sender,CoreWebView2WebMessageReceivedEventArgs e){
            if(e.WebMessageAsJson!="\"probe-widget-rows-ready\"" || ++arrivals!=1)return;
            owner.Dispatcher.InvokeAsync(()=>{
                Trace(new{stage="rows-ready",elapsed=Now-press,foreground=GetForegroundWindow()==hwnd});
                Screen(owner,"03-event",press);
                if(!react)return;
                main.InvalidateVisual();
                main.UpdateLayout();
                redraws++;
                Trace(new{stage="invalidate-once",elapsed=Now-press});
            },System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
        site.WebMessageReceived+=Ready;
        await site.ExecuteScriptAsync("""
            (()=>{
              const t={observed:Date.now(),panel:0,rows:0};
              window.__diagnosticTime=t;
              const observer=new MutationObserver(()=>{
                const block=document.querySelector('#widget-tags-settings');
                if(!t.panel && block)t.panel=Date.now();
                if(block?.querySelector('.widget-tag-list') && block.querySelector('.widget-tag-actions button')){
                  t.rows=Date.now();observer.disconnect();
                  requestAnimationFrame(()=>requestAnimationFrame(()=>{
                    t.frame=Date.now();window.chrome.webview.postMessage("probe-widget-rows-ready");
                  }));
                }
              });
              observer.observe(document.body,{subtree:true,childList:true});
            })()
            """);
        var start=press=await Click("#site-nav [data-nav=settings]");
        var cursor=Forms.Cursor.Position;
        bool still=true;
        foreach(var t in new[]{2200,3000,12000,20000}){
            await Task.Delay((int)Math.Max(1,start+t-Now));
            still=still && Forms.Cursor.Position==cursor && GetForegroundWindow()==hwnd;
            Screen(owner,"03-settings-"+t,start);
        }
        site.WebMessageReceived-=Ready;
        async Task<JsonElement> Geometry()=>JsonSerializer.Deserialize<JsonElement>(await site.ExecuteScriptAsync("""
            (()=>{
                const q=s=>document.querySelector(s), root=q('#widget-tags-settings');
                function rect(s){
                  const e=root?.querySelector(s);
                  if(!e)return null;
                  const r=e.getBoundingClientRect();
                  return [r.left,r.top,r.right,r.bottom];
                }
                return {timing:window.__diagnosticTime,active:!!q('#site-nav .nav-item.active[data-nav=settings]'),
                  library:document.documentElement.hasAttribute('data-desktop-recordings-open'),
                  heading:root?.querySelector('h2')?.textContent==='挂件标签', rows:root?.querySelectorAll('.widget-tag-list li').length??0,
                  title:rect('h2'), items:rect('.widget-tag-list'), footer:rect('.widget-tag-actions'),
                  row1:rect('.widget-tag-list li:nth-child(1)'),row2:rect('.widget-tag-list li:nth-child(2)'),
                  row3:rect('.widget-tag-list li:nth-child(3)'),button:rect('.widget-tag-actions button'),
                  innerWidth,innerHeight,dpr:devicePixelRatio,visible:document.visibilityState};
            })()
            """));
        var state=await Geometry();
        int after=Readers();
        Trace(new{stage="settings-dom",start,still,before,after,arrivals,redraws,state});
        await Browser(site,"04-settings");
        await Task.Delay(1200);
        Screen(owner,"05-after-preview",start);
        bool passed=still && before==0 && after==0 && arrivals==1 && redraws==(react?1:0) &&
            Math.Abs(zoom-(Mode.EndsWith("-75")?0.75:1.0))<0.001 && state.GetProperty("rows").GetInt32()==3 &&
            state.GetProperty("active").GetBoolean() && state.GetProperty("heading").GetBoolean() &&
            !state.GetProperty("library").GetBoolean();
        bool clipped=false;
        void Compare(JsonElement layout,string prefix,string[] frames,bool scroll){
            using var preview=new Drawing.Bitmap(Path.Combine(Evidence,prefix+"-browser.png"));
            foreach(string area in new[]{"title","items","footer","row1","row2","row3","button"}){
                var bounds=layout.GetProperty(area);
                if(bounds.ValueKind!=JsonValueKind.Array){passed=false;Trace(new{stage="missing",area});continue;}
                var r=bounds.EnumerateArray().Select(e=>(int)Math.Round(e.GetDouble()*zoom)).ToArray();
                bool complete=r[1]>=0 && r[3]<=preview.Height;
                if(!complete && area=="button")clipped=true;
                if(scroll && !complete && area=="button")passed=false;
                if(r[1]>=preview.Height || r[3]<=0){Trace(new{stage="outside-viewport",area,r,scroll});continue;}
                int Count(Drawing.Bitmap image,int dx,int dy){
                    int n=0;
                    for(int y=Math.Max(0,r[1]);y<Math.Min(r[3],preview.Height);y++)
                        for(int x=Math.Max(0,r[0]);x<Math.Min(r[2],preview.Width);x++){
                            var c=image.GetPixel(x+dx,y+dy);
                            if(c.R<135 && c.G<135 && c.B<135)n++;
                        }
                    return n;
                }
                int expected=Count(preview,0,0);
                foreach(var frame in frames){
                    if(!File.Exists(Path.Combine(Evidence,frame+".png"))){passed=false;continue;}
                    using var screen=new Drawing.Bitmap(Path.Combine(Evidence,frame+".png"));
                    int actual=Count(screen,(int)origin.X,(int)origin.Y);
                    bool visible=expected>=15 && Math.Abs(actual-expected)<=Math.Max(10,expected*0.10);
                    Trace(new{stage="region",area,frame,expected,actual,visible,r,complete,preview.Width,preview.Height});
                    if(frame!="03-event" && !visible && expected>=15)passed=false;
                    if(complete && expected<15)passed=false;
                }
            }
        }
        Compare(state,"04-settings",new[]{"03-event","03-settings-2200","03-settings-3000","03-settings-12000","03-settings-20000"},false);
        if(clipped){
            // Separate readability check after the stationary interval and its reference, never counted as a redraw success.
            await site.ExecuteScriptAsync("document.querySelector('#widget-tags-settings .widget-tag-actions button').scrollIntoView({behavior:'instant',block:'nearest'})");
            await Task.Delay(2200);
            Screen(owner,"06-after-scroll",start);
            var scrolled=await Geometry();
            Trace(new{stage="after-scroll",scrolled});
            await Browser(site,"07-scroll");
            Compare(scrolled,"07-scroll",new[]{"06-after-scroll"},true);
        }
        await recorder.Shutdown();
        var closed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.Closed+=(_,_)=>closed.SetResult(true);
        owner.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(25));
        Trace(new{stage="window-closed",passed});
        if(!passed)throw new IOException("Missing foreground region or navigation mismatch");
    }
}
