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
    private WebView2CompositionControl? recordingPage;
    private RecordingLibrary? recordingLibrary;
    private Button? recordingsButton;
    private string? requestedRecording;
    private bool recordingPageReady;
    private int indexRevision;
    private readonly Dictionary<string,string> processing=new();
    private readonly SemaphoreSlim restoreGate=new(1);
    private readonly CancellationTokenSource libraryLifetime=new();

    internal void StartRecorderQueue(string workspace)
        =>AttachRecorder(new WidgetRecorder(workspace));

    internal void AttachRecorder(WidgetRecorder recorder)
    {
        widgetRecorder=recorder;
        recordingLibrary=new(widgetRecorder.Store);
        var menu=new ContextMenu();
        var start=new MenuItem{Header="开始录音"};
        var history=new MenuItem{Header="录音记录"};
        start.Click+=async (_,_)=>await recorder.Toggle(this);
        history.Click+=(_,_)=>ShowRecordings(null);
        menu.Items.Add(start);menu.Items.Add(history);
        recordingsButton=caption.AddDesktopCommand("录音 ▾",async ()=>{
            if(recorder.IsRecording)await recorder.Toggle(this);
            else menu.IsOpen=true;
        });
        recordingsButton.ContextMenu=menu;
        menu.PlacementTarget=recordingsButton;
        menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
        widgetRecorder.StateChanged+=(active,notice)=>{
            if(active)recordingsButton.Content=$"● {recorder.Elapsed:mm\\:ss} 停止录音";
            else if(recordingsButton.Content is string prior && prior.StartsWith("●"))recordingsButton.Content="录音 ▾";
            recordingsButton.ToolTip=active?"点击停止并保存录音":notice;
        };
        widgetRecorder.Changed+=RecordingChanged;
        Loaded+=(_,_)=>OpenRecordingActions();
        Closed+=(_,_)=>{ libraryLifetime.Cancel();CloseRecordings(); };
    }

    private void RecordingChanged(string id,string status,bool complete)
    {
        if(recordingsButton==null || surfaceClosed)return;
        if(status is "上传中" or "转写中" or "正在保存整理结果")processing[id]=status;
        else processing.Remove(id);
        if(widgetRecorder?.IsRecording!=true)recordingsButton.Content=status.Length<=8 ? "录音 · "+status : "录音 · 查看状态";
        recordingsButton.ToolTip=status;
        _=RefreshRecordingIndex();
        if(!complete)return;
        try
        {
            var job=recordingLibrary!.Read(id);
            string analysis=Path.Combine(recordingLibrary.DirectoryFor(id),RecordingFiles.Analysis);
            string title=RecordingLibrary.Title(job,File.Exists(analysis)?File.ReadAllText(analysis):"");
            var xml=new XElement("toast",new XAttribute("activationType","protocol"),new XAttribute("launch",Protocol+":"+id),
                new XElement("visual",new XElement("binding",new XAttribute("template","ToastGeneric"),
                    new XElement("text","录音已整理好："+title))));
            var doc=new Windows.Data.Xml.Dom.XmlDocument();
            doc.LoadXml(xml.ToString());
            ToastNotificationManager.CreateToastNotifier(App.ProductionWorkspaceName).Show(new ToastNotification(doc));
        }
        catch(Exception){recordingsButton.ToolTip="整理好了 · Windows 通知暂不可用";}
    }

    private void OpenRecordingActions()
    {
        if(recordingLibrary==null || !Directory.Exists(App.ActivationDirectory))return;
        foreach(var path in Directory.EnumerateFiles(App.ActivationDirectory,"*.action"))
        {
            string id=Path.GetFileNameWithoutExtension(path);
            if(!Guid.TryParseExact(id,"N",out _) || !File.Exists(Path.Combine(recordingLibrary.DirectoryFor(id),"job.json")))continue;
            ShowWorkspace();ShowRecordings(id);File.Delete(path);
        }
    }

    private async void ShowRecordings(string? id)
    {
        if(widgetRecorder==null)return;
        requestedRecording=id;
        if(recordingPage!=null){await RefreshRecordingIndex();return;}
        var page=new WebView2CompositionControl{Margin=new Thickness(0,WorkbenchCaption.RowHeight,0,0),AllowExternalDrop=false};
        recordingPage=page;
        Panel.SetZIndex(page,100);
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
            core.SetVirtualHostNameToFolderMapping("audio.recordings.invalid",widgetRecorder.Store,CoreWebView2HostResourceAccessKind.DenyCors);
            core.NavigationStarting+=(_,e)=>e.Cancel=e.Uri!=RecordingsHome;
            core.FrameNavigationStarting+=(_,e)=>e.Cancel=true;
            core.NewWindowRequested+=(_,e)=>e.Handled=true;
            core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.DownloadStarting+=(_,e)=>e.Cancel=true;
            core.WebMessageReceived+=async (_,e)=>{
                if(recordingPage!=page || core.Source!=RecordingsHome || e.Source!=RecordingsHome)return;
                try{
                    using var doc=JsonDocument.Parse(e.WebMessageAsJson);
                    await RecordingAction(doc.RootElement.GetProperty("action").GetString(),doc.RootElement.GetProperty("id").GetString()??"");
                }
                catch(RecordingIssue issue){PostRecording(new {notice=issue.Message});}
                catch(OperationCanceledException) when(libraryLifetime.IsCancellationRequested){}
                catch(Exception){PostRecording(new {notice="未能完成操作，请检查网络、录音设置和本机存储后重试。"});}
            };
            core.Navigate(RecordingsHome);
        }
        catch(Exception) when(recordingPage!=page){}
        catch(Exception){CloseRecordings();MessageBox.Show(this,"录音页暂时无法打开，请重新打开工作台后重试。");}
    }

    private void CloseRecordings()
    {
        if(recordingPage==null)return;
        var page=recordingPage;
        recordingPage=null;recordingPageReady=false;
        windowSurface.Children.Remove(page);page.Dispose();
        if(!surfaceClosed)ApplyCaptionMaterial();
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
            PostRecording(new {rows=rows.Select(r=>processing.TryGetValue(r.Id,out var status)?r with {Status=status,CanRetry=false,Failed=false,SetupHint=null}:r),select=requestedRecording});
            requestedRecording=null;
        }
        catch(IOException){PostRecording(new {notice="本机录音索引暂时无法读取，请重新打开录音页。"});}
    }

    private async Task ApplyRecordingTheme()
    {
        if(browser.CoreWebView2==null || !websiteReady)return;
        var json=await Core.ExecuteScriptAsync("""
            (()=>{const s=getComputedStyle(document.documentElement),theme={};
            for(const n of ['background','surface','text','text-secondary','divider','primary','primary-muted'])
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

    private async Task RecordingAction(string? action,string id)
    {
        if(action=="settings"){widgetRecorder!.Settings(this);return;}
        if(action=="back"){CloseRecordings();return;}
        if(action=="ready"){
            recordingPageReady=true;
            await RefreshRecordingIndex();
            await ApplyRecordingTheme();
            await CacheHistoricalText();
            return;
        }
        var library=recordingLibrary!;
        var job=library.Read(id);
        var dir=library.DirectoryFor(id);
        switch(action)
        {
            case "retry":
                if(job.Paused && job.Status.Contains("计费") &&
                    MessageBox.Show(this,job.Status+"。再次提交？","重试这一条录音",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
                processing[id]="正在重新整理…";
                await RefreshRecordingIndex();
                try{await widgetRecorder!.Retry(id);}
                finally{processing.Remove(id);await RefreshRecordingIndex();}
                break;
            case "delete": case "deleteIncludingDrive":
                try{
                await restoreGate.WaitAsync(libraryLifetime.Token);
                string? deletionWarning;
                try{deletionWarning=await widgetRecorder!.Delete(id,action=="deleteIncludingDrive");}
                finally{restoreGate.Release();}
                await RefreshRecordingIndex();PostRecording(new {deletedId=id,deletionWarning});
                }catch(Exception ex){PostRecording(new {deleteFailed=id,notice=ex is RecordingIssue?ex.Message:"文件正在使用或无法访问，请稍后重试。"});}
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
                Clipboard.SetText(await File.ReadAllTextAsync(Path.Combine(dir,action=="copyAnalysis"?RecordingFiles.Analysis:RecordingFiles.Transcript)));
                PostRecording(new {notice="已复制",forId=id});break;
            case "download": case "restore":
                PostRecording(new {notice="正在从 Drive 取回…",forId=id});
                await RestoreRecording(job,action=="download"?[RecordingFiles.Audio]:[RecordingFiles.Analysis,RecordingFiles.Transcript]);
                await RefreshRecordingIndex();PostRecording(new {notice="已缓存到本机",forId=id});break;
        }
    }

    private async Task RestoreRecording(RecordingJob job,string[] files)
    {
        var cancel=libraryLifetime.Token;
        await restoreGate.WaitAsync(cancel);
        try
        {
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
            if(!recordingPageReady)return;
            if(!row.Archived || row.Analysis.Length!=0 && row.Transcript.Length!=0)continue;
            await RestoreRecording(library.Read(row.Id),[RecordingFiles.Analysis,RecordingFiles.Transcript]);
            await RefreshRecordingIndex();
        }
    }
}
#endif
