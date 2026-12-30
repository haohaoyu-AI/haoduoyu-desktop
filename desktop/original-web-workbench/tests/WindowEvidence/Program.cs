// Load the signed-off MSI's exact managed host and embedded asset manifest. No production transport.
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

internal static class Program
{
    [STAThread] static int Main(string[] args){
        if(args.Length!=4 || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true")return 2;
        var minutes=args[1].StartsWith("reading-",StringComparison.Ordinal)?7:4;
        using var watchdog=new System.Threading.Timer(_=>{
            var reason="The isolated installed-window harness exceeded its "+minutes+"-minute deadline in "+args[1];
            Console.Error.WriteLine(reason);
            File.AppendAllText(Path.Combine(args[2],"watchdog.txt"),reason);
            Environment.Exit(1);
        },null,TimeSpan.FromMinutes(minutes),System.Threading.Timeout.InfiniteTimeSpan);
        var installed=Path.GetFullPath(args[0]);
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",installed+Path.DirectorySeparatorChar);
        AssemblyLoadContext.Default.Resolving+=(_,name)=>{
            var path=Path.Combine(installed,name.Name+".dll");return File.Exists(path)?AssemblyLoadContext.Default.LoadFromAssemblyPath(path):null;
        };
        NativeLibrary.Load(Path.Combine(installed,"WebView2Loader.dll"));
        var screen=System.Windows.Forms.Screen.PrimaryScreen;
        var layout=args[1].StartsWith("layout-",StringComparison.Ordinal);
        var restore=screen is null?null:RunnerDisplay.TrySize(screen.DeviceName,layout?1920:1366,layout?1080:768);
        try {return Scenario.Run(installed,args[1],args[2],args[3]);}
        finally {restore?.Invoke();}
    }
}
internal sealed class NoNetwork : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable){Content=new StringContent("{\"error\":{\"code\":\"FIXTURE_OFFLINE\"}}")});
}
internal static class Scenario
{
    internal static int Run(string installed,string phase,string directory,string seed){
        Directory.CreateDirectory(directory);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        using var manifest=typeof(App).Assembly.GetManifestResourceStream("HostAssetManifest")!;
        using var bytes=new MemoryStream();manifest.CopyTo(bytes);
        var assets=AssetCatalog.Load(Path.Combine(installed,"site"),bytes.ToArray());
        var data=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"evidence-profile-"+(phase is "reopen" || phase.StartsWith("widget",StringComparison.Ordinal)?"after":phase));
        if(phase=="login-lost-offline")data=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"evidence-profile-login-lost");
        if(phase=="login-expired-offline")data=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"evidence-profile-login-expired");
        if(phase=="login-offline")data=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"evidence-profile-login-widget");
        // 升级前、升级后、重启和退回四步用同一份资料。
        if(phase is "reading-before" or "reading-upgrade" or "reading-reopen" or "reading-back" or "reading-room-upgraded")data=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"evidence-profile-reading");
        if(phase=="reading-two-again")data=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"evidence-profile-reading-two");
        if(phase.StartsWith("reading-",StringComparison.Ordinal))return ReadingEvidence.Run(app,assets,data,directory,phase);
        var profile=FileSystemTrust.PrepareProfile(data);
        if(phase=="legacy-seed")return WebsiteLegacySeed.Run(app,assets,directory);
#if LOGIN_ACCEPTANCE
        if(phase.StartsWith("login-",StringComparison.Ordinal))return LoginEvidence.Run(app,assets,profile,directory,phase);
