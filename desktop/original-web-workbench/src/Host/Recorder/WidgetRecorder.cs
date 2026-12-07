#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Haoduoyu.NativeSticky;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed class WidgetRecorder
{
    private readonly string store;
    private readonly RecordingQueue queue;
    private readonly SemaphoreSlim recheckGate=new(1);
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    private readonly CancellationTokenSource lifetime=new();
    private readonly Stopwatch elapsed=new();
    private IRecordingCapture? capture;
    private readonly Func<Action,IRecordingCapture> makeCapture;
    private RecordingJob? job;
    private GlassTodoView? view;
    private bool changing,closing,settingsOpen;
    private DateTimeOffset nextWork;
    private string message="";
    internal event Action<string,string,bool>? Changed;
    internal TimeSpan Elapsed=>elapsed.Elapsed;
    internal bool IsRecording=>elapsed.IsRunning;
    internal RecordingKeys Keys {get;}
    internal string Store => store;
    internal Func<byte[],CancellationToken,Task<SegmentResult>>? Website { set => queue.Website=value; }
    internal string Provider => RecordingProvider.Read(store);
    internal void SetProvider(string value){RecordingProvider.Write(store,value);Resume();}
    internal async Task<string?> Delete(string id,bool includeDrive){
        var warning=await queue.Delete(id,includeDrive,lifetime.Token);
        if(!changing && capture==null){message=queue.Notice;Paint();}
        return warning;
    }
    internal void Resume()=>_=Sync(false);
    internal Task Retry(string id) => Sync(true,id);
    internal WidgetRecorder(string root, Func<Action,IRecordingCapture>? captureFactory=null,System.Net.Http.HttpClient? modelHttp=null)
    {
        makeCapture=captureFactory??(interrupted=>new MicrophoneCapture(interrupted));
        store=Path.Combine(root,"WidgetRecordings");
        Directory.CreateDirectory(store);
        Keys=new RecordingKeys(store,modelHttp??RecorderOAuth.Http);
        Keys.Alert+=text=>timer.Dispatcher.InvokeAsync(()=>{
            if(closing)return;
            view?.Feedback(text,transient:true);
            try{
                var xml=new System.Xml.Linq.XElement("toast",new System.Xml.Linq.XElement("visual",
                    new System.Xml.Linq.XElement("binding",new System.Xml.Linq.XAttribute("template","ToastGeneric"),
                        new System.Xml.Linq.XElement("text","录音 API"),new System.Xml.Linq.XElement("text",text))));
                var doc=new Windows.Data.Xml.Dom.XmlDocument();doc.LoadXml(xml.ToString());
                Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier(App.ProductionWorkspaceName)
                    .Show(new Windows.UI.Notifications.ToastNotification(doc){Tag="recorder-keys"});
            }catch(Exception){/* The same message is retained in the key manager. */}
        });
        queue=new(store,modelHttp??RecorderOAuth.Http,async cancel=>RecorderOAuth.Grant() is {} grant ?
            await RecorderOAuth.Access(grant,cancel) : null,()=>RecorderSecrets.Read("Gemini"),
            System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable,RecorderOAuth.UploadHttp,()=>RecordingFolder.Find(store),Keys);
        queue.Changed+=(id,status,done)=>timer.Dispatcher.InvokeAsync(()=>{
            if(closing)return;
            if(!changing && capture==null){message=status;Paint();}
            Changed?.Invoke(id,status,done);
        });
        // The app is single-instance per profile. Recover an interrupted capture before starting the worker.
        foreach(var dir in Directory.EnumerateDirectories(store))
        {
            try
            {
                string path=Path.Combine(dir,"job.json");
                if(!File.Exists(path))
                {
                    var original=Path.Combine(dir,"capture.json");
                    if(!File.Exists(original))continue;
                    File.Copy(original,path);
                }
                var saved=JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(path));
                if(saved?.Phase!="capturing") continue;
                var audio=new FileInfo(Path.Combine(dir,RecordingFiles.Audio));
                if(!audio.Exists || audio.Length==0)continue;
                saved.Seconds=Math.Min(3600,audio.Length/8000.0);saved.Phase="queued";saved.Status="已恢复中断的录音";saved.Save(dir);
            }
            catch(Exception){message="部分本机录音需核对";}
        }
        timer.Tick+=async (_,_)=>{
            if(elapsed.Elapsed>=TimeSpan.FromMinutes(60) && !changing) await Stop();
            Paint();
            if(!settingsOpen && nextWork<=DateTimeOffset.UtcNow){nextWork=DateTimeOffset.UtcNow.AddMinutes(1);await Sync(false);}
        };
        timer.Start();
    }
    internal event Action<bool,string>? StateChanged;
    internal async Task Toggle(Window owner)
    {
        if(changing || closing || settingsOpen)return;
        if(capture!=null){await Stop();return;}
        try {
            bool needsKey=RecordingProvider.Read(store)==RecordingProvider.Gemini && Keys.List().Current.Length==0;
            if(((RecordingFolder.Selected(store)==null && RecordingFolder.Find(store)==null && RecorderOAuth.Grant()==null) || needsKey) && !Settings(owner,true))return;
        } catch(Exception ex) when(ex is RecordingIssue or JsonException){message="录音设置未能读取，请检查保存文件夹和 Gemini 钥匙。";Paint();return;}
        if(!closing)await Start();
    }
    internal void Attach(GlassTodoWindow window)
    {
        view=(GlassTodoView)window.Content;
        view.EnableRecorder(()=>Toggle(window),()=>Settings(window));
        window.Closed+=(_,_)=>view=null;
        Paint();
    }
    internal async Task Shutdown()
    {
        closing=true;timer.Stop();lifetime.Cancel();
        while(changing) await Task.Delay(25);
        if(capture!=null)await Stop();
    }
    private string Dir=>Path.Combine(store,job!.Id);
    private void Paint() { StateChanged?.Invoke(capture!=null && elapsed.IsRunning,message); view?.RecorderState(capture!=null && elapsed.IsRunning,changing,
        elapsed.Elapsed,message.Length==0?queue.Notice:message); }
    private async Task Start()
    {
        changing=true;message="正在打开麦克风";Paint();
        try
        {
            IRecordingCapture? current=null;
            current=makeCapture(()=>Application.Current.Dispatcher.InvokeAsync(async ()=>{if(!closing && ReferenceEquals(current,capture))await Stop();}));
            capture=current;
            job=new RecordingJob();Directory.CreateDirectory(Dir);
            job.Started=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));job.Save(Dir);
            Disk.Write(Path.Combine(Dir,"capture.json"),JsonSerializer.Serialize(job));
            await capture.Start(Dir);
            elapsed.Restart();message="录音中";
        }
        catch(Exception)
        {
            capture?.Dispose();capture=null;
            if(job!=null && !File.Exists(Path.Combine(Dir,RecordingFiles.Audio))){
                File.Delete(Path.Combine(Dir,"job.json"));File.Delete(Path.Combine(Dir,"capture.json"));
                if(!Directory.EnumerateFileSystemEntries(Dir).Any())Directory.Delete(Dir);
            }
            job=null;elapsed.Reset();
            message="无法录音，请检查默认麦克风、隐私权限及媒体功能包";
        }
        finally {changing=false;Paint();}
        if(closing && capture!=null)await Stop();
    }
    private async Task Stop()
    {
        if(changing || job==null || capture==null)return;
        changing=true;elapsed.Stop();Paint();
        try
        {
            try {await capture.Stop();} finally {capture.Dispose();capture=null;}
        }
        catch(Exception){message="录音已中断";}
        try
        {
            job.Seconds=elapsed.Elapsed.TotalSeconds;
            var audio=new FileInfo(Path.Combine(Dir,RecordingFiles.Audio));
            if(!audio.Exists || audio.Length==0)throw new IOException();
            job.Phase="queued";job.Status="已存本机 · 等待同步";job.Save(Dir);message=job.Status;Changed?.Invoke(job.Id,message,false);
        }
        catch(Exception){message="录音未完整写入，请检查本机存储";}
        finally {job=null;changing=false;elapsed.Reset();Paint();}
        if(!closing)await Sync(false);
    }
    private async Task Sync(bool retry,string? id=null)
    {
        try {await Task.Run(async ()=>{await recheckGate.WaitAsync(lifetime.Token);try{await Keys.RecheckSaved(lifetime.Token);}finally{recheckGate.Release();}await queue.Run(retry,lifetime.Token,id);});if(!changing && capture==null)message=queue.Notice;}
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
        catch(Exception){message="本机队列需核对";}
        Paint();
    }
    internal bool Settings(Window owner,bool onboarding=false)
    {
        if(settingsOpen)return false;
        settingsOpen=true;
        try
        {
            var dialog=new RecorderSettings(store,queue.Notice,()=>_=Sync(false),Keys);
            if(owner.IsVisible)dialog.Owner=owner;else dialog.WindowStartupLocation=WindowStartupLocation.CenterScreen;
            dialog.ShowDialog();
            if(dialog.Retry || dialog.Changed)_=Sync(dialog.Retry);
            if(dialog.StartRequested && !onboarding && capture==null && !changing)_=Start();
            return dialog.StartRequested;
        }
        catch(Exception){message="暂时无法打开录音设置";Paint();return false;}
        finally {settingsOpen=false;}
    }
}
#endif
