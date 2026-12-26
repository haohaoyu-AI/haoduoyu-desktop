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
    static async Task Installed(){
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
        async Task Step(CoreWebView2 page,string name,string element,string ready){
            // One semantic activation of an existing control. No pointer input, refresh, animation or polling.
            // Only timestamps live in memory. No additional body, HTML or credentials in the trace.
            string script="""
                (()=>{
                    const q=s=>document.querySelector(s);
                    const b=(ELEMENT);
                    if (!b || b.disabled) return false;
                    const trace={start:Date.now(),readyAt:0};
                    window.__stationaryTiming=trace;
                    const inspect=()=>{ if(READY){trace.readyAt=Date.now();observer.disconnect();} };
                    const observer=new MutationObserver(inspect);
                    observer.observe(document.body,{attributes:true,subtree:true,childList:true,characterData:true});
                    b.click();inspect();
                    return true;
                })()
                """.Replace("ELEMENT",element).Replace("READY",ready);
            long start=Now;
            if(await page.ExecuteScriptAsync(script)!="true"){
                Screen(owner,name+"-unavailable",start);
                throw new IOException("No enabled fixture control: "+name);
            }
            await Observe(owner,name,start);
            var state=await page.ExecuteScriptAsync("""
                (()=>{
                    const q=s=>document.querySelector(s);
                    return {...window.__stationaryTiming,now:Date.now(),width:innerWidth,height:innerHeight,visibility:document.visibilityState,focus:document.hasFocus(),
                        complete:!!(READY),characters:q('#historyTranscript')?.textContent?.length??0,
                        loading:!!q('#historyMessage')?.textContent?.includes('读取'),library:location.host==='library.recordings.invalid'};
                })()
                """.Replace("READY",ready));
            var info=JsonSerializer.Deserialize<JsonElement>(state);
            Trace(new {stage="client-dom",name,start,info});
            await Browser(page,name);
            await Task.Delay(1200);
            Screen(owner,name+"-after-preview",start);
            if(!info.GetProperty("complete").GetBoolean())throw new IOException("Missing expected DOM state: "+name);
        }
        if (Environment.GetEnvironmentVariable("INPUT_ONLY")=="1")
            await site.ExecuteScriptAsync("document.querySelector('#site-nav [data-nav=todos]').click()");
        else await Step(site,"02-todos","q('#site-nav [data-nav=todos]')","q('#site-nav .nav-item.active[data-nav=todos]') && document.body.textContent.includes('核对本周复盘指标')");
        if(await site.ExecuteScriptAsync("(()=>{const b=document.querySelector('[data-desktop-recordings]');if(!b)return false;b.click();return true})()")!="true")throw new IOException("No library sidebar");
        await Task.Delay(8000);
        var view=Children<WebView2>(owner).Single(c=>c.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true);
        var lib=view.CoreWebView2;
        var xy=view.PointToScreen(new Point(0,0));
        Trace(new{stage="recordings-geometry",view.ActualWidth,view.ActualHeight,view.IsVisible,xy.X,xy.Y,view.IsKeyboardFocusWithin});
        EnvironmentReport(owner,lib);
        Screen(owner,"03-library",Now);
        await Browser(lib,"03-library");
        const string row="[...document.querySelectorAll('#list button[data-recording-id]')].find(b=>b.textContent.includes('TITLE'))";
        if (Environment.GetEnvironmentVariable("INPUT_ONLY")!="1"){
        await Step(lib,"04-existing-row",row.Replace("TITLE","合成归档第1页"),
            "q('#title')?.textContent==='合成归档第1页' && q('article#body')?.textContent.includes('合成摘要')");
        await Step(lib,"05-original-row",row.Replace("TITLE","合成读书会纪要"),
            "q('#title')?.textContent==='合成读书会纪要' && q('article#body')?.textContent.includes('讨论了本周读书计划')");
        if(Version!="3.11.9")throw new IOException("Unexpected candidate");
        {
            await Step(lib,"06-history-list","q('#historyTab')",
                "q('#list')?.textContent.includes('合成叶片观察20190224') && q('#detail')?.hidden");
            await Step(lib,"07-ordinary",row.Replace("TITLE","合成叶片观察20190224"),
                "q('#historyTranscript')?.textContent?.endsWith('普通长度文末') && q('#historySummary')?.textContent==='本次合成短文的摘要。' && !q('#historyText').hidden");
            await Step(lib,"08-long",row.Replace("TITLE","听懂讲座20200202"),
                "q('#historyTranscript')?.textContent?.length===180004 && q('#historyTranscript').textContent.endsWith('最后一句') && !q('#historyText').hidden");
        }
        }
        Exception? issue=null;
        try { await Interaction(owner,view,root,recorder); return; }catch(Exception e){issue=e;Trace(new{stage="input-error",type=e.GetType().Name,e.Message});if(owner.IsVisible)Screen(owner,"16-input-error",Now);else throw;}
        Trace(new{stage="before-recorder-shutdown"});
        await recorder.Shutdown();
        Trace(new{stage="after-recorder-shutdown"});
        var closed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.Closed+=(_,_)=>closed.SetResult(true);
        owner.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(25));
        Trace(new{stage="window-closed"});
        if(issue!=null)throw issue;
    }
}