#endif
        if(phase.StartsWith("layout-"))return LayoutEvidence.Run(app,assets,installed,data,directory,phase);
        if(phase=="latest-website")return LatestWebsiteEvidence.Run(app,assets,installed,directory);
        if(phase.StartsWith("website-",StringComparison.Ordinal))return WebsiteEvidence.Run(app,assets,phase,directory);
        if(phase=="close")return CloseEvidence.Run(app,assets,profile,directory);
        if(phase=="network")return NetworkEvidence.Run(app,assets,profile,data,directory,installed,seed);
        var window=new OriginalUiWindow(assets,profile,Path.Combine(data,"Recovery"),false){Title="好多鱼工作台 体验版"};
        if(phase=="after")
        {
            var recorder=typeof(OriginalUiWindow).GetMethod("StartRecorderQueue",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)
                ?? throw new Exception("Installed recorder is missing");
            recorder.Invoke(window,new object[]{data});
        }
        using var appIcon=System.Drawing.Icon.ExtractAssociatedIcon(Path.Combine(installed,"Haoduoyu.OriginalUi.exe"));
        if(appIcon is not null)window.Icon=System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(appIcon.Handle,Int32Rect.Empty,System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        window.EnableWebsiteSync(new ReadOnlySyncTransport(new NoNetwork()));
        int code=1;
        if(phase.StartsWith("widget",StringComparison.Ordinal)){
            // This tool also builds against the released preview, which lacks these members: bind late.
            const System.Reflection.BindingFlags members=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic;
            void Call(string name)=>(typeof(OriginalUiWindow).GetMethod(name,members)??throw new Exception("The installed app has no "+name+".")).Invoke(window,null);
            var placementFile=(string)typeof(OriginalUiWindow).GetProperty("WindowFile",members)!.GetValue(window)!;
            // widget-signal starts normally: the other sign-in entry's signal arrives before the page is ready.
            if(phase=="widget-close")
                File.WriteAllText(placementFile,JsonSerializer.Serialize(new { Left=73,Top=51,Right=1097,Bottom=707,Maximized=false,Zoom=90 }));
            if(phase!="widget-signal")Call("LaunchForWidget");
            window.Loaded+=async(_,_)=>{
                try{
                    switch(phase){
                    case "widget":
                        if(window.IsVisible && window.Left+window.ActualWidth>SystemParameters.VirtualScreenLeft)
                            throw new Exception("A widget-only launch put the workbench on screen.");
                        await window.Ready.WaitAsync(TimeSpan.FromSeconds(90));
                        await WidgetEvidence.LaunchOnly(window,directory);
                        break;
                    case "widget-early":
                        // The owner opens the workbench (start menu, tray, the other sign-in entry) before the widget is up.
                        if(window.Ready.IsCompleted)throw new Exception("The page was ready before the early request could be tested.");
                        Call("ShowWorkspace");
                        await window.Ready.WaitAsync(TimeSpan.FromSeconds(90));
                        await WidgetEvidence.StaysOpen(window,directory,"launch-early");
                        break;
                    case "widget-signal":
                        if(window.Ready.IsCompleted)throw new Exception("The page was ready before the early signal could be tested.");
                        Call("OpenWidgetFromLaunch");
                        await window.Ready.WaitAsync(TimeSpan.FromSeconds(90));
                        await WidgetEvidence.StaysOpen(window,directory,"launch-signal");
                        break;
                    case "widget-close":
                        // Closing the widget of a widget-only session exits without touching the workbench's remembered placement.
                        var before=File.Exists(placementFile)?File.ReadAllBytes(placementFile):null;
                        var closed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        window.Closed+=(_,_)=>closed.TrySetResult();
                        await window.Ready.WaitAsync(TimeSpan.FromSeconds(90));
                        await WidgetEvidence.CloseUnopened(window);
                        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));
                        var after=File.Exists(placementFile)?File.ReadAllBytes(placementFile):null;
                        if(before is null ? after is not null : after is null || !before.AsSpan().SequenceEqual(after))
                            throw new Exception("A session that never showed the workbench changed its remembered placement.");
                        File.WriteAllText(Path.Combine(directory,"widget-close-placement.txt"),before is null?"(no saved placement)":System.Text.Encoding.UTF8.GetString(before));
                        break;
                    default: throw new Exception("Unknown widget phase "+phase);
                    }
                    code=0;
                }catch(Exception e){Console.Error.WriteLine(e);File.WriteAllText(Path.Combine(directory,phase+"-error.txt"),e.ToString());}
                app.Shutdown(code);
            };
            window.Show();app.Run();return code;
        }
        window.Loaded+=async(_,_)=>{
            var capture=new LiveCapture(window,directory);
            if(phase=="reopen"){
                try{
                    await window.Ready.WaitAsync(TimeSpan.FromSeconds(90));
                    var stateFile=Path.Combine(Path.GetDirectoryName(profile)!,"window-placement.json");
                    using var state=JsonDocument.Parse(File.ReadAllText(stateFile));
                    if(!state.RootElement.GetProperty("Maximized").GetBoolean() || window.WindowState!=WindowState.Maximized ||
                        Math.Abs(capture.Zoom-1.25)>.001) throw new Exception("Failed to restore maximized state or user zoom.");
                    window.WindowState=WindowState.Normal;
                    await Task.Delay(400);
                    capture.VerifyRestoredPosition(state.RootElement);
                    capture.Mark("新进程成功恢复最大化、普通窗口位置和 125% 软件缩放");
                    code=0;
                }catch(Exception e){Console.Error.WriteLine(e);File.WriteAllText(Path.Combine(directory,"error.txt"),e.ToString());}
                app.Shutdown(code);
                return;
            }
            var recording=capture.Record();
            try{
                await window.Ready.WaitAsync(TimeSpan.FromSeconds(90));
                var core=window.Core;
                async Task<JsonElement> Js(string expression){
                    var reply=await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",JsonSerializer.Serialize(new{expression,awaitPromise=true,returnByValue=true}));
                    using var doc=JsonDocument.Parse(reply);
                    if(doc.RootElement.TryGetProperty("exceptionDetails",out var ex))throw new InvalidDataException(ex.ToString());
                    var result=doc.RootElement.GetProperty("result");
                    return result.TryGetProperty("value",out var v)?v.Clone():default;
                }
                async Task Until(string expr){for(int i=0;i<80;i++){if((await Js("Boolean("+expr+")")).GetBoolean())return;await Task.Delay(100);}throw new Exception("Page did not reach "+expr);}
                async Task Click(string sel){var q=JsonSerializer.Serialize(sel);await Until("document.querySelector("+q+")");await Js("document.querySelector("+q+").click()");}
                async Task Key(string key,bool shift=false){
                    var mods=2+(shift?8:0);
                    foreach(var type in new[]{"keyDown","keyUp"})await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
                        JsonSerializer.Serialize(new{type,key,code=key.Length==1&&char.IsDigit(key[0])?"Digit"+key:"Key"+key.ToUpperInvariant(),modifiers=mods,windowsVirtualKeyCode=(int)char.ToUpperInvariant(key[0])}));
                    await Task.Delay(330);
                }
                await Until("document.querySelector('#todo-text')");
                await Js(File.ReadAllText(seed));await Js("window.seedEvidence()");
                core.Reload();await Task.Delay(500);await Until("document.querySelectorAll('#todo-items .daily-todo-row').length>=24");
                capture.Mark("启动及合成资料就绪");await Task.Delay(750);
                window.WindowState=WindowState.Maximized;await Task.Delay(500);capture.Mark("最大化");capture.Geometry("maximized",phase=="after");
                window.WindowState=WindowState.Normal;await Task.Delay(450);capture.Mark("还原");
                if(phase=="after")await capture.CheckSnap();
                window.WindowState=WindowState.Maximized;await Task.Delay(400);
                async Task Scroll(string label){
                    JsonElement info=default;
                    double remaining=0;
                    for(int attempt=0;attempt<5;attempt++){
                        await Js("window.scrollTo({top:document.scrollingElement.scrollHeight,behavior:'instant'})");
                        await Task.Delay(230);
                        info=await Js("(()=>{const e=document.scrollingElement;return {position:e.scrollTop,height:e.scrollHeight,viewport:e.clientHeight}})()");
                        remaining=info.GetProperty("height").GetInt32()-info.GetProperty("viewport").GetInt32()-info.GetProperty("position").GetDouble();
                        if(remaining<=2)break;
                    }
                    var nested=await Js("""
                        [...document.querySelectorAll('#app,.shell,.workspace,#main,#page-content,#todo-history,.todo-calendar-scroll')]
                          .filter(el=>el.checkVisibility() && /^(auto|scroll)$/.test(getComputedStyle(el).overflowY) && el.scrollHeight>el.clientHeight+2)
                          .map(el=>el.id||el.className)
                        """);
                    if(phase=="after" && nested.GetArrayLength()!=0)throw new Exception("Additional vertical page scroll in "+label+": "+nested);
                    if(label=="待办 history"){
                        var columns=await Js("getComputedStyle(document.querySelector('.todo-calendar-grid')).gridTemplateColumns.split(' ').length");
                        if(columns.GetInt32()!=7)throw new Exception("Calendar lost its seven columns while scrolling");
                    }
                    capture.Mark(label+" "+info);
                    if(remaining>2 && phase=="after")throw new Exception("Document did not reach bottom: "+label);
                    await Js("window.scrollTo({top:0,behavior:'instant'})");await Task.Delay(200);
                }
                foreach(var panel in new[]{"","future","history","templates"}){
                    await Click("[data-action=todo-panel][data-panel='"+panel+"']");await Task.Delay(320);await Scroll("待办 "+panel);
                }
                await Click("[data-action=todo-panel][data-panel='']");
                await Until("document.querySelectorAll('#todo-items .daily-todo-row').length>=24");
                async Task CheckPointer(string selector,string label,int exit=0){
                    var query=JsonSerializer.Serialize(selector);
                    await Js($"document.querySelector({query}).scrollIntoView({{block:'nearest'}})");
                    var point=await Js($"(()=>{{const r=document.querySelector({query}).getBoundingClientRect();return {{x:r.x+r.width/2,y:r.y+r.height/2}}}})()");
                    capture.MoveCursor(point.GetProperty("x").GetDouble(),point.GetProperty("y").GetDouble());
                    await Task.Delay(200);
                    var entered=await Js($"document.querySelector({query}).matches(':hover')");
                    var rowPaint=await Js("""
                        (()=>{const rows=[...document.querySelectorAll('#todo-items .daily-todo-row')];
                          const sample=document.createElement('span');
                          sample.style.backgroundColor=getComputedStyle(rows[0]).getPropertyValue('--site-surface-warm');
                          return rows.every(el=>getComputedStyle(el).backgroundColor===(el.matches(':hover')?sample.style.backgroundColor:'rgba(0, 0, 0, 0)'));
                        })()
                        """);
                    if(exit!=0){capture.LeaveClient(exit==2);await Task.Delay(200);}
                    var paint=await Js($"(()=>{{const el=document.querySelector({query}),s=getComputedStyle(el);return {{hover:el.matches(':hover'),background:s.backgroundColor,filter:s.filter}}}})()");
                    capture.Mark($"Windows pointer: {label} entered={entered} rowPaint={rowPaint} final={paint}");
                    if(phase=="after" && (!entered.GetBoolean() || !rowPaint.GetBoolean() || paint.GetProperty("hover").GetBoolean()!=(exit==0) ||
                        (exit!=0 && selector.StartsWith("#todo-items") && paint.GetProperty("background").GetString()!="rgba(0, 0, 0, 0)")))
                        throw new Exception("Windows mouse hit test failed: "+label);
                }
                foreach(var n in new[]{1,2,3,2,1})await CheckPointer($"#todo-items .daily-todo-row:nth-child({n})","row "+n);
                await CheckPointer("#todo-items .daily-todo-row:first-child","row to native caption",1);
                await CheckPointer("#site-nav .nav-item[data-nav=ideas]","navigation to taskbar",2);
                await CheckPointer("#daily-todos .todo-page-tab[data-panel=future]","tab to native caption",1);
                foreach(var (page,key) in new[]{("notes","2"),("ideas","3"),("ai-reports","4"),("review","5"),("settings","")}){
                    if(phase=="after"&&key!="")await Key(key);else await Click("#site-nav .nav-item[data-nav='"+page+"']");
                    await Until("document.querySelector('#site-nav .nav-item.active[data-nav="+page+"]')");
                    await Task.Delay(480);await Scroll(page);
                    if(page=="review" && phase=="before"){
                        var original=await Js("""
                            (async()=>{
                              const lifecycle=window.haoduoyuLocalLifecycle, id='evidence-idle-review';
                              lifecycle.requestFlush(id);
                              for(let i=0;i<20&&lifecycle.status(id)==='pending';i++)await new Promise(r=>setTimeout(r,50));
                              const result={state:lifecycle.status(id),message:document.querySelector('#toasts .error:last-child')?.textContent};
                              lifecycle.resume(id);
                              return result;
                            })()
                            """);
                        capture.Mark("3.2 复盘空闲关窗协议 "+original);
                    }
                }
                if(phase=="after"){
                    await Key("1");
                    await Until("document.querySelector('#site-nav .nav-item.active[data-nav=todos]')");
                    await Key("n");await Until("document.activeElement?.id==='todo-text'");
                    await Key("n",true);await Until("document.activeElement?.matches('#notes-active-entry textarea')");
                    capture.Mark("Ctrl+N、Ctrl+Shift+N");
                }
                await Key("k");await Until("document.querySelector('#desktop-command-query')");
                await Task.Delay(430);await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent","{\"type\":\"keyDown\",\"key\":\"Escape\",\"windowsVirtualKeyCode\":27}");
                await Click("#site-nav .nav-item[data-nav=todos]");await Task.Delay(450);
                await capture.Stop(recording);
                if(phase=="after"){
                    await Js(File.ReadAllText(seed));
                    await WidgetEvidence.Run(window,Js,directory);
                    capture.Mark("挂件离线写入、工作区双向可见、位置和置顶恢复");
                    await capture.Matrix(core);
                    await Js("chrome.webview.postMessage('app-zoom:125')");
                    await Until("Math.abs(devicePixelRatio-1.25*"+capture.NativeScale.ToString(System.Globalization.CultureInfo.InvariantCulture)+")<0.02");
                    capture.Mark("更改内容缩放为 125%，下一次启动验证恢复");
                }
                code=0;
            }catch(Exception e){Console.Error.WriteLine(e);File.WriteAllText(Path.Combine(directory,"error.txt"),e.ToString());}
            finally{
                try{await capture.Stop(recording);}
                catch(Exception e){Console.Error.WriteLine(e);code=1;}
                app.Shutdown(code);
            }
        };
        window.Show();app.Run();return code;
    }
}
