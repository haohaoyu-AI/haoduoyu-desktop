using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using Haoduoyu.OriginalUi.Recorder;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using System.Runtime.InteropServices;

internal static class Program
{
    [STAThread] static int Main(string[] args){
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true")return 2;
        AssemblyLoadContext.Default.Resolving+=(_,name)=>{
            var file=Path.Combine(args[0],name.Name+".dll");
            return File.Exists(file)?AssemblyLoadContext.Default.LoadFromAssemblyPath(file):null;
        };
        System.Diagnostics.Trace.Listeners.Add(new System.Diagnostics.ConsoleTraceListener());
        NativeLibrary.Load(Path.Combine(args[0],"WebView2Loader.dll"));
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",args[0]+Path.DirectorySeparatorChar);
        return Run(args[0],args[1],args[2]);
    }
    internal static IEnumerable<T> Children<T>(DependencyObject node) where T:FrameworkElement{
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){
            var child=VisualTreeHelper.GetChild(node,i);
            if(child is T match && match.IsVisible)yield return match;
            foreach(var next in Children<T>(child))yield return next;
        }
    }
    static void Click(Window w,string name)=>Children<Button>(w).First(b=>Equals(b.Content,name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal static void Shot(Window w,string evidence,string name){
        w.UpdateLayout();
        var image=new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth),(int)Math.Ceiling(w.ActualHeight),96,96,PixelFormats.Pbgra32);
        image.Render(w);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
        using var output=File.Create(Path.Combine(evidence,name+".png"));encoder.Save(output);
    }
    internal static async Task Wait(Func<bool> ready,int seconds=10,string what="Expected recording setup state not reached"){
        for(int i=0;i<seconds*20;i++){if(ready())return;await Task.Delay(50);}
        throw new IOException(what);
    }
    internal static Task Sidebar(OriginalUiWindow owner)=>Press(owner,"[data-desktop-record]");
    internal static async Task Press(OriginalUiWindow owner,string selector,CoreWebView2? library=null)
    {
        string position="""
            (()=>{
                const b=document.querySelector('SELECTOR');
                if(!b?.offsetWidth || b.disabled)return null;
                b.scrollIntoView({block:'nearest',behavior:'instant'});
                const r=b.getBoundingClientRect(),x=r.left+r.width/2,y=r.top+r.height/2;
                return b.contains(document.elementFromPoint(x,y))?[x,y]:null;
            })()
            """.Replace("SELECTOR",selector);
        var core=library??owner.Core;
        for(int i=0;i<50;i++){
            if(JsonSerializer.Deserialize<double[]>(await core.ExecuteScriptAsync(position)) is {Length:2} xy){
                Task Mouse(string type)=>core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    JsonSerializer.Serialize(new{type,x=xy[0],y=xy[1],button=type=="mouseMoved"?"none":"left",
                        buttons=type=="mousePressed"?1:0,clickCount=type=="mouseMoved"?0:1}));
                await Mouse("mouseMoved");
                await Task.Delay(80);
                if(await core.ExecuteScriptAsync("""
                    (()=>{
                        const b=document.querySelector('SELECTOR:enabled:hover');
                        if(!b)return false;
                        window.recorderHit=false;
                        b.addEventListener('click',e=>window.recorderHit=e.isTrusted,{once:true,capture:true});
                        return true;
                    })()
                    """.Replace("SELECTOR",selector))=="true"){
                    await Mouse("mousePressed");
                    await Mouse("mouseReleased");
                    if(await core.ExecuteScriptAsync("window.recorderHit")!="true")
                        throw new IOException("WebView2 did not deliver a trusted sidebar recorder click");
                    Console.WriteLine($"WebView2 trusted recorder click at {xy[0]},{xy[1]} foreground={owner.IsActive}");
                    return;
                }
            }
            await Task.Delay(100);
        }
        throw new IOException("Sidebar recorder is not visible, enabled and hit-testable");
    }

    static async Task CheckFirstSecond(OriginalUiWindow owner,WidgetRecorder recorder,string stage,int seconds=30)
    {
        // Require the original exact second, a running native capture and a visible clock.
        const string visible="""
            (()=>{
                const b=document.querySelector('[data-desktop-record][data-active=true]');
                const t=b?.querySelector('time');
                return !!t?.offsetWidth && t.textContent==='00:01';
            })()
            """;
        for(int n=0;n<seconds*10;n++){
            if(recorder.IsRecording && await owner.Core.ExecuteScriptAsync(visible)=="true"){
                Console.WriteLine($"{stage}: native recording, sidebar 00:01 at {recorder.Elapsed.TotalMilliseconds:F0}ms");
                return;
            }
            await Task.Delay(100);
        }
        var state=await owner.Core.ExecuteScriptAsync("""
            (()=>{const b=document.querySelector('[data-desktop-record]');
                return {active:b?.dataset.active,disabled:b?.disabled,clock:b?.querySelector('time')?.textContent}})()
            """);
        throw new IOException($"{stage}: expected visible sidebar 00:01, native={recorder.IsRecording}, elapsed={recorder.Elapsed}, DOM={state}");
    }

    internal static void RecordHotKey(OriginalUiWindow owner)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        object[] args={IntPtr.Zero,0x0312,(IntPtr)0x41d3,IntPtr.Zero,false};
        typeof(OriginalUiWindow).GetMethod("CaptureHook",flags)!.Invoke(owner,args);
        if(!(bool)args[4])throw new IOException("Recording hotkey not handled");
    }

    static int Run(string installed,string evidence,string workspace){
        Directory.CreateDirectory(evidence);
        var root=Directory.CreateTempSubdirectory().FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        using var manifest=typeof(App).Assembly.GetManifestResourceStream("HostAssetManifest")!;
        using var stream=new MemoryStream();manifest.CopyTo(stream);
        var assets=AssetCatalog.Load(Path.Combine(installed,"site"),stream.ToArray());
        var owner=new OriginalUiWindow(assets,FileSystemTrust.PrepareProfile(root),Path.Combine(root,"Recovery"),false)
            {Title="好多鱼工作台",LiveWebsite=true,IsolatedWebsiteFixture=true};
        var tone=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"recording-tone.mp3");
        var model=new Model();
        using var http=new HttpClient(model);
        // 走查前面用合成音轨；最后一步换成真麦克风，复现「点录音就失败」。
        var microphone=false;
        var recorder=new WidgetRecorder(workspace,interrupted=>microphone?(IRecordingCapture)new MicrophoneCapture(interrupted):new Tone(tone,interrupted),http);
        // Actions 的窗口不一定拿得到前台。默认按主人正在看主窗口走，后台录音那几步再改。
        owner.RecordingInFront=()=>true;
        var library=new RecordingLibrary(recorder.Store);
        var keys=recorder.Keys;
        owner.AttachRecorder(recorder);
        bool fresh=workspace.EndsWith("fresh-recorder");
        var old=keys.List();
        if(old.Keys.Count==0 && workspace.EndsWith("preview-recording-walkthrough")){
            keys.Add("升级验收合成钥匙",Guid.NewGuid().ToString("N")+"1234");
            old=keys.List();
        }
        var local=fresh?null:old.Keys.Single();
        if(local!=null)model.Expected=keys.Secret(local.Id);
        var code=1;
        owner.Loaded+=async (_,_)=>{
            try{
                async Task SaveDefault(){
                    for(int i=0;i<200;i++){
                        var page=Children<WebView2>(owner).FirstOrDefault(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true)?.CoreWebView2;
                        if(page!=null && await page.ExecuteScriptAsync("document.querySelector('#modes')?.open")=="true"){
                            await page.ExecuteScriptAsync("document.querySelector('[data-mode=diary]').click();document.querySelector('#saveModes').click()");
                            return;
                        }
                        await Task.Delay(100);
                    }
                    throw new IOException("Missing post-record classification");
                }
                async Task Until(string expression){
                    for(int n=0;n<300;n++){
                        if(Children<WebView2>(owner).Any(b=>b.CoreWebView2!=null) && await owner.Core.ExecuteScriptAsync(expression)=="true")return;
                        await Task.Delay(100);
                    }
                    throw new IOException("Settings control did not reach expected state: "+expression);
                }
                await Until("document.querySelectorAll('[data-desktop-record]').length===1 && !!document.querySelector('[data-desktop-record]+[data-nav=settings]')");
                await Wait(()=>owner.Caption.Widget.IsEnabled && recorder.Reporter.Scope?.Length==64,20,"Recording identity was not verified");
                if(!fresh)RecordingFolder.Select(recorder.Store,recorder.Reporter.Identity.Owner,Path.Combine(root,"同步文件夹"));
                await owner.Core.ExecuteScriptAsync("document.querySelector('[data-desktop-record]').click()");
                await Task.Delay(200);
                if(recorder.IsRecording)throw new IOException("Synthetic script started the microphone");
                const string fitsSidebar="""
                    (()=>{
                      const b=document.querySelector('[data-desktop-record]'),box=b.getBoundingClientRect();
                      return box.width>0 && [...b.children].every(child=>{
                        const r=child.getBoundingClientRect();
                        return !r.width || (r.left>=box.left && r.right<=box.right);
                      });
                    })()
                    """;
                await Until(fitsSidebar);
                await Until("window.__haoduoyuRecordingSettings===true && Object.getOwnPropertyDescriptor(window,'__haoduoyuRecordingSettings').writable===false");
                await PageShot(owner.Core,"00-first-launch");
                if(fresh){
                    await owner.Core.ExecuteScriptAsync("document.querySelector('[data-nav=settings]').click()");
                    await Until("!!document.querySelector('[data-action=settings-tab][data-tab=todo]')");
                    await owner.Core.ExecuteScriptAsync("document.querySelector('[data-action=settings-tab][data-tab=todo]').click()");
                    await Until("[...document.querySelectorAll('#desktop-widget-tags-settings button')].some(b=>b.textContent==='Windows 录音设置与用量')");
                    await owner.Core.ExecuteScriptAsync("document.querySelector('#desktop-widget-tags-settings').scrollIntoView({block:'center'})");
                    await PageShot(owner.Core,"00-settings");
                    var target=JsonSerializer.Deserialize<double[]>(await owner.Core.ExecuteScriptAsync("""
                        (()=>{
                            const b=[...document.querySelectorAll('#desktop-widget-tags-settings button')].find(b=>b.textContent==='Windows 录音设置与用量');
                            b.scrollIntoView({block:'center',behavior:'instant'});
                            const r=b.getBoundingClientRect();return [r.x+r.width/2,r.y+r.height/2];
                        })()
                        """))!;
                    foreach(var type in new[]{"mousePressed","mouseReleased"})
                        await owner.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",JsonSerializer.Serialize(new{type,x=target[0],y=target[1],button="left",clickCount=1}));
                    Window? SettingsDialog()=>Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.Title=="录音设置" && w.IsVisible);
                    await Wait(()=>SettingsDialog()!=null,12,"总设置未能打开录音设置");
                    var settings=SettingsDialog()!;
                    await Task.Delay(300);
                    Shot(settings,evidence,"00-recording-settings");
                    settings.Close();
                    owner.Activate();
                    await Sidebar(owner);
                    await CheckFirstSecond(owner,recorder,"fresh install");
                    await Until(fitsSidebar+" && document.querySelector('[data-desktop-record] time').offsetWidth>0");
                    await PageShot(owner.Core,"01-first-recording");
                    RecordHotKey(owner);
                    await Wait(()=>library.List().Any(r=>r.HasAudio && r.Unclassified));
                    var original=library.List().Single();
                    await Wait(()=>Children<WebView2>(owner).Any(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true));
                    var freshPage=Children<WebView2>(owner).Single(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true).CoreWebView2;
                    for(int i=0;i<200 && await freshPage.ExecuteScriptAsync("document.querySelector('#modes')?.open")!="true";i++)await Task.Delay(100);
                    await PageShot(freshPage,"02-after-stop");
                    await freshPage.ExecuteScriptAsync("document.querySelector('#cancelModes').click();document.querySelector('#recovery:not([open]) summary')?.click();document.querySelector('#recovery [data-recording-id]').click()");
                    await recorder.Retry(original.Id);
                    if(!library.List().Single().Unclassified || model.Processing || await freshPage.ExecuteScriptAsync("!document.querySelector('#classify').hidden && !document.querySelector('#modes').open")!="true")
                        throw new IOException("Unclassified recording must stay local");
                    await PageShot(freshPage,"03-pending");
                    if(await freshPage.ExecuteScriptAsync("Array.from(document.querySelectorAll('[data-filter]:not([hidden])'),x=>x.dataset.filter).join(',')==='long,diary' && document.querySelectorAll('.mode-card').length===2 && !document.querySelector('[data-mode=note],header #settings,header #history')")!="true")
                        throw new IOException("Unexpected recording choices or duplicate navigation");
                    // Supply exactly the JSON the host would post after the new site's recordingIndex.
                    // The pinned old page stays unmodified. No cloud media request is issued.
                    freshPage.PostWebMessageAsJson(JsonSerializer.Serialize(new {cloud=new object[]{
                        new {id="archive:demo",source="dedao",title="合成访谈记录",business_day="2026-12-14",mode="long",status_label="可回听"},
                        new {id="mobile-demo",source="app",title="合成手机日记",business_day="2026-12-15",mode="diary",status_label="已整理"},
                        new {id="web-demo",source="web",mode="long",title="合成网页录音",business_day="2026-12-16",localOnly=true,status="failed",status_label="失败，可重试"}
                    }}));
                    await freshPage.ExecuteScriptAsync("document.querySelector('#recovery[open] summary')?.click()");
                    for(int i=0;i<50 && await freshPage.ExecuteScriptAsync("document.querySelectorAll('[data-recording-id]').length===3")!="true";i++)await Task.Delay(100);
                    if(await freshPage.ExecuteScriptAsync("document.querySelectorAll('[data-recording-id]').length===3 && document.querySelector('#list').innerText.includes('本机待传')")!="true")
                        throw new IOException("Missing site, archive or pending row");
                    await PageShot(freshPage,"04-merged-cards");
                    // 旧版网站的回执不带新字段：顶栏没有导入，也没有标签。
                    if(await freshPage.ExecuteScriptAsync("['#import','#transfers','#labels'].every(s=>document.querySelector(s).hidden)")!="true")
                        throw new IOException("Old site receipt must not reveal import or labels");
                    // 新版网站的回执里宿主原样转给录音页的那几样：顶栏直接有「导入录音」和带数字的「导入进度」，来源能筛出导入，标签看得到、能点开改。
                    freshPage.PostWebMessageAsJson(JsonSerializer.Serialize(new Dictionary<string,object?>{
                        ["cloud"]=new object[]{
                            new {id="archive:demo",source="dedao",title="合成访谈记录",business_day="2026-12-14",mode="long",status_label="可回听",origin="dedao",labels=new[]{"采访"},can_label=true},
                            new {id="mobile-demo",source="app",title="合成手机日记",business_day="2026-12-15",mode="diary",status_label="已整理",origin="haoduoyu",labels=Array.Empty<string>(),can_label=false},
                            new {id="web-demo",source="web",mode="long",title="合成网页录音",business_day="2026-12-16",localOnly=true,status="failed",status_label="失败，可重试",origin="import",labels=Array.Empty<string>(),can_label=false},
                            new {id="import-demo",source="web",mode="long",title="合成导入的课",business_day="2026-12-16",status_label="已整理",origin="import",labels=new[]{"上课"},can_label=true}},
                        ["labels"]="ready",["label_choices"]=new[]{"上课","会议"},["import"]=true,
                        ["transfers"]=new {sending=1,sent=0,attention=0,percent=40}}));
                    for(int i=0;i<50 && await freshPage.ExecuteScriptAsync("!document.querySelector('#import').hidden && !!document.querySelector('[data-recording-id=\"site:import-demo\"]')")!="true";i++)await Task.Delay(100);
                    var importPage193=await freshPage.ExecuteScriptAsync("""
                        (()=>{const q=s=>document.querySelector(s),all=s=>[...document.querySelectorAll(s)],names=()=>all('[data-recording-id] strong').map(n=>n.textContent).sort().join('|');
                        const pick=label=>{q('#tools button:last-child').click();all('#panel .filter-chip').find(b=>b.textContent===label).click();return names();};
                        if(q('#import').hidden||q('#transfers').hidden||q('#transferBadge').textContent!=='40%')return 'top';
                        if(pick('得到大脑')!=='合成访谈记录')return 'dedao:'+names();
                        if(pick('导入')!=='合成导入的课|合成网页录音')return 'import:'+names();
                        q('[data-recording-id="site:import-demo"]').click();
                        if(q('#status').textContent!=='导入 · 已整理'||!q('#labels').textContent.includes('上课')||!q('#labelEdit'))return 'labels:'+q('#status').textContent+q('#labels').textContent;
                        q('#labelEdit').click();
                        if(!q('#labelNew')||!q('#labelAdd'))return 'edit';
                        pick('全部');q('#byTag').click();
                        const tags=all('#rail .tags-nav button').map(n=>n.textContent.replace(/\d+$/,'').trim()).filter(t=>t!=='全部'&&t!=='未标注').sort().join('|');
                        q('#byDate').click();
                        return tags==='上课|采访'?'ok':'filter:'+tags;})()
                        """);
                    if(importPage193!="\"ok\"")throw new IOException("Import, source filter or labels missing on the recordings page: "+importPage193);
                    await PageShot(freshPage,"04b-import-source-labels");
                    // 还原成上面那份旧版回执，后面的检查照旧。
                    freshPage.PostWebMessageAsJson(JsonSerializer.Serialize(new {cloud=new object[]{
                        new {id="archive:demo",source="dedao",title="合成访谈记录",business_day="2026-12-14",mode="long",status_label="可回听"},
                        new {id="mobile-demo",source="app",title="合成手机日记",business_day="2026-12-15",mode="diary",status_label="已整理"},
                        new {id="web-demo",source="web",mode="long",title="合成网页录音",business_day="2026-12-16",localOnly=true,status="failed",status_label="失败，可重试"}
                    }}));
                    for(int i=0;i<50 && await freshPage.ExecuteScriptAsync("document.querySelector('#import').hidden && document.querySelectorAll('[data-recording-id]').length===3")!="true";i++)await Task.Delay(100);
                    // 更新前录的、没选文件夹的一条：队列走过也不转写，写明点哪里开始。
                    var earlier=new RecordingJob{RecordingScope=recorder.Reporter.Identity.Owner,Mode="diary",Phase="queued",Seconds=1,Status=RecordingFolder.EarlierUnsorted};
                    var earlierDir=Directory.CreateDirectory(library.DirectoryFor(earlier.Id)).FullName;
                    File.Copy(tone,Path.Combine(earlierDir,RecordingFiles.Audio));
                    earlier.Save(earlierDir);
                    recorder.Resume();
                    await freshPage.ExecuteScriptAsync("document.querySelector('[data-filter=diary]')?.click()");
                    await Wait(()=>library.Read(earlier.Id).Status==RecordingFolder.Earlier,70,"以前的录音没有停下来等主人");
                    var earlierRow="document.querySelector('[data-recording-id=\""+earlier.Id+"\"]')";
                    for(int i=0;i<100 && await freshPage.ExecuteScriptAsync("!!"+earlierRow)!="true";i++)await Task.Delay(100);
                    await freshPage.ExecuteScriptAsync(earlierRow+"?.click()");
                    if(await freshPage.ExecuteScriptAsync("document.querySelector('#status').textContent==='"+RecordingFolder.Earlier+"' && !document.querySelector('#retry').hidden && document.querySelector('#retry').textContent==='转成文字' && document.querySelector('#list .list-retry').textContent==='转成文字' && !document.querySelector('#status').classList.contains('failed')")!="true" || model.Processing)
                        throw new IOException("以前的录音没有「转成文字」按钮，或自己开始转写了");
                    await PageShot(freshPage,"05-earlier-recording");
                    var savedLocal=Path.Combine(root,"unfiled.mp3");
                    if(await freshPage.ExecuteScriptAsync("!document.querySelector('#saveAudio').hidden")!="true")
                        throw new IOException("未归档时缺少下载入口");
                    await OwnedRestoreDialogs.SaveLocalRecording(owner,()=>freshPage.ExecuteScriptAsync("document.querySelector('#saveAudio').click()"),savedLocal);
                    await Wait(()=>File.Exists(savedLocal),15,"未保存本机录音");
                    if(model.Processing || !File.ReadAllBytes(savedLocal).SequenceEqual(File.ReadAllBytes(tone)))
                        throw new IOException("下载触发了整理或 MP3 不一致");
                    await recorder.Delete(earlier.Id,false);
                    await freshPage.ExecuteScriptAsync("document.querySelector('#back').click()");
                    await RealMicrophone.CheckSpeech(owner,recorder,evidence);
                    // 宿主夹在录音页和网站之间的那几步，在真窗口里从头走到尾：读到新版回执、贴标签、存不上、问进度、点导入进度、点导入录音。
                    // 钉住的这版网站还没有这些新接口：在它把桥冻住之前垫上新版网站会给的那几样（全是合成数据），页面别处原样不动。
                    await owner.Core.AddScriptToExecuteOnDocumentCreatedAsync("""
                        if(self===top && location.origin==='https://haoduoyu.xyz'){
                          const freeze=Object.freeze,calls=window.__siteCalls=[];
                          Object.freeze=function(o){
                            if(o && o.version===1 && typeof o.readTodos==='function' && !Object.isFrozen(o) && !window.__siteBridge){
                              window.__siteBridge=true;
                              let labels=['上课'];
                              o.recordingIndex=async()=>({items:[
                                  {id:'import-demo',source:'web',mode:'long',title:'合成导入的课',business_day:'2026-12-16',status_label:'已整理',origin:'import',labels,can_label:true},
                                  {id:'plain-demo',source:'app',mode:'long',title:'合成手机长录音',business_day:'2026-12-15',status_label:'已整理',origin:'haoduoyu',labels:[],can_label:true}],
                                labels:'ready',label_choices:['上课','会议'],import:true,transfers:{sending:1,sent:0,attention:0,percent:40}});
                              // 模拟网站交给 WebView2 的一次同源 blob 下载，实际拼接算法由网站仓库验收。
                              o.openRecording=async({id,download})=>{
                                if(id!=='plain-demo' || download!==true)return {opened:false};
                                calls.push(['download',id,navigator.userActivation?.isActive===true]);
                                const rate=8000, frames=4116*rate, header=new DataView(new ArrayBuffer(44));
                                header.setUint32(0,0x52494646); header.setUint32(4,36+frames,true);
                                header.setUint32(8,0x57415645); header.setUint32(12,0x666d7420);
                                header.setUint32(16,16,true); header.setUint16(20,1,true); header.setUint16(22,1,true);
                                header.setUint32(24,rate,true); header.setUint32(28,rate,true);
                                header.setUint16(32,1,true); header.setUint16(34,8,true);
                                header.setUint32(36,0x64617461); header.setUint32(40,frames,true);
                                const parts=[header];
                                for(let n=0;n<14;n++){
                                  const pcm=new Uint8Array((n===13?216:300)*rate);
                                  for(let i=0;i<pcm.length;i++)pcm[i]=128+(n+1)*(8-Math.abs(16-i%32));
                                  parts.push(pcm);
                                }
                                const a=document.createElement('a');
                                a.href=URL.createObjectURL(new Blob(parts,{type:'audio/wav'}));
                                a.download='合成手机长录音 2026-12-15.wav';
                                document.body.append(a);a.click();a.remove();
                                setTimeout(()=>URL.revokeObjectURL(a.href),60000);
                                return {opened:true};
                              };
                              o.openRecordingTools=async(input={})=>{
                                calls.push(['tools',input.transfers===true,input.pick===true,navigator.userActivation?.isActive===true]);
                                return {opened:true,transfers:true,picker:false};
                              };
                              // 第一次问：还在传，55%；之后：传完 1 个，另有 1 个要处理（不点掉就会一直问）。
                              o.recordingTransfers=()=>{calls.push(['transfers']);
                                return calls.filter(call=>call[0]==='transfers').length===1?{sending:1,sent:0,attention:0,percent:55}:{sending:0,sent:1,attention:1,percent:100};};
                              o.recordingLabels=async input=>{
                                calls.push(['labels',input.id,input.add,input.remove]);
                                if(input.add==='合成存不上')throw new Error('synthetic');
                                labels=[...labels.filter(name=>name!==input.remove),input.add].filter(Boolean);
                                return {id:input.id,labels,choices:['上课','会议','合成新标签']};
                              };
                            }
                            return freeze.call(this,o);
                          };
                        }
                        """);
                    const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Instance;
                    object? Host(string field)=>typeof(OriginalUiWindow).GetField(field,hidden)!.GetValue(owner);
                    owner.Core.Reload();
                    for(int i=0;;i++){
                        // 换页的那一下脚本可能跑不了，接着等就行。
                        try{if(await owner.Core.ExecuteScriptAsync("window.__siteBridge===true && typeof window.haoduoyuDesktop?.recordingLabels==='function'")=="true")break;}
                        catch(Exception) when(i<600){}
                        if(i>=600)throw new IOException("重新载入后的网站没有垫上新版接口");
                        await Task.Delay(100);
                    }
                    // 重新载入后宿主要重新核对一遍是谁，录音库才又能打开。
                    await Wait(()=>Host("websiteReady") is true && Host("recordingLibrary")!=null && owner.Caption.Widget.IsEnabled,90,"网站重新载入后录音库没有就绪");
                    CoreWebView2? SitePage()=>Children<WebView2>(owner).FirstOrDefault(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true)?.CoreWebView2;
                    async Task<string> SiteCalls()=>await owner.Core.ExecuteScriptAsync("JSON.stringify(window.__siteCalls||null)");
                    async Task Reach(CoreWebView2 core,string js,string what,int seconds=30){
                        for(int i=0;i<seconds*10;i++){if(await core.ExecuteScriptAsync("(()=>{const q=s=>document.querySelector(s);return "+js+"})()")=="true")return;await Task.Delay(100);}
                        throw new IOException(what+" · "+await core.ExecuteScriptAsync("JSON.stringify(['#notice','#labels','#transferBadge','#catalogNotice'].map(s=>document.querySelector(s)?.textContent))")+" · "+await SiteCalls());
                    }
                    async Task<CoreWebView2> OpenLibrary(){
                        typeof(OriginalUiWindow).GetMethod("ShowRecordings",hidden)!.Invoke(owner,new object?[]{null});
                        await Wait(()=>SitePage()!=null,30,"录音页没有打开");
                        var core=SitePage()!;
                        await Reach(core,"!q('#import').hidden && !q('#transfers').hidden && q('#transferBadge').textContent==='40%' && !!q('[data-recording-id=\"site:import-demo\"]')","宿主没有把新版网站的回执转给录音页");
                        return core;
                    }
                    var sitePage=await OpenLibrary();
                    await sitePage.ExecuteScriptAsync("document.querySelector('[data-recording-id=\"site:import-demo\"]').click()");
                    await Reach(sitePage,"q('#status').textContent==='导入 · 已整理' && !!q('#labelEdit')","导入的录音上没有标签入口");
                    await sitePage.ExecuteScriptAsync("document.querySelector('#labelEdit').click()");
                    await Reach(sitePage,"!!q('#labelNew') && !q('#labelNew').disabled","标签编辑没有打开");
                    // 输入到一半（光标停在中间），这时录音页隔几秒让宿主问一次网站的导入进度：数字照常变（40% → 55% → 红色的 1），
                    // 输入框还是原来那个，草稿、光标、焦点都不动。输入法能在这台机器上起来的话，连「还没选定的字」一起验。
                    await sitePage.ExecuteScriptAsync("(()=>{const box=window.kept=document.querySelector('#labelNew');window.ime=[0,0];box.addEventListener('compositionstart',()=>window.ime[0]++);box.addEventListener('compositionend',()=>window.ime[1]++);box.focus();box.value='合成存不上';box.setSelectionRange(2,2);})()");
                    string composing="\"skipped\"";
                    try{
                        await sitePage.CallDevToolsProtocolMethodAsync("Input.imeSetComposition",JsonSerializer.Serialize(new {text="ni",selectionStart=2,selectionEnd=2}));
                        composing=await sitePage.ExecuteScriptAsync("window.ime[0]===1 && window.ime[1]===0 && document.querySelector('#labelNew').value==='合成ni存不上'?'composing':'not-started:'+JSON.stringify([window.ime,document.querySelector('#labelNew').value])");
                    }catch(Exception ex){composing=JsonSerializer.Serialize("unavailable:"+ex.GetType().Name);}
                    bool ime=composing=="\"composing\"";
                    Console.WriteLine("Label typing with IME composition on this runner: "+composing);
                    if(!ime)await sitePage.ExecuteScriptAsync("(()=>{const box=document.querySelector('#labelNew');box.value='合成存不上';box.focus();box.setSelectionRange(2,2);})()");
                    string typing="window.kept===q('#labelNew') && document.activeElement===q('#labelNew') && !q('#labelNew').disabled && q('#labelNew').value==='"+(ime?"合成ni存不上":"合成存不上")+
                        "' && q('#labelNew').selectionStart==="+(ime?4:2)+(ime?" && window.ime[0]===1 && window.ime[1]===0":"");
                    await Reach(sitePage,"q('#transferBadge').textContent==='55%'","导入进度没有跟着网站更新（第一次）");
                    await Reach(sitePage,typing,"第一次进度刷新打断了正在输入的标签",2);
                    await Reach(sitePage,"q('#transferBadge').textContent==='1' && q('#transferBadge').classList.contains('bad')","导入进度没有跟着网站更新（需处理）");
                    await Reach(sitePage,typing,"第二次进度刷新（需处理）打断了正在输入的标签",2);
                    await PageShot(sitePage,"193-host-typing");
                    if(ime){
                        // 选好字：只结束这一次组字。
                        await sitePage.CallDevToolsProtocolMethodAsync("Input.insertText",JsonSerializer.Serialize(new {text="暂"}));
                        await Reach(sitePage,"window.kept===q('#labelNew') && q('#labelNew').value==='合成暂存不上' && window.ime[1]===1","选字以后输入框里的字不对",5);
                        await sitePage.ExecuteScriptAsync("document.querySelector('#labelNew').value='合成存不上'");
                    }
                    // 网站说没存上：提示一句，显示的标签不变，草稿原样留在框里，能直接再试。
                    await sitePage.ExecuteScriptAsync("document.querySelector('#labelAdd').click()");
                    await Reach(sitePage,"q('#notice').textContent.includes('标签没存上') && window.kept===q('#labelNew') && !q('#labelNew').disabled && q('#labelNew').value==='合成存不上' && [...q('#labels').querySelectorAll('[aria-pressed=true]')].map(n=>n.textContent).join('|')==='上课'","标签存不上时没有提示、草稿丢了，或显示被改了");
                    // 换一个能存上的：录音页 → 宿主 → 网站的保存，网站回了才改显示，输入框这时才清空。
                    await sitePage.ExecuteScriptAsync("document.querySelector('#labelNew').value='合成新标签';document.querySelector('#labelAdd').click()");
                    await Reach(sitePage,"[...q('#labels').querySelectorAll('[aria-pressed=true]')].map(n=>n.textContent).join('|')==='上课|合成新标签' && window.kept===q('#labelNew') && !q('#labelNew').disabled && q('#labelNew').value==='' && q('#notice').textContent===''","标签没有经宿主存到网站");
                    await PageShot(sitePage,"193-host-labels");
                    await Reach(sitePage,"q('#transferBadge').textContent==='1' && q('#transferBadge').classList.contains('bad')","存完标签后导入进度不见了");
                    await PageShot(sitePage,"193-host-transfers");
                    // 「导入进度」：只打开网站的进度窗口，不选文件。
                    await sitePage.ExecuteScriptAsync("document.querySelector('#transfers').click()");
                    await Wait(()=>SitePage()==null,30,"点了导入进度，录音页没有让位给网站");
                    // 「导入录音」：带着「本人点的」这层许可去叫网站，网站才打得开选文件的窗口。
                    sitePage=await OpenLibrary();
                    await sitePage.ExecuteScriptAsync("document.querySelector('#import').click()");
                    await Wait(()=>SitePage()==null,30,"点了导入录音，录音页没有让位给网站");
                    sitePage=await OpenLibrary();
                    await sitePage.ExecuteScriptAsync("""document.querySelector('[data-recording-id="site:plain-demo"]').click()""");
                    await Reach(sitePage,"!q('#saveAudio').hidden && q('#title').textContent==='合成手机长录音'","手机原声没有下载入口");
                    var savedWave=Path.Combine(root,"joined.wav");
                    await OwnedRestoreDialogs.SaveRecordingBlob(owner,()=>sitePage.ExecuteScriptAsync("document.querySelector('#saveAudio').click()"),savedWave);
                    await Wait(()=>SitePage()==null && File.Exists(savedWave) && new FileInfo(savedWave).Length==44+4116*8000,30,"下载的 WAV 长度不符");
                    HistoryFixture.CheckLongDownload(savedWave);
                    var rawCalls=await SiteCalls();
                    var siteCalls=JsonSerializer.Deserialize<JsonElement[][]>(rawCalls.StartsWith('"')?JsonSerializer.Deserialize<string>(rawCalls)!:"[]")!;
                    string Shape(JsonElement[] call)=>string.Join(",",call.Select(part=>part.ToString()));
                    var seen=siteCalls.Select(Shape).ToArray();
                    Console.WriteLine("Site bridge calls: "+string.Join(" | ",seen));
                    if(seen.Count(call=>call.StartsWith("download,"))!=1 || !seen.Contains("download,plain-demo,True") ||
                        !seen.Contains("labels,import-demo,合成新标签,") || !seen.Contains("labels,import-demo,合成存不上,") || !seen.Contains("transfers") ||
                        !seen.Any(call=>call.StartsWith("tools,True,False,")) || !seen.Contains("tools,True,True,True") || seen.Count(call=>call.StartsWith("tools,"))!=2)
                        throw new IOException("Unexpected site bridge calls: "+string.Join(" | ",seen));
                    // 真正的 Windows 安装版、系统另存为对话框和 WebView2，声音及网站响应均为合成数据。
                    var archive=new HistoryFixture();
                    model.History=archive;
                    async Task<CoreWebView2> HistoryPage(){
                        await owner.Core.ExecuteScriptAsync("document.querySelector('[data-desktop-recordings]').click()");
                        await Wait(()=>SitePage()!=null,30,"侧栏未打开录音库");
                        var page=SitePage()!;
                        var expectedTitle=archive.Legacy?"合成音轨 · 植物观察":"春季植物的叶片观察20180304";
                        await Reach(page,$"!q('#import').hidden && [...document.querySelectorAll('#list strong')].some(s=>s.textContent==='{expectedTitle}')","未显示融入长录音的历史录音和导入");
                        if(!archive.Legacy){
                            if(archive.DetailReads!=0 || !archive.Starts.IsEmpty)throw new IOException("打开列表预读了正文或原声");
                            await PageShot(page,"history-index-only");
                            await page.ExecuteScriptAsync("[...document.querySelectorAll('#list button')].find(b=>b.textContent.includes('春季植物的叶片观察20180304')).click()");
                            await Reach(page,"!q('#historyText').hidden && q('#historyOriginal').textContent.includes('合成音轨 · 植物观察') && q('#historySummary').textContent==='合成观察总结' && q('#historyTranscript').textContent.endsWith('合成转写末行')","单击后未显示原题或完整文字");
                            if(archive.DetailReads!=1)throw new IOException("单击未精确读取一条");
                        }else{
                            await page.ExecuteScriptAsync("[...document.querySelectorAll('#list button')].find(b=>b.textContent.includes('合成音轨 · 植物观察')).click()");
                        }
                        await Reach(page,"[...document.querySelectorAll('#list h3')].some(h=>h.textContent.startsWith('2018年3月')) && !q('#player').hidden && !q('#historySave').hidden && q('.tabs').hidden && q('#delete').hidden && q('#retry').hidden","历史录音详情不完整");
                        return page;
                    }
                    sitePage=await HistoryPage();
                    var historyControl=Children<WebView2>(owner).Single(b=>b.CoreWebView2==sitePage);
                    double initialZoom=historyControl.ZoomFactor;
                    foreach(int scale in new[]{100,125,150}){
                        historyControl.ZoomFactor=scale/100d;
                        await Task.Delay(300);
                        await Reach(sitePage,"q('section.card').scrollHeight>q('section.card').clientHeight && q('section.card').scrollWidth<=q('section.card').clientWidth+1 && q('#historyTranscript').textContent.length==="+HistoryFixture.Transcript.Length,"长文截断、横向溢出或不可滚动");
                        await PageShot(sitePage,"history-reading-zoom-"+scale);
                    }
                    historyControl.ZoomFactor=initialZoom;
                    await Task.Delay(300);
                    await Press(owner,"#historyJump",sitePage);
                    await Reach(sitePage,"q('section.card').scrollTop>0 && q('#historyFullHeading').getBoundingClientRect().top<innerHeight","全文按钮没有滚到正文");
                    await sitePage.ExecuteScriptAsync("document.querySelector('#historyTop').scrollIntoView()");
                    await PageShot(sitePage,"history-reading-end");
                    await Press(owner,"#historyTop",sitePage);
                    await Press(owner,"#backToList",sitePage);
                    await Press(owner,"#list button:last-of-type",sitePage);
                    await Reach(sitePage,"q('#historyTranscript').textContent==='' && q('#historySummary').textContent==='' && q('#player').hidden && q('#historySave').hidden","换到缺件仍显示上一条的文字或原声");
                    if(archive.DetailReads!=1)throw new IOException("缺件也请求了详情");
                    archive.FailDetail=true;
                    await sitePage.ExecuteScriptAsync("[...document.querySelectorAll('#list button')].find(b=>b.textContent.includes('春季植物的叶片观察20180304')).click()");
                    await Reach(sitePage,"!q('#historyRetry').hidden && !q('#player').hidden && !q('#historySave').hidden","文字失败后原声或重试不可用");
                    await PageShot(sitePage,"history-reading-retry");
                    archive.FailDetail=false;
                    await Press(owner,"#historyRetry",sitePage);
                    await Reach(sitePage,"!q('#historyText').hidden && q('#historyRetry').hidden","单条重试未恢复");
                    if(archive.DetailReads!=3)throw new IOException("正文读取次数异常");
                    await Reach(sitePage,"q('#player').preload==='none' && !Number.isFinite(q('#player').duration) && q('#meta').textContent.includes('0:10')","回听前应只显示目录时长");
                    if(!archive.Starts.IsEmpty)throw new IOException("打开了列表就读取了原声");
                    await sitePage.CallDevToolsProtocolMethodAsync("Runtime.evaluate",JsonSerializer.Serialize(new {
                        expression="document.querySelector('#player').play()",userGesture=true,awaitPromise=true})).WaitAsync(TimeSpan.FromSeconds(20));
                    await Reach(sitePage,"Math.abs(q('#player').duration-10)<.02 && q('#player').currentTime>3.25","未加载真实时长或播放未越过第一段");
                    if(!archive.Starts.Any(start=>start>=512*1024))throw new IOException("未取第二段历史原声");
                    await sitePage.ExecuteScriptAsync("document.querySelector('#player').pause();document.querySelector('#player').currentTime=8.6");
                    await Reach(sitePage,"!q('#player').seeking && Math.abs(q('#player').currentTime-8.6)<.1","历史原声未跨段快进");
                    await PageShot(sitePage,"history-playback");
                    await sitePage.ExecuteScriptAsync("document.querySelector('#player').currentTime=.4");
                    await Reach(sitePage,"!q('#player').seeking && Math.abs(q('#player').currentTime-.4)<.1","历史原声未跨段回拖");
                    archive.Legacy=true;
                    await sitePage.ExecuteScriptAsync("[...document.querySelectorAll('#rail .years button')].find(b=>b.textContent.includes('日期待核')).click()");
                    await Reach(sitePage,"q('#list h3')?.textContent.startsWith('日期待核') && q('#status').textContent.includes('未取得原声') && q('#player').hidden && q('#historySave').hidden && q('#list button:only-of-type')!==null","日期待核或缺件处理不正确");
                    await PageShot(sitePage,"history-pending");
                    await sitePage.ExecuteScriptAsync("document.querySelector('#rail .archive .link').click()");
                    await Reach(sitePage,"[...document.querySelectorAll('#list button')].some(b=>b.textContent.includes('合成音轨 · 植物观察'))","清空筛选后没有原件");
                    await sitePage.ExecuteScriptAsync("[...document.querySelectorAll('#list button')].find(b=>b.textContent.includes('合成音轨 · 植物观察')).click()");
                    await Reach(sitePage,"!q('#historySave').hidden && !q('#detail').hidden","清空筛选后原件详情未打开");
                    // overwrite 有值时，系统必须先弹出写明这个文件的确认窗。截下整屏，再点「是」或「否」。
                    Task SaveAs(string? savePath,bool? overwrite=null)=>OwnedRestoreDialogs.SaveHistory(owner,
                        ()=>sitePage.ExecuteScriptAsync("document.querySelector('#historySave').click()"),savePath,overwrite,()=>{
                            var area=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                            using var screen=new System.Drawing.Bitmap(area.Width,area.Height);
                            using(var g=System.Drawing.Graphics.FromImage(screen))g.CopyFromScreen(area.Location,System.Drawing.Point.Empty,area.Size);
                            screen.Save(Path.Combine(evidence,overwrite==true?"history-overwrite-confirm-yes.png":"history-overwrite-confirm-no.png"));
                        });
                    object? InvokeHost(string method)=>typeof(OriginalUiWindow).GetMethod(method,hidden)!.Invoke(owner,null);
                    bool CanFollow()=>(bool)InvokeHost("CanFollowWebsite")!;
                    async Task LeaveAndCheckIdle(string outcome){
                        await sitePage.ExecuteScriptAsync("document.querySelector('#back').click()");
                        await Wait(()=>SitePage()==null && CanFollow(),15,outcome+"后保留的下载提示阻止了自动更新");
                    }
                    const string result="q('#historyDownloads').textContent.includes('合成音轨 · 植物观察') && q('#historyDownloads').textContent.includes";
                    await SaveAs(null);
                    await Reach(sitePage,result+"('已取消下载')","关闭另存为后未提示取消");
                    var destination=Path.Combine(root,"history-original.wav");
                    archive.Starts.Clear();
                    archive.Hold=new(TaskCreationOptions.RunContinuationsAsynchronously);
                    await SaveAs(destination);
                    await Wait(()=>archive.Starts.Count>=2,15,"等待第二段时应能取消");
                    await Reach(sitePage,"q('#historyDownloads button')?.textContent==='取消下载'","未显示取消下载");
                    await sitePage.ExecuteScriptAsync("document.querySelector('#historyDownloads button').click()");
                    await Reach(sitePage,result+"('已取消下载') && !q('#historySave').disabled","下载途中取消没有提示");
                    if(File.Exists(destination) || Directory.EnumerateFiles(root,"*.part").Any())throw new IOException("取消后留下了残件");
                    await LeaveAndCheckIdle("取消");
                    sitePage=await HistoryPage();
                    archive.Starts.Clear();
                    archive.Fail=true;
                    await SaveAs(destination);
                    await Wait(()=>archive.Starts.Count>=2,15,"未分段下载");
                    await sitePage.ExecuteScriptAsync("document.querySelector('#list button:last-of-type').click()");
                    archive.Hold!.SetResult();
                    await Reach(sitePage,result+"('下载失败') && q('#title').textContent.includes('未找到原声')","切换条目后没有按原题提示下载失败");
                    await PageShot(sitePage,"history-save-failed");
                    if(File.Exists(destination) || Directory.EnumerateFiles(root,"*.part").Any())throw new IOException("失败后留下了残件");
                    await LeaveAndCheckIdle("失败");
                    sitePage=await HistoryPage();
                    archive.Starts.Clear();
                    archive.Fail=false;
                    const string oldContent="合成旧文件，确认覆盖后要等全部分段写完才替换";
                    File.WriteAllText(destination,oldContent);
                    var oldWritten=File.GetLastWriteTimeUtc(destination);
                    // 同名文件已存在，在确认窗里选「否」：原文件一个字节都不动，也不去取原声。
                    await SaveAs(destination,overwrite:false);
                    await Reach(sitePage,result+"('已取消下载') && !q('#historySave').disabled","不覆盖同名文件后没有提示取消");
                    if(File.ReadAllText(destination)!=oldContent || File.GetLastWriteTimeUtc(destination)!=oldWritten ||
                        !archive.Starts.IsEmpty || Directory.EnumerateFiles(root,"*.part").Any())
                        throw new IOException("选了不覆盖，原文件却被动过或仍去下载");
                    await PageShot(sitePage,"history-overwrite-declined");
                    Console.WriteLine("History overwrite declined: Windows asked, original file and timestamp unchanged, no audio requested");
                    archive.Hold=new(TaskCreationOptions.RunContinuationsAsynchronously);
                    await SaveAs(destination,overwrite:true);
                    await Wait(()=>archive.Starts.Count>=2,15,"另存为未实际下载");
                    if(File.ReadAllText(destination)!=oldContent)throw new IOException("尚未下完就覆盖了原文件");
                    await sitePage.ExecuteScriptAsync("document.querySelector('#back').click()");
                    await Wait(()=>SitePage()==null,30,"下载时无法返回");
                    // 切到别的工作台页面并最小化。给自动更新一个合成目标，调用实际换页入口。
                    await owner.Core.ExecuteScriptAsync("document.querySelector('#site-nav [data-nav=todos]').click()");
                    await Until("!!document.querySelector('#site-nav .nav-item.active[data-nav=todos]')");
                    await owner.Core.ExecuteScriptAsync("document.querySelector('#site-nav [data-nav=settings]').click()");
                    await Until("!!document.querySelector('[data-action=settings-tab][data-tab=todo]')");
                    if(CanFollow())throw new IOException("切页后仍在下载却允许自动更新");
                    var targetField=typeof(OriginalUiWindow).GetField("followTarget",hidden)!;
                    var previousTarget=targetField.GetValue(owner);
                    string update=new('f',64);
                    var generation=Host("websiteGeneration");
                    var state=owner.WindowState;
                    try{
                        owner.WindowState=WindowState.Minimized;
                        targetField.SetValue(owner,update);
                        await (Task)InvokeHost("TryFollowWebsiteAsync")!;
                        if(InvokeHost("WebsiteOutOfSight") is not true || CanFollow() ||
                            !Equals(Host("websiteGeneration"),generation) || !Equals(Host("followTarget"),update))
                            throw new IOException("最小化时自动更新没有等待下载完成");
                    }finally{
                        targetField.SetValue(owner,previousTarget);
                        owner.WindowState=state;
                        owner.Activate();
                    }
                    archive.Hold!.SetResult();
                    await Wait(CanFollow,15,"下载成功后没有恢复自动更新");
                    if(!File.ReadAllBytes(destination).SequenceEqual(archive.Audio) || archive.Starts.Count<4)
                        throw new IOException("下载原件与合成原件不一致");
                    Console.WriteLine("History overwrite accepted: old file kept until every part arrived, then replaced byte for byte");
                    sitePage=await HistoryPage();
                    await Reach(sitePage,result+"('已下载原件')","重新打开未显示原下载结果");
                    await PageShot(sitePage,"history-saved");
                    await sitePage.ExecuteScriptAsync("document.querySelector('#historyDownloads button').click();document.querySelector('[data-filter=long]').click();document.querySelector('[data-recording-id=\"site:import-demo\"]').click()");
                    await Reach(sitePage,"!!q('#labelEdit') && q('#labels').textContent.includes('合成新标签') && !q('#transfers').hidden && q('#historyDownloads').hidden","返回长录音后标签和导入失效");
                    await PageShot(sitePage,"history-return-long");
                    await sitePage.ExecuteScriptAsync("document.querySelector('[data-filter=diary]').click()");
                    await PageShot(sitePage,"history-return-diary");
                    await sitePage.ExecuteScriptAsync("document.querySelector('#back').click()");
                    await Wait(()=>SitePage()==null,30,"历史录音走查结束后录音库没有关闭");
                    // 分别进入注销和退出的原生清理路径，两个用例都在写入第一段后停住传输。
                    async Task HoldDownload(){
                        sitePage=await HistoryPage();
                        await Reach(sitePage,"q('#historyDownloads').hidden","重新登录后仍显示先前的下载");
                        archive.Starts.Clear();
                        archive.Hold=new(TaskCreationOptions.RunContinuationsAsynchronously);
                        await SaveAs(destination);
                        await Wait(()=>archive.Starts.Count>=2 && Directory.EnumerateFiles(root,"*.part").Any(),15,"未开始分段保存");
                    }
                    bool Cleaned()=>Host("historyDownloads") is System.Collections.IDictionary {Count:0} &&
                        !File.Exists(destination) && !Directory.EnumerateFiles(root,"*.part").Any();
                    File.Delete(destination);
                    await HoldDownload();
                    InvokeHost("LockNativeLogin");
                    await Wait(()=>SitePage()==null && Cleaned(),15,"注销后没有清理下载");
                    owner.Core.Reload();
                    await Wait(()=>Host("websiteReady") is true && Host("recordingLibrary")!=null && owner.Caption.Widget.IsEnabled,90,"合成账号重新登录失败");
                    await HoldDownload();
                    await (Task)InvokeHost("AuthorizeWindowClose")!;
                    if(!Cleaned() || Host("closeAuthorized") is not true)throw new IOException("应用退出时未等下载清理完");
                    code=0;return;
                }
                if(local==null)throw new IOException("Missing migration fixture");
                await owner.Core.ExecuteScriptAsync("document.querySelector('[data-nav=settings]').click()");
                await Until("!!document.querySelector('[data-action=settings-tab][data-tab=ai]')");
                await owner.Core.ExecuteScriptAsync("document.querySelector('[data-action=settings-tab][data-tab=ai]').click()");
                await Until("!!document.querySelector('#desktop-import-keys')?.offsetWidth");
                await owner.Core.ExecuteScriptAsync("document.querySelector('#desktop-ai-settings').scrollIntoView({block:'center'})");
                async Task PageShot(CoreWebView2 core,string name){
                    await Task.Delay(200);
                    using var f=File.Create(Path.Combine(evidence,name+".png"));
                    await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,f);
                }
                await PageShot(owner.Core,"01-待搬迁");
                var xy=JsonSerializer.Deserialize<double[]>(await owner.Core.ExecuteScriptAsync("(()=>{let r=document.querySelector('#desktop-import-keys').getBoundingClientRect();return [r.x+r.width/2,r.y+r.height/2]})()"))!;
                foreach(var type in new[]{"mousePressed","mouseReleased"})
                    await owner.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",JsonSerializer.Serialize(new{type,x=xy[0],y=xy[1],button="left",clickCount=1}));
                await Until("document.querySelector('#desktop-migration-notice').textContent.includes('已删除') && !document.querySelector('#desktop-import-keys').offsetWidth");
                if(keys.Secret(local.Id)!="" || keys.List().Keys.Count!=0)throw new IOException("Local copy still present");
                await PageShot(owner.Core,"02-已搬迁");
                await Sidebar(owner);
                await CheckFirstSecond(owner,recorder,"after migration");
                await PageShot(owner.Core,"03-recording");
                model.Hold=new(TaskCreationOptions.RunContinuationsAsynchronously);
                await Sidebar(owner);
                await SaveDefault();
                await Wait(()=>model.Processing);
                typeof(OriginalUiWindow).GetMethod("ShowRecordings",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(owner,[null]);
                await Wait(()=>Children<WebView2>(owner).Any(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true));
                var reader=Children<WebView2>(owner).Single(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true).CoreWebView2;
                async Task StatusShots(string status,string label){
                    for(int n=0;;n++){
                        if(await reader.ExecuteScriptAsync("document.getElementById('status')?.textContent==="+JsonSerializer.Serialize(status))=="true")break;
                        if(n==100)throw new IOException("Recording reader did not reach "+status);
                        await Task.Delay(100);
                    }
                    foreach(var mode in new[]{"light","dark"}){
                        await reader.ExecuteScriptAsync("document.documentElement.style.colorScheme='"+mode+"'");
                        await Task.Delay(150);
                        using var file=File.Create(Path.Combine(evidence,label+"-"+mode+".png"));
                        await reader.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
                    }
                }
                try{await StatusShots("转写中","02-transcribing");}finally{model.Hold.TrySetResult();}
                try{await Wait(()=>library.List().Any(r=>r.Status.Contains("已改用 Gemini")),30);}
                catch(IOException){
                    // 等不到「整理好了」时把每条录音的真实状态和 job.json 写进错误，方便看卡在哪一步。
                    var detail=string.Join("\n",Directory.EnumerateDirectories(recorder.Store).Where(d=>File.Exists(Path.Combine(d,"job.json")))
                        .Select(d=>Path.GetFileName(d)+": "+File.ReadAllText(Path.Combine(d,"job.json"))));
                    throw new IOException("First recording did not finish. statuses: "+string.Join(" | ",library.List().Select(r=>r.Status))+"\n"+detail);
                }
                await StatusShots("整理好了 · 已改用 Gemini","05-整理好了");
                await reader.ExecuteScriptAsync("document.getElementById('back').click()");
                Shot(owner,evidence,"04-finished");
                var archived=library.Read(library.List().First(r=>r.Status.Contains("已改用 Gemini")).Id);
                if(Directory.GetFiles(RecordingFolder.DirectoryFor(archived.SyncRoot,archived)).Length!=4)
                    throw new IOException("Missing archived files");
                async Task Explorer(string folder,string name){
                    using var explorer=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe"){ArgumentList={folder}});
                    // Explorer starts asynchronously. Wait for its visible file rows before capturing the screen.
                    var stems=new[]{"音频","本条说明","语音转文字","AI整理"};
                    var leaf=Path.GetFileName(folder);
                    for(int i=0;;i++){
                        var visible=await Task.Run(()=>{
                            var explorerWindows=AutomationElement.RootElement.FindAll(TreeScope.Children,
                                new PropertyCondition(AutomationElement.ClassNameProperty,"CabinetWClass"));
                            foreach(AutomationElement window in explorerWindows){
                                if(!window.Current.Name.Contains(leaf))continue;
                                var names=window.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem))
                                    .Cast<AutomationElement>().Select(e=>e.Current.Name).ToArray();
                                if(stems.All(stem=>names.Any(n=>n==stem || n.StartsWith(stem+"."))))return true;
                            }
                            return false;
                        });
                        if(visible)break;
                        if(i==80)throw new IOException("Explorer did not display all four archived files");
                        await Task.Delay(250);
                    }
                    await Task.Delay(500);
                    var bounds=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                    using var image=new System.Drawing.Bitmap(bounds.Width,bounds.Height);
                    using(var g=System.Drawing.Graphics.FromImage(image))g.CopyFromScreen(bounds.Location,System.Drawing.Point.Empty,bounds.Size);
                    image.Save(Path.Combine(evidence,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
                }
                await Explorer(RecordingFolder.DirectoryFor(archived.SyncRoot,archived),"06-同步文件夹");
                owner.Activate();
                await owner.Dispatcher.InvokeAsync(owner.UpdateLayout,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                model.Offline=true;
                await Sidebar(owner);
                await CheckFirstSecond(owner,recorder,"offline after Explorer");
                await Sidebar(owner);
                await SaveDefault();
                await Wait(()=>library.List().Any(r=>r.HasAudio && r.Status.Contains("等待网络恢复")));
                var pending=library.List().First(r=>r.Status.Contains("等待网络恢复"));
                typeof(OriginalUiWindow).GetMethod("ShowRecordings",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(owner,[pending.Id]);
                await Wait(()=>Children<WebView2>(owner).Any(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true));
                reader=Children<WebView2>(owner).Single(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true).CoreWebView2;
                await StatusShots(pending.Status,"07-断网待处理");
                model.Offline=false;
                var previousDiary=await ModeWalkthrough(owner,recorder,library,model,evidence,Explorer);
                if(!workspace.EndsWith("preview-recording-walkthrough"))
                    await RealMicrophone.CheckModeSwitch(owner,recorder,previousDiary,evidence);
                await Background.Check(owner,recorder,library,evidence);
                microphone=true;
                await RealMicrophone.Run(owner,recorder,evidence);
                await recorder.Shutdown();code=0;
            }catch(Exception e){Console.Error.WriteLine(e);File.WriteAllText(Path.Combine(evidence,"error.txt"),e.ToString());}
            finally{app.Shutdown(code);}
        };
        owner.Show();app.Run();return code;
    }
    /// <summary>
    /// 从侧栏或快捷键开录，停录后归类为随手记、日记（前一天）、长录音（起名字）。
    /// 再删掉一条已经报给网站录音库的，关掉录音库录一段，最后让一条失败后重试。网站录音库是进程内的合成接口。
    /// </summary>
    static async Task<string> ModeWalkthrough(OriginalUiWindow owner,WidgetRecorder recorder,RecordingLibrary library,Model model,
        string evidence,Func<string,string,Task> explorer)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var today=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        string Day(DateTimeOffset d)=>$"{d.Month}月{d.Day}日";
        CoreWebView2? Reader()=>Children<WebView2>(owner)
            .FirstOrDefault(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true)?.CoreWebView2;
        async Task Until(CoreWebView2 core,string js,int seconds=20){
            for(int i=0;i<seconds*10;i++){if(await core.ExecuteScriptAsync(js)=="true")return;await Task.Delay(100);}
            throw new IOException("Recording page did not reach: "+js+" · status: "+await core.ExecuteScriptAsync("document.getElementById('status')?.textContent"));
        }
        async Task<CoreWebView2> Open(string? id){
            typeof(OriginalUiWindow).GetMethod("ShowRecordings",flags)!.Invoke(owner,[id]);
            await Wait(()=>Reader()!=null,20,"Recording page did not open");
            var core=Reader()!;
            await Until(core,"document.readyState==='complete' && (document.querySelectorAll('#list button').length>0 || !document.getElementById('empty').hidden)");
            return core;
        }
        async Task Shot(CoreWebView2 core,string name,bool dark=false){
            foreach(var scheme in dark?new[]{"light","dark"}:new[]{"light"}){
                // 深色截图去掉网站浅色皮肤传进来的颜色，用页面自己的深色配色。
                await core.ExecuteScriptAsync(scheme=="dark"
                    ?"(()=>{const s=document.documentElement.style;window.__light=s.cssText;for(const p of [...s])if(p.startsWith('--'))s.removeProperty(p);s.colorScheme='dark';return true})()"
                    :"(()=>{const s=document.documentElement.style;if(window.__light!==undefined){s.cssText=window.__light;delete window.__light}s.colorScheme='light';return true})()");
                await Task.Delay(200);
                using var file=File.Create(Path.Combine(evidence,name+"-"+scheme+".png"));
                await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
            }
            await core.ExecuteScriptAsync("(()=>{const s=document.documentElement.style;if(window.__light!==undefined){s.cssText=window.__light;delete window.__light}s.colorScheme='light';return true})()");
        }
        async Task<JsonElement> Evaluate(string expression){
            var result=await owner.Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",JsonSerializer.Serialize(new {expression,awaitPromise=true,returnByValue=true}));
            using var doc=JsonDocument.Parse(result);
            return doc.RootElement.GetProperty("result").GetProperty("value").Clone();
        }
        string[] Jobs()=>Directory.EnumerateDirectories(recorder.Store).Select(d=>Path.GetFileName(d)!).Where(n=>Guid.TryParseExact(n,"N",out _)).ToArray();
        RecordingJob? Read(string id){try{return library.Read(id);}catch(Exception e) when(e is IOException or JsonException or RecordingIssue){return null;}}
        JsonObject? Report(string id){var uuid=Guid.ParseExact(id,"N").ToString("D");lock(model.Reports)return model.Reports.LastOrDefault(r=>r["id"]!.GetValue<string>()==uuid);}
        JsonElement Manifest(RecordingJob job){
            var text=File.ReadAllText(Path.Combine(RecordingFolder.DirectoryFor(job.SyncRoot,job),RecordingFiles.Info));
            return JsonDocument.Parse(text.Split("```json\n")[1].Split("\n```")[0]).RootElement.Clone();
        }
        async Task<string> Record(string mode,string? panelShot,string? recordingShot=null,bool yesterday=false,string title=""){
            var core=await Open(null);
            var before=Jobs();
            if(mode=="diary")RecordHotKey(owner);else await Sidebar(owner);
            await CheckFirstSecond(owner,recorder,"classification "+mode,20);
            if(recordingShot!=null)await Shot(owner.Core,recordingShot);
            if(mode=="diary")await Sidebar(owner);else RecordHotKey(owner);
            await Until(core,"document.getElementById('modes').open");
            var saved=Jobs().Except(before).Single();
            if(Read(saved)?.Phase!="unclassified" || Report(saved)!=null)throw new IOException("Recording processed before classification");
            await Until(core,"document.querySelectorAll('.mode-card').length===2 && !document.querySelector('[data-mode=note]')");
            if(mode=="note"){
                // Replay the legacy queue path without exposing a new note choice.
                await core.ExecuteScriptAsync("document.querySelector('#cancelModes').click()");
                await recorder.Classify(saved,"note",false,"");
                return saved;
            }
            if(mode=="long"){
                await core.ExecuteScriptAsync("document.querySelector('#cancelModes').click();document.querySelector('#recovery:not([open]) summary')?.click();document.querySelector('#recovery [data-recording-id]').click()");
                await Until(core,"!document.querySelector('#classify').hidden && document.querySelector('audio').duration>0");
                await Shot(core,"待归类回听");
                await core.ExecuteScriptAsync("document.querySelector('#classify').click()");
                await Until(core,"document.getElementById('modes').open");
            }
            await core.ExecuteScriptAsync($"document.querySelector('.mode-card[data-mode={mode}]').click()");
            if(yesterday)await core.ExecuteScriptAsync("document.getElementById('dayYesterday').click()");
            if(title.Length>0)await core.ExecuteScriptAsync("(()=>{const i=document.getElementById('longTitle');i.value="+JsonSerializer.Serialize(title)+";i.dispatchEvent(new Event('input'));return true})()");
            await Until(core,$"document.querySelector('.mode-card[data-mode={mode}]').getAttribute('aria-checked')==='true'"+
                (yesterday?" && document.getElementById('dayYesterday').getAttribute('aria-pressed')==='true' && !document.getElementById('diaryExtra').hidden":"")+
                (title.Length>0?" && !document.getElementById('longExtra').hidden":""));
            if(panelShot!=null)await Shot(core,panelShot,dark:true);
            await core.ExecuteScriptAsync("document.getElementById('saveModes').click()");
            string id=saved;
            await Wait(()=>Read(id)?.Mode==mode,30,"Recording was not classified");
            var job=Read(id!)!;
            if(job.Mode!=mode || job.BusinessDay!=(yesterday?today.AddDays(-1):today).ToString("yyyy-MM-dd") || job.DayBasis!=(yesterday?"manual":"recording"))
                throw new IOException("Recording mode or business day not saved: "+mode);
            return id!;
        }
        async Task Finished(string id,bool note,bool reported){
            // 停止后立即同步；若刚好撞上每分钟的检查，最多等下一轮。
            for(int i=0;i<900;i++){
                if(Read(id) is {} j && j.Phase=="done" && (!note || j.NoteSaved) && (!reported || j.Library=="done"))return;
                await Task.Delay(100);
            }
            throw new IOException("Recording did not finish publishing: "+JsonSerializer.Serialize(Read(id)));
        }
        async Task<CoreWebView2> ShowDone(string id,string title,string shot,params string[] places){
            var core=await Open(id);
            var expected=string.Join(" && ",places.Select(p=>"document.getElementById('places').textContent.includes("+JsonSerializer.Serialize(p)+")"));
            await Until(core,"document.getElementById('title').textContent==="+JsonSerializer.Serialize(title)+
                " && document.getElementById('status').textContent.startsWith('整理好了')"+(expected.Length>0?" && "+expected:""));
            await Shot(core,shot,dark:true);
            return core;
        }

        // 旧安装包写入的无归属原音仍在磁盘，登录后不自动认领，也不能按已知编号打开。
        const string legacy="39200000000040008000000000000001";
        var opened=await Open(Jobs().Contains(legacy)?legacy:null);
        if(Jobs().Contains(legacy)){
            await Until(opened,"!document.querySelector('[data-recording-id=\""+legacy+"\"]') && !document.querySelector('audio').src.includes('"+legacy+"')");
            if(!library.List().Any(row=>row.Id==legacy && row.HasAudio))throw new IOException("Legacy original lost");
        }
        await Shot(opened,"20-升级后的录音页");

        // ① 随手记：存进今天的碎碎念，再报给网站录音库（带上碎碎念编号，网站就不会再记一遍）。
        model.Transcript="0:00 下午三点去楼下取快递，顺便买两瓶酱油。";
        model.Analysis="## 取快递和买酱油\n\n下午三点去楼下取快递，顺便买两瓶酱油。";
        var note=await Record("note",null);
        await Finished(note,note:true,reported:true);
        var noteJob=library.Read(note);
        var noteReport=Report(note) ?? throw new IOException("随手记 was not reported");
        if(noteReport["mode"]!.GetValue<string>()!="note" || noteReport["source"]!.GetValue<string>()!="desktop" ||
            noteReport["note_entry_id"]?.GetValue<string>()!=noteJob.NoteEntryId || noteReport["transcript"]!.GetValue<string>()!="下午三点去楼下取快递，顺便买两瓶酱油。" ||
            noteReport["drive_path"]!.GetValue<string>()!=$"好多鱼录音/01-语音速记/{noteJob.Started:yyyy-MM}/{noteJob.FolderName}" ||
            noteReport["business_day"]!.GetValue<string>()!=today.ToString("yyyy-MM-dd") || noteReport["day_basis"]!.GetValue<string>()!="recording" ||
            noteReport["duration_ms"]!.GetValue<long>() is <1000 or >600000 || !noteReport["organize_md"]!.GetValue<string>().Contains("取快递"))
            throw new IOException("Unexpected 随手记 report: "+noteReport.ToJsonString());
        var noteInfo=Manifest(noteJob);
        if(noteInfo.GetProperty("mode").GetString()!="note" || noteInfo.GetProperty("note_type").GetString()!="note_audio" ||
            noteInfo.GetProperty("classification").GetString()!="01-语音速记" || noteInfo.GetProperty("source").GetString()!="desktop")
            throw new IOException("Unexpected 随手记 description");
        await ShowDone(note,"取快递和买酱油","23-随手记-整理好了","已存进 "+Day(today)+" 的碎碎念","01-语音速记","网站和手机也能看到");
        var saved=await Evaluate("fetch('/api/v1/note-entries?category=life&date="+today.ToString("yyyy-MM-dd")+"',{cache:'no-store',headers:{'X-Note-Labels-Version':'3'}}).then(r=>r.json()).then(r=>r.data.entries.filter(e=>e.id==="+JsonSerializer.Serialize(noteJob.NoteEntryId)+").map(e=>e.text))");
        if(saved.GetArrayLength()!=1 || saved[0].GetString()!="下午三点去楼下取快递，顺便买两瓶酱油。")throw new IOException("随手记 is not in today's 碎碎念: "+saved);
        await Reader()!.ExecuteScriptAsync("document.getElementById('back').click()");
        await Wait(()=>Reader()==null,20,"Recording page did not close");
        await Evaluate("(()=>{const link=document.querySelector('[data-nav=notes][data-notes-category=life]')??document.querySelector('[data-nav=notes]');link.click();return true})()");
        for(int i=0;;i++){
            if((await Evaluate("(()=>{const list=document.querySelector('#notes-entry-list');return !!list && list.innerText.includes('顺便买两瓶酱油')})()")).GetBoolean())break;
            if(i>=100)throw new IOException("随手记 did not appear on the 碎碎念 page");
            await Task.Delay(100);
        }
        await Evaluate("(()=>{const row=[...document.querySelectorAll('#notes-entry-list article')].find(a=>a.innerText.includes('顺便买两瓶酱油'));row?.scrollIntoView({block:'center'});return true})()");
        await Task.Delay(300);
        using(var file=File.Create(Path.Combine(evidence,"24-碎碎念里看到这条.png")))
            await owner.Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);

        // ② 日记，算进昨天：本条说明写上模式和算进哪天，网站按 business_day 放进那天的日记。
        model.Transcript="0:00 今天把阳台那几盆绿萝换了大盆。\n\n0:01 下午有点累，晚上想早点睡。";
        model.Analysis="## 给绿萝换盆\n\n把阳台的绿萝换了大盆。\n\n下午有点累，想早点睡。";
        var diary=await Record("diary","25-选模式-日记-算进昨天",yesterday:true);
        await Finished(diary,note:false,reported:true);
        var diaryJob=library.Read(diary);
        var diaryReport=Report(diary) ?? throw new IOException("日记 was not reported");
        var yesterdayDay=today.AddDays(-1).ToString("yyyy-MM-dd");
        if(diaryReport["mode"]!.GetValue<string>()!="diary" || diaryReport["business_day"]!.GetValue<string>()!=yesterdayDay ||
            diaryReport["day_basis"]!.GetValue<string>()!="manual" || diaryReport.ContainsKey("note_entry_id") ||
            diaryReport["transcript"]!.GetValue<string>()!="今天把阳台那几盆绿萝换了大盆。\n\n下午有点累，晚上想早点睡。" ||
            !diaryReport["drive_path"]!.GetValue<string>().StartsWith("好多鱼录音/01-语音速记/"))
            throw new IOException("Unexpected 日记 report: "+diaryReport.ToJsonString());
        var diaryInfo=Manifest(diaryJob);
        if(diaryInfo.GetProperty("mode").GetString()!="diary" || diaryInfo.GetProperty("business_day").GetString()!=yesterdayDay ||
            diaryInfo.GetProperty("day_basis").GetString()!="manual" || diaryInfo.GetProperty("note_type").GetString()!="audio" ||
            diaryInfo.GetProperty("classification").GetString()!="01-语音速记")
            throw new IOException("Unexpected 日记 description");
        await ShowDone(diary,"给绿萝换盆","26-日记-整理好了","算进 "+Day(today.AddDays(-1))+" 的日记","01-语音速记","网站和手机也能看到");

        // ③ 长录音，先起名字：四件套进 02-长录音，转写保留时间点。
        model.Transcript="0:00 今天讲利率怎么影响买房。\n\n0:01 降息让借钱变便宜。";
        model.Analysis="## 利率和买房\n\n降息让借钱变便宜，鼓励花钱和投资。";
        var lecture=await Record("long","27-选模式-长录音-起名字",title:"读书会 第 3 期");
        await Finished(lecture,note:false,reported:true);
        var lectureJob=library.Read(lecture);
        var lectureReport=Report(lecture) ?? throw new IOException("长录音 was not reported");
        var lectureFolder=RecordingFolder.DirectoryFor(lectureJob.SyncRoot,lectureJob);
        if(lectureReport["mode"]!.GetValue<string>()!="long" || lectureReport["title"]?.GetValue<string>()!="读书会 第 3 期" ||
            !lectureReport["transcript"]!.GetValue<string>().StartsWith("0:00 ") ||
            lectureReport["drive_path"]!.GetValue<string>()!=$"好多鱼录音/02-长录音/{lectureJob.Started:yyyy-MM}/{lectureJob.FolderName}" ||
            !lectureFolder.Contains(Path.DirectorySeparatorChar+"02-长录音"+Path.DirectorySeparatorChar) || Directory.GetFiles(lectureFolder).Length!=4)
            throw new IOException("Unexpected 长录音 report or folder: "+lectureReport.ToJsonString());
        var lectureInfo=Manifest(lectureJob);
        if(lectureInfo.GetProperty("note_type").GetString()!="local_audio" || lectureInfo.GetProperty("classification").GetString()!="02-长录音" ||
            lectureInfo.GetProperty("title").GetString()!="读书会 第 3 期")
            throw new IOException("Unexpected 长录音 description");
        await ShowDone(lecture,"读书会 第 3 期","28-长录音-整理好了","02-长录音","网站和手机也能看到");
        await explorer(lectureFolder,"29-长录音进了02-长录音");
        owner.Activate();

        // ④ 删掉一条报过的：网站录音库里的放进「最近删除」（30 天内能找回）。
        var core=await Open(lecture);
        await Until(core,"document.getElementById('title').textContent==='读书会 第 3 期'");
        await core.ExecuteScriptAsync("document.getElementById('delete').click()");
        await Until(core,"document.getElementById('confirmDelete').open && !document.getElementById('deleteLibrary').hidden");
        await Shot(core,"30-删除前-网站录音库30天能找回");
        var deletions=Path.Combine(recorder.Store,"library-deletes");
        var legacyReceipt=Path.Combine(deletions,"legacy.json");
        var preserved=File.Exists(legacyReceipt)?File.ReadAllBytes(legacyReceipt):null;
        await core.ExecuteScriptAsync("document.getElementById('confirmButton').click()");
        await Until(core,"document.getElementById('listNotice').textContent.includes('已删除')");
        var uuid=Guid.ParseExact(lecture,"N").ToString("D");
        // 网站收到删除请求后，桌面端看到回执才去掉本机记下的待删条目。
        await Wait(()=>{
            lock(model.Deletes){if(!model.Deletes.Contains(uuid+" {\"version\":1}"))return false;}
            return !File.Exists(Path.Combine(deletions,lecture+".json"));
        },90,"Website library deletion was not sent and confirmed");
        if(preserved!=null && !File.ReadAllBytes(legacyReceipt).SequenceEqual(preserved))
            throw new IOException("Deleting one recording changed the unowned receipt");
        lock(model.Deletes)if(model.Deletes.Count!=1)throw new IOException("Unexpected extra recording deletion");
        if(Directory.Exists(library.DirectoryFor(lecture)))throw new IOException("Deletion left local files");
        await Shot(core,"31-已删除");

        // ⑤ 网站录音库关着（或接口不可用）：照常整理、存碎碎念，不报错，也不报给网站。
        model.LibraryOn=false;
        model.Transcript="0:00 晚饭炖了排骨汤，下次少放点盐。";
        model.Analysis="## 排骨汤少放盐\n\n晚饭炖了排骨汤，下次少放点盐。";
        var quiet=await Record("note",null);
        await Finished(quiet,note:true,reported:false);
        await Task.Delay(1500);
        var quietJob=library.Read(quiet);
        if(Report(quiet)!=null || quietJob.Library!="" || quietJob.Status!="整理好了 · 已改用 Gemini")
            throw new IOException("Library off changed the recording: "+JsonSerializer.Serialize(quietJob));
        core=await ShowDone(quiet,"排骨汤少放盐","32-录音库没开-照常整理","已存进 "+Day(today)+" 的碎碎念","01-语音速记");
        if(await core.ExecuteScriptAsync("document.getElementById('places').textContent.includes('网站和手机也能看到') || document.getElementById('status').classList.contains('failed')")=="true")
            throw new IOException("Library off must not show the website or an error");

        // ⑥ 失败后重试：网站没接受这一段，点「重试」后整理好。
        model.Reject=true;
        model.Transcript="0:00 周末去花市买两盆茉莉。";
        model.Analysis="## 周末买茉莉\n\n周末去花市买两盆茉莉。";
        var failed=await Record("note",null);
        await Wait(()=>Read(failed) is {Paused:true,Attempts:>0},90,"Rejected recording did not fail");
        core=await Open(failed);
        await Until(core,"document.getElementById('status').textContent.startsWith('失败') && !document.getElementById('retry').hidden && !!document.querySelector('#list .list-retry')");
        await Shot(core,"33-失败-可以重试");
        model.Reject=false;
        await core.ExecuteScriptAsync("document.getElementById('retry').click()");
        await Finished(failed,note:true,reported:false);
        await ShowDone(failed,"周末买茉莉","34-重试后整理好了","已存进 "+Day(today)+" 的碎碎念");
        await Reader()!.ExecuteScriptAsync("document.getElementById('back').click()");
        return diary;
    }
    /// <summary>合成麦克风。记下暂停、继续和停止的次序，也能模拟录到一半设备断开。</summary>
    internal sealed class Tone(string source,Action interrupted):IRecordingCapture{
        internal static Tone? Last;
        internal readonly List<string> Calls=new();
        internal bool RefuseResume;
        internal void Interrupt()=>interrupted();
        public Task Start(string dir){Last=this;Calls.Add("start");File.Copy(source,Path.Combine(dir,RecordingFiles.Audio));return Task.CompletedTask;}
        public Task Stop(){Calls.Add("stop");return Task.CompletedTask;}
        public Task Pause(){Calls.Add("pause");return Task.CompletedTask;}
        public Task Resume(){Calls.Add("resume");return RefuseResume?Task.FromException(new IOException("合成设备断开")):Task.CompletedTask;}
        public double? Level=>.3;
        public void Dispose(){}
    }
    sealed class Model:HttpMessageHandler{
        internal string Expected="";
        internal bool Offline,Reject,LibraryOn=true;
        internal TaskCompletionSource? Hold;
        internal volatile bool Processing;
        internal string Transcript="0:00 合成音轨",Analysis="合成录音验收";
        // 合成的网站录音库：记下桌面端报上来的内容和删除请求，不连真网站。
        internal readonly List<JsonObject> Reports=new();
        internal readonly List<string> Deletes=new();
        internal int EnabledChecks;
        internal HistoryFixture? History;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel){
            HttpResponseMessage Ok(object data)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new {data}))};
            if(request.RequestUri!.Host!="haoduoyu.xyz")throw new IOException("Unexpected destination");
            var path=request.RequestUri.AbsolutePath;
            if(path.StartsWith("/api/v1/recording") && request.Headers.GetValues("X-Recording-Owner").Single()!=new string('3',64))
                throw new IOException("Recording request without the verified owner");
            if(path.StartsWith("/api/v1/recording") && path!="/api/v1/recording/process" &&
                (request.Headers.GetValues("X-Public-Business").Single()!="1" || request.Headers.GetValues("Origin").Single()!="https://haoduoyu.xyz"))
                throw new IOException("Recording library request without website headers");
            if(History is {} history && request.Headers.Contains("X-Diary-Owner")){
                const string play="55555555-2222-4222-8222-000000000001";
                if(request.Method!=HttpMethod.Get || request.Headers.GetValues("X-Diary-Owner").Single()!=new string('3',64))
                    throw new IOException("Unexpected history owner or method");
                if(path=="/api/v1/recordings/enabled")
                    return Ok(new {enabled=true,diaryPage=true,diaryScope=new string('3',64),historyRecordings=true});
                if(path=="/api/v1/history-recordings"){
                    if(!request.RequestUri.Query.Contains("results=1"))throw new IOException("Missing history protocol version");
                    if(!history.Legacy)return Ok(new {result_version=1,items=new object[]{
                        new {title=HistoryFixture.Title,original_title=HistoryFixture.Original,download_title=HistoryFixture.Original,
                            date="2018-03-04",duration_ms=10000,status="normal",play,extension=".wav",result_status="ready",detail_id=HistoryFixture.Detail},
                        new {title="合成音轨 · 未找到原声",status="missing_audio",result_status="missing_audio",raw_date_hint="春季"}
                    },next=(int?)null});
                    var items=new List<object>();
                    if(!request.RequestUri.Query.Contains("pending=1"))
                        items.Add(new {title="合成音轨 · 植物观察",date="2018-03-04",duration_ms=10000,status="normal",play,extension=".wav"});
                    items.Add(new {title="合成音轨 · 未找到原声",status="missing_audio",raw_date_hint="春季"});
                    return Ok(new {items,next=(int?)null});
                }
                if(path=="/api/v1/history-recordings/details/"+HistoryFixture.Detail){
                    Interlocked.Increment(ref history.DetailReads);
                    if(history.Legacy)throw new IOException("Old server received detail request");
                    if(history.FailDetail)return new(HttpStatusCode.ServiceUnavailable);
                    return Ok(new {result_version=1,detail_id=HistoryFixture.Detail,result_status="ready",
                        transcript=HistoryFixture.Transcript,ai_summary="合成观察总结"});
                }
                if(path=="/api/v1/history-recordings/audio/"+play)return await history.Part(request,cancel);
                throw new IOException("Unexpected history request");
            }
            if(path=="/api/v1/recordings/enabled"){Interlocked.Increment(ref EnabledChecks);return Ok(new {enabled=LibraryOn});}
            if(path=="/api/v1/recordings" && request.Method==HttpMethod.Post){
                if(!LibraryOn)return new(HttpStatusCode.NotFound);
                var body=JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancel))!.AsObject();
                lock(Reports)Reports.Add(body);
                return Ok(new {id=body["id"]!.GetValue<string>(),mode=body["mode"]!.GetValue<string>(),version=1,drive_state="done",deleted_at=(long?)null});
            }
            if(path.StartsWith("/api/v1/recordings/")){
                var id=path["/api/v1/recordings/".Length..];
                if(!LibraryOn)return new(HttpStatusCode.NotFound);
                if(request.Method==HttpMethod.Get)return Ok(new {id,version=1,deleted_at=(long?)null});
                if(request.Method==HttpMethod.Delete){
                    var body=await request.Content!.ReadAsStringAsync(cancel);
                    lock(Deletes)Deletes.Add(id+" "+body);
                    return Ok(new {id,version=2,deleted_at=1});
                }
            }
            switch(path){
                case "/api/v1/ai-keys":return Ok(new {keys=Array.Empty<object>(),serverDefaultOpenAi=true});
                case "/api/v1/ai-keys/import":
                    using(var json=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancel))){
                        var entry=json.RootElement.GetProperty("keys").EnumerateArray().Single();
                        if(entry.GetProperty("key").GetString()!=Expected)throw new IOException("Import value differs");
                        return Ok(new {keys=new[]{new {type="gemini",note=entry.GetProperty("note").GetString(),last4=Expected[^4..]}}});
                    }
                case "/api/v1/recording/process":
                    if(Offline)throw new HttpRequestException();
                    if(Reject)return new(HttpStatusCode.UnprocessableEntity){Content=new StringContent("{\"error\":{\"code\":\"RECORDING_EMPTY\"}}")};
                    Processing=true;
                    if(Hold!=null)await Hold.Task.WaitAsync(cancel);
                    return Ok(new {transcript=Transcript,analysis=Analysis,notice="已改用 Gemini"});
                default:throw new IOException("Unexpected endpoint");
            }
        }
    }
}
