#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using Haoduoyu.OriginalUi.Recorder;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Windows.UI.Notifications;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private const string RecordingsHome="https://library.recordings.invalid/index.html";
    private WebView2? recordingPage;
    private RecordingLibrary? recordingLibrary;
    private string? classifyRecording;
    private void PaintSidebarRecorder()
    {
        if(surfaceClosed || widgetRecorder is not {} recorder)return;
        var time=recorder.Elapsed;
        PostToWebsite(()=>JsonSerializer.Serialize(new {kind="desktop-record",locked=recorder.Reporter.Identity==RecordingIdentity.Locked,active=recorder.IsRecording,
            busy=recorder.Changing,paused=recorder.IsPaused,hint=recorder.Hint,
            note=DateTime.UtcNow<recordingNoteUntil?recordingNote:recorder.Hint,clock=$"{(int)time.TotalMinutes:00}:{time.Seconds:00}"}));
    }
    /// <summary>给网站页面发一条状态。网页组件崩溃时发不出去就算了，不能连累正在写的录音。</summary>
    private void PostToWebsite(Func<string> json)
    {
        try{if(browser.CoreWebView2 is {} core && IsWebsite(core.Source))core.PostWebMessageAsJson(json());}
        catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException){}
    }
    private string? requestedRecording;
    private bool recordingPageReady;
    private int indexRevision;
    private readonly HashSet<string> processing=new();
    private readonly SemaphoreSlim restoreGate=new(1);
    private CancellationTokenSource libraryLifetime=new();

    internal void StartRecorderQueue(string workspace)
        =>AttachRecorder(new WidgetRecorder(workspace));

    internal void AttachRecorder(WidgetRecorder recorder)
    {
        widgetRecorder=recorder;
        if(recordingIdentity!=RecordingIdentity.Locked){
            recorder.Unlock(recordingIdentity);
            recordingLibrary=new(recorder.Store,recordingIdentity);
            if(nativeQueuesReady)recorder.ResumeAfterLogin();
        }
        recorder.Reporter.UseNotes(RecorderOAuth.Http);
        recorder.StateChanged+=(_,_)=>PaintSidebarRecorder();
        WatchRecorder(recorder);
        widgetRecorder.Changed+=RecordingChanged;
        if (stickyWindow is not null) recorder.Attach(stickyWindow);
        Loaded+=(_,_)=>OpenRecordingActions();
        Closed+=(_,_)=>CloseRecordings();
        SizeChanged+=(_,_)=>FitRecordingPage();
    }

    private void RecordingChanged(string id,string status,bool complete)
    {
        if(recordingLibrary==null || surfaceClosed)return;
        if(status is "上传中" or "转写中" or "正在保存整理结果")processing.Add(id);
        else processing.Remove(id);
        _=RefreshRecordingIndex();
        if(!complete)return;
        try
        {
            recordingLibrary.Read(id); // Windows notification history outlives the website login.
            var xml=new XElement("toast",new XAttribute("activationType","protocol"),new XAttribute("launch",Protocol+":"+id),
                new XElement("visual",new XElement("binding",new XAttribute("template","ToastGeneric"),
                    new XElement("text","录音已整理好，打开录音库查看"))));
            var doc=new Windows.Data.Xml.Dom.XmlDocument();
            doc.LoadXml(xml.ToString());
            ToastNotificationManager.CreateToastNotifier(App.ProductionWorkspaceName).Show(new ToastNotification(doc));
        }
        catch(Exception){PostRecording(new {notice="整理好了 · Windows 通知暂不可用"});}
    }

    private void OpenRecordingActions()
    {
        if(recordingLibrary==null || !Directory.Exists(App.ActivationDirectory))return;
        foreach(var path in Directory.EnumerateFiles(App.ActivationDirectory,"*.action"))
        {
            string id=Path.GetFileNameWithoutExtension(path);
            if(!Guid.TryParseExact(id,"N",out _) || !File.Exists(Path.Combine(recordingLibrary.DirectoryFor(id),"job.json")))continue;
            // 点的是「录音已存」那条通知：直接打开归类。
            try{if(recordingLibrary.Read(id).Phase=="unclassified")classifyRecording=id;}
            catch(Exception){continue;}
            ShowWorkspace();ShowRecordings(id);File.Delete(path);
        }
    }

    private async void ShowRecordings(string? id)
    {
        if(widgetRecorder==null || recordingLibrary is not {} library || !websiteReady || loginPage)return;
        var cancel=libraryLifetime.Token;
        requestedRecording=id;
        if(recordingPage!=null){await RefreshRecordingIndex();return;}
        var page=new WebView2{Margin=new Thickness(await SidebarWidth(),WorkbenchCaption.RowHeight,0,0),AllowExternalDrop=false,AllowDrop=false};
        if(cancel.IsCancellationRequested || recordingLibrary!=library){page.Dispose();return;}
        if(recordingPage!=null){page.Dispose();await RefreshRecordingIndex();return;}
        recordingPage=page;
        _=MarkRecordingsNav(true);
        windowSurface.Children.Add(page);
        try
        {
            var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(Path.GetDirectoryName(profileDirectory)!,"RecordingReader"));
            if(recordingPage!=page)return;
            await page.EnsureCoreWebView2Async(env);
            if(recordingPage!=page)return;
            var core=page.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;core.Settings.AreDevToolsEnabled=false;
            core.Settings.AreDefaultContextMenusEnabled=false;core.Settings.AreBrowserAcceleratorKeysEnabled=false;
            core.SetVirtualHostNameToFolderMapping("library.recordings.invalid",Path.Combine(Path.GetDirectoryName(typeof(OriginalUiWindow).Assembly.Location)!,"RecordingsPage"),CoreWebView2HostResourceAccessKind.Deny);
            // Never expose the shared store, job receipts, or a previous account's cached media.
            core.AddWebResourceRequestedFilter("https://audio.recordings.invalid/*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested+=(_,e)=>{
                if(recordingPage!=page || recordingLibrary!=library || cancel.IsCancellationRequested)
                    e.Response=DeniedAudio(env);
                else if(e.Request.Uri.StartsWith(HistoryAudioPrefix,StringComparison.Ordinal))
                    ServeHistoryAudio(env,e,cancel);
                else e.Response=ReadAudio(env,e.Request,library);
            };
            core.NavigationStarting+=(_,e)=>e.Cancel=e.Uri!=RecordingsHome;
            core.FrameNavigationStarting+=(_,e)=>e.Cancel=true;
            core.NewWindowRequested+=(_,e)=>e.Handled=true;
            core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.DownloadStarting+=(_,e)=>e.Cancel=true;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(MouseBackScript);
            if(recordingPage!=page)return;
            core.WebMessageReceived+=async (_,e)=>{
                if(recordingPage!=page || core.Source!=RecordingsHome || e.Source!=RecordingsHome)return;
                if(e.WebMessageAsJson=="\"desktop-mouse-back\""){ GoBack("web-mouse"); return; }
                try{
                    using var doc=JsonDocument.Parse(e.WebMessageAsJson);
                    await RecordingAction(doc.RootElement.GetProperty("action").GetString(),doc.RootElement.GetProperty("id").GetString()??"",doc.RootElement);
                }
                catch(RecordingIssue issue){if(!cancel.IsCancellationRequested)PostRecording(new {notice=issue.Message});}
                catch(OperationCanceledException){}
                catch(Exception){if(!cancel.IsCancellationRequested)PostRecording(new {notice="未能完成操作，请检查网络、录音设置和本机存储后重试。"});}
            };
            // HWND_TOP only reorders the sibling child windows. Do not move, resize
            // or activate this window, or cover the website's navigation on the left.
            const uint noSize=0x0001, noMove=0x0002, noActivate=0x0010;
            if(page.Handle==0 || !SetWindowPos(page.Handle,0,0,0,0,0,noSize|noMove|noActivate))
                throw new InvalidOperationException("无法显示录音页。");
            core.Navigate(RecordingsHome);
        }
        catch(Exception) when(recordingPage!=page){}
        catch(Exception){CloseRecordings();MessageBox.Show(this,"录音页暂时无法打开，请重新打开工作台后重试。");}
    }

    private static CoreWebView2WebResourceResponse DeniedAudio(CoreWebView2Environment env)=>
        env.CreateWebResourceResponse(Stream.Null,403,"Denied","Cache-Control: no-store");

    private static CoreWebView2WebResourceResponse ReadAudio(CoreWebView2Environment env,CoreWebView2WebResourceRequest request,RecordingLibrary library)
    {
        try{
            var uri=new Uri(request.Uri);
            string[] parts=uri.AbsolutePath.Split('/');
            if(request.Method!="GET" || uri.Host!="audio.recordings.invalid" || parts.Length!=3 ||
                Uri.UnescapeDataString(parts[2])!=RecordingFiles.Audio)return DeniedAudio(env);
            var job=library.Read(parts[1]);
            if(job.Phase=="capturing")return DeniedAudio(env);
            var path=Path.Combine(library.DirectoryFor(job.Id),RecordingFiles.Audio);
            Haoduoyu.OriginalUi.Policy.FileSystemTrust.RejectLinksInExistingPath(path);
            using var file=File.OpenRead(path);
            long start=0,end=file.Length-1;
            bool partial=request.Headers.Contains("Range");
            if(partial){
                var range=request.Headers.GetHeader("Range");
                var pair=range.Split('-');
                if(!range.StartsWith("bytes=",StringComparison.OrdinalIgnoreCase) || pair.Length!=2 ||
                    !long.TryParse(pair[0][6..],out start) || (pair[1].Length!=0 && !long.TryParse(pair[1],out end)))
                    return DeniedAudio(env);
                end=Math.Min(end,file.Length-1);
            }
            if(start<0 || end<start || end-start>=64*1024*1024)return DeniedAudio(env);
            // Keep no handle on the original while the player is paused or being disposed.
            var bytes=new byte[checked((int)(end-start+1))];
            file.Position=start;
            file.ReadExactly(bytes);
            var headers=$"Content-Type: audio/mpeg\r\nCache-Control: no-store\r\nAccept-Ranges: bytes\r\nContent-Length: {bytes.Length}";
            if(partial)headers+=$"\r\nContent-Range: bytes {start}-{end}/{file.Length}";
            return env.CreateWebResourceResponse(new MemoryStream(bytes,false),partial?206:200,partial?"Partial Content":"OK",headers);
        }catch(Exception){return DeniedAudio(env);}
    }

    private void CloseRecordings()
    {
        ++indexRevision;
        siteRecordingIds=null;
        historyReader=null;
        ClearHistoryPage();
        libraryLifetime.Cancel();
        libraryLifetime=new();
        requestedRecording=classifyRecording=null;
        processing.Clear();
        if(recordingPage==null)return;
        var page=recordingPage;
        recordingPage=null;recordingPageReady=false;classifyRecording=null;
        windowSurface.Children.Remove(page);page.Dispose();
        _=MarkRecordingsNav(false);
        if(!surfaceClosed)ApplyCaptionMaterial();
    }

    /// <summary>
    /// The recordings page sits to the right of the website's sidebar, like the other modules,
    /// so 想法、AI 日报 and the rest stay one click away. Narrow windows hide the sidebar; then it covers the page.
    /// </summary>
    private async Task<double> SidebarWidth()
    {
        try{
            if(browser.CoreWebView2==null || !websiteReady)return 0;
            var json=await Core.ExecuteScriptAsync("""
                (()=>{const n=document.querySelector('#site-nav');if(!n)return 0;
                const s=getComputedStyle(n),r=n.getBoundingClientRect();
                if(s.display==='none'||s.visibility==='hidden'||r.width<120||r.left<0||r.width>innerWidth*0.5)return 0;
                return Math.round(r.right)})()
                """);
            return double.TryParse(json,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var css)
                ?Math.Max(0,css*browser.ZoomFactor):0;
        }catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException){return 0;}
    }

    private async Task MarkRecordingsNav(bool open)
    {
        try{
            if(browser.CoreWebView2==null || !websiteReady)return;
            await Core.ExecuteScriptAsync("document.documentElement.toggleAttribute('data-desktop-recordings-open',"+(open?"true":"false")+")");
        }catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException){}
    }

    private async void FitRecordingPage()
    {
        if(recordingPage is not {} page)return;
        double left=await SidebarWidth();
        if(recordingPage==page && Math.Abs(page.Margin.Left-left)>0.5)
        {
            page.Margin=new Thickness(left,WorkbenchCaption.RowHeight,0,0);
        }
    }

    private void PostRecording(object value)
    {
        if(recordingPageReady && recordingPage?.CoreWebView2 is {} core && core.Source==RecordingsHome)
            core.PostWebMessageAsJson(JsonSerializer.Serialize(value,SystemJson));
    }

    private async Task RefreshRecordingIndex()
    {
        if(!recordingPageReady || recordingLibrary==null)return;
        int revision=++indexRevision;
        try
        {
            var rows=await Task.Run(recordingLibrary.List);
            if(revision!=indexRevision || !recordingPageReady)return;
            PostRecording(new {rows=rows.Select(r=>RecordingLibrary.Show(r,processing.Contains(r.Id),widgetRecorder?.Active)),select=requestedRecording,classify=classifyRecording});
            classifyRecording=null;
            requestedRecording=null;
        }
        catch(IOException){PostRecording(new {notice="本机录音索引暂时无法读取，请重新打开录音页。"});}
    }

    private async Task ApplyRecordingTheme()
    {
        if(browser.CoreWebView2==null || !websiteReady)return;
        var json=await Core.ExecuteScriptAsync("""
            (()=>{const s=getComputedStyle(document.documentElement),theme={};
            for(const n of ['background','surface','surface-muted','text','text-secondary','divider','primary','primary-muted','danger','success','success-muted','warning','warning-muted'])
                theme[n]=s.getPropertyValue('--color-'+n).trim();
            const probe=document.createElement('span');probe.style.color=theme.text;document.body.append(probe);
            const rgb=getComputedStyle(probe).color.match(/[\d.]+/g);
            probe.style.color=theme.background;const bg=getComputedStyle(probe).color.match(/[\d.]+/g);probe.remove();
            return {theme,scheme:rgb && Number(rgb[0])>150?'dark':'light',backgroundRgb:bg?(bg[0]<<16)|(bg[1]<<8)|bg[2]:null}})()
            """);
        var palette=JsonSerializer.Deserialize<JsonElement>(json);
        if(recordingPage==null || palette.ValueKind!=JsonValueKind.Object)return;
        PostRecording(palette);
        if(palette.TryGetProperty("backgroundRgb",out var color) && color.TryGetInt32(out int rgb))
            caption.ApplyPalette(System.Windows.Media.Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb),SystemParameters.HighContrast);
    }

    private HashSet<string>? siteRecordingIds;

    private async Task RefreshRecordingNotice()
    {
        var page=recordingPage;
        var generation=websiteGeneration;
        try{
            var notice=await Core.ExecuteScriptAsync("document.getElementById('rl-held-notice')?.textContent?.slice(0,300) || ''");
            if(page==recordingPage && generation==websiteGeneration && IsWebsite(Core.Source))
                PostRecording(new {storageNotice=JsonSerializer.Deserialize<string>(notice) ?? ""});
        }catch(Exception) when(surfaceClosed || page!=recordingPage || generation!=websiteGeneration){}
    }

    private async Task LoadSiteRecordings(CancellationToken cancel,object? query=null,bool append=false)
    {
        try{
            if(await Core.ExecuteScriptAsync("['recordingIndex','openRecording','openRecordingTools'].every(k=>typeof window.haoduoyuDesktop?.[k]==='function')")!="true")
                throw new InvalidOperationException();
            cancel.ThrowIfCancellationRequested();
            var result=await WebsiteCallAsync("recordingIndex",query ?? new {});
            cancel.ThrowIfCancellationRequested();
            var items=result.GetProperty("items");
            var ids=items.EnumerateArray().Select(item=>item.GetProperty("id").GetString()!).ToHashSet();
            if(append && siteRecordingIds!=null)siteRecordingIds.UnionWith(ids);
            else siteRecordingIds=ids;
            var site=new Dictionary<string,object?>{["cloud"]=items,["append"]=append,["partial"]=result.TryGetProperty("partial",out var flag) && flag.ValueKind==JsonValueKind.True};
            // 新版网站多给的几样：标签读没读出来、常用标签、小鱼建议、全量分面统计(facets)、分页游标(next)、能不能导入、导入进度。旧版网站没有，录音页就照旧不显示。
            foreach(var name in new[]{"labels","label_choices","suggestions","facets","next","import","transfers"})
                if(result.TryGetProperty(name,out var extra))site[name]=extra;
            PostRecording(site);
        }catch(Exception){
            if(!cancel.IsCancellationRequested){
                if(append)PostRecording(new {siteMoreFailed=true});
                else PostRecording(new {catalogNotice="暂时只显示本机录音。可重新打开刷新，或从管理查看网站记录。"});
            }
        }
    }

    private async Task<bool> SiteCan(string method) =>
        await Core.ExecuteScriptAsync("typeof window.haoduoyuDesktop?.["+JsonSerializer.Serialize(method)+"]==='function'")=="true";

    private async Task<bool> HasWebsiteHistory() =>
        await Core.ExecuteScriptAsync("!!document.querySelector('.library-link[data-rl-action=open-library]:enabled,#daily-notes [data-notes-view=recordings]:enabled')")=="true";

    private async Task RecordingAction(string? action,string id,JsonElement message=default)
    {
        var cancel=libraryLifetime.Token;
        if(recordingLibrary is not {} library || !websiteReady || loginPage)return;
        if(action=="historyList"){await ListHistory(message,cancel);return;}
        if(action=="historyDetail"){await ReadHistoryDetail(id,message.GetProperty("serial").GetInt32(),cancel);return;}
        if(action=="historyCancel"){CancelHistoryDetail();return;}
        if(action=="historyClose"){ClearHistoryPage();return;}
        if(action=="historyDismiss"){CancelOrDismissHistoryDownload(id);return;}
        if(action=="historySave"){await SaveHistory(id,cancel);return;}
        if(action=="settings"){widgetRecorder!.Settings(this);return;}
        if(action=="classify"){
            string Text(string name)=>message.ValueKind==JsonValueKind.Object && message.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String ? value.GetString()! : "";
            bool yesterday=message.ValueKind==JsonValueKind.Object && message.TryGetProperty("yesterday",out var day) && day.ValueKind==JsonValueKind.True;
            if(Text("mode") is not ("diary" or "long"))return;
            await widgetRecorder!.Classify(id,Text("mode"),yesterday,Text("title"));
            await RefreshRecordingIndex();
            return;
        }
        bool remote=action is "remote" or "remoteDownload";
        if(remote || action=="history" && siteRecordingIds!=null){
            if(remote && siteRecordingIds?.Contains(id)!=true)return;
            // 同一次点击交给网站详情，沿用网站的缺段检查、拼接和分段入口。旧网站只打开详情。
            bool download=action=="remoteDownload";
            var result=remote ? await WebsiteCallAsync("openRecording",new {id,download},download)
                              : await WebsiteCallAsync("openRecordingTools",new {id});
            cancel.ThrowIfCancellationRequested();
            if(result.TryGetProperty("opened",out var ok) && ok.ValueKind==JsonValueKind.True)CloseRecordings();
            else PostRecording(new {notice="暂时打不开，重新打开录音库后再试。"});
            return;
        }
        if(action is "import" or "transfers"){
            // 顶栏的「导入录音」「导入进度」：交给网站的录音库。选文件、上传、每个文件传到哪了都在那边，这里不另传一份。
            // 旧版网站不认这两个参数，只会打开录音库，导入钮就在那一页上。
            if(siteRecordingIds==null){PostRecording(new {notice="网站录音库还没连上，稍后再试。"});return;}
            var result=await WebsiteCallAsync("openRecordingTools",new {transfers=true,pick=action=="import"},action=="import");
            cancel.ThrowIfCancellationRequested();
            if(result.TryGetProperty("opened",out var ok) && ok.ValueKind==JsonValueKind.True)CloseRecordings();
            else PostRecording(new {notice="暂时打不开，重新打开录音库后再试。"});
            return;
        }
        if(action=="transferStatus"){
            // 录音页开着时隔几秒问一次导入进度。问不到就算了，不打扰。
            try{
                if(siteRecordingIds==null || !await SiteCan("recordingTransfers"))return;
                var brief=await WebsiteCallAsync("recordingTransfers",new {});
                if(!cancel.IsCancellationRequested)PostRecording(new Dictionary<string,object?>{["transfers"]=brief.ValueKind==JsonValueKind.Object?(object?)brief:null});
            }catch(Exception) when(!cancel.IsCancellationRequested){}
            return;
        }
        if(action=="reload"){
            if(siteRecordingIds!=null)await LoadSiteRecordings(cancel);
            return;
        }
        if(action=="loadMoreSite"){
            if(siteRecordingIds==null)return;
            string mode=message.ValueKind==JsonValueKind.Object && message.TryGetProperty("mode",out var m) && m.ValueKind==JsonValueKind.String ? m.GetString()! : "diary";
            bool earlier=message.ValueKind==JsonValueKind.Object && message.TryGetProperty("earlier",out var e) && e.ValueKind==JsonValueKind.True;
            object? offset=message.ValueKind==JsonValueKind.Object && message.TryGetProperty("offset",out var o) ? (o.ValueKind==JsonValueKind.Number && o.TryGetInt32(out var n) ? n : o.ValueKind==JsonValueKind.String ? o.GetString() : null) : null;
            await LoadSiteRecordings(cancel,new {mode,earlier,offset},append:true);
            return;
        }
        if(action=="labelSuggestions"){
            int serial=message.ValueKind==JsonValueKind.Object && message.TryGetProperty("serial",out var s) && s.TryGetInt32(out var n) ? n : 0;
            bool knownId=siteRecordingIds?.Contains(id)==true || (id.StartsWith("history:",StringComparison.Ordinal) && historyFiles.ContainsKey(id["history:".Length..]));
            try{
                if(knownId && await SiteCan("recordingLabelSuggestions")){
                    var result=await WebsiteCallAsync("recordingLabelSuggestions",new {id});
                    cancel.ThrowIfCancellationRequested();
                    PostRecording(new Dictionary<string,object?>{["labelSuggestions"]=result,["id"]=id,["serial"]=serial});
                }
            }catch(Exception) when(!cancel.IsCancellationRequested){}
            return;
        }
        if(action=="dismissLabelSuggestion"){
            string Field(string name)=>message.ValueKind==JsonValueKind.Object && message.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String ? value.GetString()! : "";
            string label=Field("label").Trim();
            bool knownId=siteRecordingIds?.Contains(id)==true || (id.StartsWith("history:",StringComparison.Ordinal) && historyFiles.ContainsKey(id["history:".Length..]));
            try{
                if(knownId && label.Length>0 && label.Length<=40 && await SiteCan("dismissRecordingLabelSuggestion"))
                    await WebsiteCallAsync("dismissRecordingLabelSuggestion",new {id,label});
            }catch(Exception) when(!cancel.IsCancellationRequested){}
            return;
        }
        if(action=="label"){
            // 贴上或撕掉一个标签：走网站自己那条保存（先读最新的再改），网站确认了录音页才改显示。
            string Field(string name)=>message.ValueKind==JsonValueKind.Object && message.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String ? value.GetString()! : "";
            string add=Field("add").Trim(),remove=Field("remove");
            bool knownId=siteRecordingIds?.Contains(id)==true || (id.StartsWith("history:",StringComparison.Ordinal) && historyFiles.ContainsKey(id["history:".Length..]));
            try{
                if(!knownId || add.Length==0 && remove.Length==0 || add.Length>40 || remove.Length>40 ||
                    !await SiteCan("recordingLabels"))throw new InvalidOperationException();
                var saved=await WebsiteCallAsync("recordingLabels",new {id,add,remove});
                cancel.ThrowIfCancellationRequested();
                PostRecording(new Dictionary<string,object?>{["labelSaved"]=saved});
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){if(!cancel.IsCancellationRequested)PostRecording(new {labelFailed=id,notice="标签没存上，请再试一次。"});}
            return;
        }
        if(action=="history"){
            var available=await HasWebsiteHistory();
            if(cancel.IsCancellationRequested)return;
            if(!available){PostRecording(new {notice="网站录音暂不可用，请稍后重试。"});return;}
            CloseRecordings();
            Core.PostWebMessageAsJson("""{"kind":"open-site-history"}""");
            return;
        }
        if(action=="back"){RepeatedBack("key");CloseRecordings();return;}
        if(action=="ready"){
            recordingPageReady=true;
            _=RefreshRecordingNotice();
            _=CheckHistory(cancel);
            bool history=await HasWebsiteHistory();
            cancel.ThrowIfCancellationRequested();
            PostRecording(new {history});
            await RefreshRecordingIndex();
            cancel.ThrowIfCancellationRequested();
            await ApplyRecordingTheme();
            cancel.ThrowIfCancellationRequested();
            _=LoadSiteRecordings(cancel);
            await CacheHistoricalText();
            return;
        }
        var job=library.Read(id);
        var dir=library.DirectoryFor(id);
        switch(action)
        {
            case "saveAudio":
                await SaveLocalAudio(library,job,cancel);
                break;
            case "retry":
                if(!widgetRecorder!.Connected)throw new RecordingIssue("还没连上网站，原音还在这台电脑。连上后再点一次。");
                if(job.Paused && job.Status.Contains("计费") &&
                    MessageBox.Show(this,job.Status+"。再次提交？","重试这一条录音",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
                cancel.ThrowIfCancellationRequested();
                processing.Add(id);
                await RefreshRecordingIndex();
                cancel.ThrowIfCancellationRequested();
                try{await widgetRecorder!.Retry(id);}
                finally{processing.Remove(id);await RefreshRecordingIndex();}
                break;
            case "delete": case "deleteIncludingDrive":
                try{
                await restoreGate.WaitAsync(cancel);
                string? deletionWarning;
                try{cancel.ThrowIfCancellationRequested();deletionWarning=await widgetRecorder!.Delete(id,action=="deleteIncludingDrive");}
                finally{restoreGate.Release();}
                cancel.ThrowIfCancellationRequested();
                PostRecording(new {deletedId=id,deletionWarning,deletedSiteId=job.Library=="done"?job.RecordingUuid:null});
                await RefreshRecordingIndex();
                }catch(Exception ex){if(!cancel.IsCancellationRequested)PostRecording(new {deleteFailed=id,notice=ex is RecordingIssue?ex.Message:"文件正在使用或无法访问，请稍后重试。"});}
                break;
            case "drive":
                if(job.SyncRoot.Length>0){
                    var folderPath=RecordingFolder.DirectoryFor(job.SyncRoot,job);
                    if(!Directory.Exists(folderPath))throw new RecordingIssue("Drive 同步文件夹暂时无法打开");
                    Process.Start(new ProcessStartInfo("explorer.exe"){ArgumentList={folderPath}});break;
                }
                if(job.DriveIds.TryGetValue(id,out var folder))
                    Process.Start(new ProcessStartInfo("https://drive.google.com/drive/folders/"+Uri.EscapeDataString(folder)){UseShellExecute=true});
                break;
            case "copyAnalysis": case "copyTranscript":
                var text=await File.ReadAllTextAsync(Path.Combine(dir,action=="copyAnalysis"?RecordingFiles.Analysis:RecordingFiles.Transcript),cancel);
                cancel.ThrowIfCancellationRequested();
                Clipboard.SetText(text);
                PostRecording(new {notice="已复制",forId=id});break;
            case "download": case "restore":
                PostRecording(new {notice="正在从 Drive 取回…",forId=id});
                await RestoreRecording(job,action=="download"?[RecordingFiles.Audio]:[RecordingFiles.Analysis,RecordingFiles.Transcript]);
                await RefreshRecordingIndex();cancel.ThrowIfCancellationRequested();PostRecording(new {notice="已缓存到本机",forId=id});break;
        }
    }

    private async Task SaveLocalAudio(RecordingLibrary library,RecordingJob job,CancellationToken cancel)
    {
        if(job.Phase=="capturing")throw new RecordingIssue("请先停止录音。");
        await System.Windows.Threading.Dispatcher.Yield();
        await savePrompt.WaitAsync(cancel);
        try{
            cancel.ThrowIfCancellationRequested();
            var dialog=new Microsoft.Win32.SaveFileDialog{
                Title="下载音频",FileName=library.AudioName(job),InitialDirectory=DownloadsFolder(),
                DefaultExt=".mp3",Filter="MP3 音频|*.mp3",AddToRecent=false,OverwritePrompt=false
            };
            if(dialog.ShowDialog(this)!=true)return;
            cancel.ThrowIfCancellationRequested();
            await library.SaveAudio(job.Id,dialog.FileName,cancel);
            PostRecording(new {notice="已下载音频",forId=job.Id});
        }finally{savePrompt.Release();}
    }

    private async Task RestoreRecording(RecordingJob job,string[] files)
    {
        var cancel=libraryLifetime.Token;
        await restoreGate.WaitAsync(cancel);
        try
        {
            cancel.ThrowIfCancellationRequested();
            var dir=recordingLibrary!.DirectoryFor(job.Id);
            var missing=files.Where(f=>!File.Exists(Path.Combine(dir,f))).ToArray();
            if(missing.Length==0)return;
            if(job.SyncRoot.Length>0){
                var folder=RecordingFolder.DirectoryFor(job.SyncRoot,job);
                foreach(var name in missing){
                    var source=Path.Combine(folder,name);
                    Haoduoyu.OriginalUi.Policy.FileSystemTrust.RejectLinksInExistingPath(source);
                    string temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
                    try{File.Copy(source,temp);File.Move(temp,Path.Combine(dir,name));}finally{File.Delete(temp);}
                }
                return;
            }
            var grant=RecorderOAuth.Grant() ?? throw new RecordingIssue("请在录音设置连接原先的 Drive 账号");
            var token=await RecorderOAuth.Access(grant,cancel);
            var drive=new RecordingDrive(RecorderOAuth.Http,token,widgetRecorder!.Store);
            foreach(var name in missing)await drive.Restore(job,dir,name,cancel);
        }
        finally{restoreGate.Release();}
    }

    private async Task CacheHistoricalText()
    {
        var library=recordingLibrary!;
        foreach(var row in await Task.Run(library.List))
        {
            if(!recordingPageReady || recordingLibrary!=library)return;
            if(!row.Archived || row.Analysis.Length!=0 && row.Transcript.Length!=0)continue;
            await RestoreRecording(library.Read(row.Id),[RecordingFiles.Analysis,RecordingFiles.Transcript]);
            await RefreshRecordingIndex();
        }
    }
}
#endif
