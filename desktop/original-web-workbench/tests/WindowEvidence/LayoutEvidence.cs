using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Wpf;

// Load the exact installed assemblies. Use reflection for members absent in the legacy MSI.
internal static class LayoutEvidence
{
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    public static int Run(Application app,AssetCatalog assets,string installed,string data,string output,string phase)
    {
        if(Dns.GetHostAddresses("haoduoyu.xyz").Any(ip=>!IPAddress.IsLoopback(ip)))throw new IOException("Fixture not isolated");
        bool before=phase=="layout-before";
        var profile=FileSystemTrust.PrepareProfile(data);
        var window=new OriginalUiWindow(assets,profile,Path.Combine(data,"Recovery"),false){Title=before?"好多鱼工作台":"好多鱼工作台 体验版"};
        var host=typeof(OriginalUiWindow);
        host.GetProperty("LiveWebsite",Members)!.SetValue(window,true);
        host.GetProperty("IsolatedWebsiteFixture",Members)!.SetValue(window,true);
        using var icon=System.Drawing.Icon.ExtractIcon(Path.Combine(installed,"Haoduoyu.OriginalUi.exe"),0,32);
        if(icon!=null)window.Icon=Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        // Exercise classification, waiting for a folder, and archived audio without processing anything.
        var scope=File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"layout-scope.txt"));
        foreach(var stage in new[]{"unclassified","queued","done"}){
            var id=Guid.NewGuid().ToString("N");
            var dir=Directory.CreateDirectory(Path.Combine(data,"WidgetRecordings",id)).FullName;
            File.Copy(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"recording-tone.mp3"),Path.Combine(dir,"音频.mp3"));
            File.WriteAllText(Path.Combine(dir,"job.json"),JsonSerializer.Serialize(new{
                Id=id,Phase=stage,Mode=stage=="unclassified"?"":"long",Seconds=1,RecordingScope=scope,
                Started=DateTimeOffset.UtcNow,Paused=stage=="queued",Library=stage=="done"?"done":"",
                Status=stage=="queued"?"已存本机 · 请选择录音保存文件夹":"合成录音"
            }));
        }
        host.GetMethod("StartRecorderQueue",Members)!.Invoke(window,new object[]{data});
        var capture=new LiveCapture(window,output);
        int exit=1;
        window.Loaded+=async (_,_)=>{
            try{
                await window.Ready.WaitAsync(TimeSpan.FromSeconds(90));
                var browser=(WebView2CompositionControl)host.GetField("browser",Members)!.GetValue(window)!;
                var core=window.Core;
                async Task<string> Js(string script)=>await core.ExecuteScriptAsync(script);
                async Task Wait(string expression){
                    for(int i=0;i<150;i++){
                        if(await Js("Boolean("+expression+")")=="true")return;
                        await Task.Delay(120);
                    }
                    throw new IOException("Timed out: "+expression);
                }
                async Task Click(string selector){
                    var target="document.querySelector("+JsonSerializer.Serialize(selector)+")";
                    await Wait(target);
                    await Js(target+".click()");
                }
                async Task Measure(string name,string expression){
                    var json=await Js(expression);
                    capture.Mark(name+" "+json);
                    await capture.Still(name);
                    if(window.ActualWidth<=SystemParameters.WorkArea.Width)
                        LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"screen-"+name+".png"));
                    using var result=JsonDocument.Parse(json);
                    if(!before && !result.RootElement.GetProperty("ok").GetBoolean())throw new IOException(name+" "+json);
                }
                await Wait("document.querySelector('#site-nav [data-desktop-recordings]')");
                window.WindowState=WindowState.Normal;
                window.Left=window.Top=0;
                window.Height=SystemParameters.WorkArea.Height;
                window.Width=SystemParameters.WorkArea.Width;
                window.Activate();
                await Click("#site-nav [data-nav=settings]");
                await Wait("document.querySelector('#desktop-update-settings')");
                await Task.Delay(650);
                LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"screen-settings.png"));
                LatestWebsiteEvidence.IconSheet(Path.Combine(installed,"Haoduoyu.OriginalUi.exe"),Path.Combine(output,"icons.png"));
                capture.Mark($"Windows work area {SystemParameters.WorkArea}");
                foreach(var (width,zoom) in new[]{(1610,1d),(1050,1.25),(1920,1d)}){
                    window.Width=width;
                    browser.ZoomFactor=zoom;
                    await Task.Delay(500);
                    var prefix=width+"-zoom"+Math.Round(100*zoom)+"-";
                    capture.Mark($"Installed window {window.ActualWidth} DIP, DPI scale {capture.NativeScale}, zoom {capture.Zoom}");
                    await Click("#site-nav [data-nav=settings]");
                    foreach(var tab in new[]{"appearance","todo","ai","security"}){
                        var selector="[data-action=settings-tab][data-tab="+tab+"]";
                        await Click(selector);
                        await Wait("document.querySelector('"+selector+"[aria-pressed=true]') && document.querySelector('#desktop-update-settings')");
                        await Task.Delay(400);
                        await Measure(prefix+tab,"""
                            (()=>{
                              const box=s=>document.querySelector(s).getBoundingClientRect();
                              const edges=s=>[box(s).left,box(s).right];
                              const header=edges('#page-header'),tabs=edges('#main>.page-tabs'),card=edges('#desktop-update-settings');
                              const brand=box('#site-nav .brand').width, stop=box('[data-desktop-record] rect').width;
                              const ok=!brand&&!stop&&tabs[1]>tabs[0]&&tabs.every((x,i)=>Math.abs(x-header[i])<1&&Math.abs(x-card[i])<1);
                              return {ok,innerWidth,header,tabs,card,brand,stop};
                            })()
                            """);
                    }
                    await Click("#site-nav [data-nav=notes]");
                    await Wait("document.querySelector('#notes-entry-list .note-entry-saved') && document.querySelector('.notes-add-entry')?.offsetWidth");
                    await Task.Delay(500);
                    await Wait("document.querySelector('#notes-entry-list .note-entry-saved') && document.querySelector('.notes-add-entry')?.offsetWidth");
                    await Measure(prefix+"notes","""
                        (()=>{
                          const right=s=>document.querySelector(s).getBoundingClientRect().right;
                          const add=right('.notes-add-entry'),card=right('#notes-entry-list .note-entry-saved');
                          return {innerWidth,add,card,ok:Math.abs(add-card)<1};
                        })()
                        """);
                    await Click("#site-nav .nav-list [data-nav=review]");
                    await Wait("document.querySelector('[data-review-filter=metricsRange]')");
                    await Js("(()=>{const select=document.querySelector('[data-review-filter=metricsRange]');select.value='last';select.dispatchEvent(new Event('change',{bubbles:true}))})()");
                    await Wait("document.querySelectorAll('.review-quadrant-figure .review-trend-dot').length>=5");
                    await Js("document.querySelector('.review-quadrant-figure svg').scrollIntoView({block:'center',behavior:'instant'})");
                    await Task.Delay(450);
                    var point=JsonSerializer.Deserialize<double[]>(await Js("""
                        (()=>{const r=document.querySelector('.review-quadrant-figure .review-trend-dot').getBoundingClientRect();
                          return [r.x+r.width/2,r.y+r.height/2]})()
                        """))!;
                    await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",JsonSerializer.Serialize(new{type="mouseMoved",x=point[0],y=point[1]}));
                    await Task.Delay(180);
                    await Measure(prefix+"chart","""
                        (()=>{
                          const root=document.querySelector('.review-quadrant-figure');
                          const svg=root.querySelector('.review-trend-chart svg'),box=svg.getBoundingClientRect();
                          const dots=[...svg.querySelectorAll('.review-trend-dot')];
                          const labels=[...svg.querySelectorAll('text')].filter(t=>t.getBoundingClientRect().width);
                          const tip=root.querySelector('[data-trend-readout-target]').textContent;
                          const hover=dots.some(d=>d.dataset.trendReadout===tip);
                          const visible=dots.every(d=>{const r=d.getBoundingClientRect();return r.width&&r.height&&r.left>=0&&r.right<=innerWidth});
                          const clear=labels.every((l,i)=>{const r=l.getBoundingClientRect();return r.left>=0&&r.right<=innerWidth&&labels.slice(i+1).every(t=>{
                            const b=t.getBoundingClientRect();return b.left>=r.right||b.right<=r.left||b.top>=r.bottom||b.bottom<=r.top})});
                          return {innerWidth,width:box.width,height:box.height,dots:dots.length,hover,visible,clear,labels:labels.map(t=>t.textContent),
                            ok:box.height>=299&&labels.length>=4&&clear&&visible&&hover};
                        })()
                        """);
                }
                if(!before){
                    await Click("#site-nav [data-nav=notes]");
                    await Wait("document.documentElement.hasAttribute('data-desktop-library-ready') && document.querySelector('[data-notes-view=recordings]')?.offsetWidth===0");
                    await Click("[data-desktop-recordings]");
                    WebView2CompositionControl? page=null;
                    for(int i=0;i<120;i++){
                        page=(WebView2CompositionControl?)host.GetField("recordingPage",Members)!.GetValue(window);
                        if(page?.CoreWebView2 is {} library && await library.ExecuteScriptAsync("!!document.querySelector('#history:not([hidden])') && document.querySelectorAll('[data-recording-id]').length===3")=="true")break;
                        await Task.Delay(150);
                    }
                    var reader=page!.CoreWebView2;
                    foreach(var (filter,action) in new[]{("pending","classify"),("queue","retry")}){
                        await reader.ExecuteScriptAsync("document.querySelector('[data-filter="+filter+"]').click()");
                        if(await reader.ExecuteScriptAsync("document.querySelectorAll('[data-recording-id]').length===1 && !document.getElementById('"+action+"').hidden")!="true")
                            throw new IOException("Inaccessible recording: "+filter);
                        await capture.Still("library-"+filter,page);
                    }
                    await reader.ExecuteScriptAsync("document.querySelector('[data-filter]').click()");
                    if(await reader.ExecuteScriptAsync("document.querySelectorAll('[data-recording-id]').length===3")!="true")
                        throw new IOException("Missing local history");
                    await capture.Still("library",page);
                    LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"screen-library.png"));
                    await page!.CoreWebView2.ExecuteScriptAsync("document.querySelector('#history').click()");
                    await Wait("document.querySelector('#notes-recordings')?.offsetWidth && !document.documentElement.hasAttribute('data-desktop-recordings-open')");
                    await capture.Still("website-history");
                }
                exit=0;
            }catch(Exception e){
                capture.Mark(e.ToString());
                try{await capture.Still("failed");}catch(Exception){}
            }
            host.GetField("closeAuthorized",Members)!.SetValue(window,true);
            window.Close();
            app.Shutdown(exit);
        };
        window.Show();app.Run();return exit;
    }
}
