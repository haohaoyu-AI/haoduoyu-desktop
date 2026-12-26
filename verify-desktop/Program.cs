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

internal static class Program {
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
        return Run();
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Run(){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        int code=1;
        app.Startup+=async (_,_)=>{
            try{
                if(Mode=="standalone")await Independent();else await Installed();
                code=0;
            }catch(Exception e){Console.Error.WriteLine(e.GetType().Name+" "+e.Message+" "+e.StackTrace);}
            finally{app.Shutdown(code);}
        };
        app.Run();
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
    static async Task Independent(){
        // No desktop app window, host logic, site, credentials, pointer moves or resize.
        var root=new Grid();
        for(int i=0;i<3;i++)root.ColumnDefinitions.Add(new ColumnDefinition());
        var native=new TextBlock{Background=Brushes.MistyRose,Foreground=Brushes.Black,Padding=new Thickness(14),FontSize=20,Text="WPF native\n\nWAIT\n\nWAIT\n\nWAIT\n\nWAIT\n\nWAIT"};
        var hwnd=new WebView2();
        var composed=new WebView2CompositionControl();
        root.Children.Add(native);
        Grid.SetColumn(hwnd,1);root.Children.Add(hwnd);
        Grid.SetColumn(composed,2);root.Children.Add(composed);
        var window=new Window{Title="Independent timed controls",Content=root,Width=935,Height=618,Left=22,Top=33,WindowStartupLocation=WindowStartupLocation.Manual};
        window.Show();window.Activate();
        var env=await CoreWebView2Environment.CreateAsync(null,Directory.CreateTempSubdirectory().FullName);
        await hwnd.EnsureCoreWebView2Async(env);
        await composed.EnsureCoreWebView2Async(env);
        var a=hwnd.CoreWebView2;var b=composed.CoreWebView2;
        EnvironmentReport(window,b);
        async Task Prepare(CoreWebView2 core,string kind){
            var loaded=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted+=(_,e)=>loaded.TrySetResult(e.IsSuccess);
            core.NavigateToString("""
                <!doctype html><style>body{font:20px/1.5 Segoe UI;background:mistyrose;margin:14px}p{margin:42px 0}</style>
                KIND<p>WAIT</p><p>WAIT</p><p>WAIT</p><p>WAIT</p><p>WAIT</p><p>WAIT</p>
                <script>
                window.runOnce=()=>setTimeout(()=>{
                    document.body.style.background='#b6f3cd';
                    for (const row of document.querySelectorAll('p'))row.textContent='READY';
                    window.readyAt=Date.now();
                },2000);
                </script>
                """.Replace("KIND",kind));
            if(!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(20)))throw new IOException("Independent page load");
        }
        await Task.WhenAll(Prepare(a,"WebView2 HWND"),Prepare(b,"WebView2 composition"));
        await Task.Delay(2500);
        Screen(window,"00-control-initial",Now);
        long start=Now;
        await Task.WhenAll(a.ExecuteScriptAsync("runOnce()"),b.ExecuteScriptAsync("runOnce()"));
        await Task.Delay(1000);
        native.Text=native.Text.Replace("WAIT","READY");native.Background=Brushes.LightGreen;
        Trace(new {stage="native",start,at=Now});
        await Observe(window,"00-control",start);
        foreach(var (core,label) in new[]{(a,"hwnd"),(b,"composition")}){
            var state=await core.ExecuteScriptAsync("({readyAt:window.readyAt,lines:[...document.querySelectorAll('p')].filter(p=>p.textContent==='READY').length})");
            Trace(new {stage="control-dom",label,start,at=Now,state=JsonSerializer.Deserialize<JsonElement>(state)});
            await Browser(core,"00-control-"+label);
        }
        await Task.Delay(1500);
        Screen(window,"00-control-after-preview",start);
        hwnd.Dispose();composed.Dispose();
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
                    return {...window.__stationaryTiming,now:Date.now(),visibility:document.visibilityState,focus:document.hasFocus(),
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
        await Step(site,"02-todos","q('#site-nav [data-nav=todos]')","q('#site-nav .nav-item.active[data-nav=todos]') && document.body.textContent.includes('核对本周复盘指标')");
        if(await site.ExecuteScriptAsync("(()=>{const b=document.querySelector('[data-desktop-recordings]');if(!b)return false;b.click();return true})()")!="true")throw new IOException("No library sidebar");
        await Task.Delay(8000);
        var lib=Children<WebView2CompositionControl>(owner).Single(c=>c.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true).CoreWebView2;
        EnvironmentReport(owner,lib);
        Screen(owner,"03-library",Now);
        await Browser(lib,"03-library");
        const string row="[...document.querySelectorAll('#list button[data-recording-id]')].find(b=>b.textContent.includes('TITLE'))";
        await Step(lib,"04-existing-row",row.Replace("TITLE","合成归档第1页"),
            "q('#title')?.textContent==='合成归档第1页' && q('article#body')?.textContent.includes('合成摘要')");
        await Step(lib,"05-original-row",row.Replace("TITLE","合成读书会纪要"),
            "q('#title')?.textContent==='合成读书会纪要' && q('article#body')?.textContent.includes('讨论了本周读书计划')");
        if(Version=="3.11.8"){
            await Step(lib,"06-history-list","q('#historyTab')",
                "q('#list')?.textContent.includes('合成叶片观察20190224') && q('#detail')?.hidden");
            await Step(lib,"07-ordinary",row.Replace("TITLE","合成叶片观察20190224"),
                "q('#historyTranscript')?.textContent?.endsWith('普通长度文末') && q('#historySummary')?.textContent==='本次合成短文的摘要。' && !q('#historyText').hidden");
            await Step(lib,"08-long",row.Replace("TITLE","听懂讲座20200202"),
                "q('#historyTranscript')?.textContent?.length===180004 && q('#historyTranscript').textContent.endsWith('最后一句') && !q('#historyText').hidden");
        }
        await recorder.Shutdown();
    }
}
