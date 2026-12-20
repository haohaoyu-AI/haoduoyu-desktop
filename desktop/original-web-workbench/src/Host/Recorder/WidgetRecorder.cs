#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Haoduoyu.NativeSticky;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed partial class WidgetRecorder
{
    private readonly string store;
    private readonly RecordingQueue queue;
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    private readonly CancellationTokenSource lifetime=new();
    private readonly Stopwatch elapsed=new();
    private IRecordingCapture? capture;
    private readonly Func<Action,IRecordingCapture> makeCapture;
    private RecordingJob? job;
    private GlassTodoView? view;
    private bool changing,closing,settingsOpen,explaining;
    private DateTimeOffset nextWork;
    private readonly TimeSpan limit=TimeSpan.FromMinutes(60);
    private string message="";
    internal event Action<string,string,bool>? Changed;
    internal TimeSpan Elapsed=>elapsed.Elapsed;
    internal bool IsRecording=>elapsed.IsRunning;
    internal RecordingKeys Keys {get;}
    internal string Store => store;
    internal RecordingReporter Reporter => queue.Reporter;
    internal bool Changing=>changing || speaking;
    internal event Action<string>? ClassificationRequested;
    // 只记住录后默认选项。
    private string? lastMode;
    internal string LastMode
    {
        get{
            if(lastMode!=null)return lastMode;
            try{
                var path=Path.Combine(store,"recording-mode.txt");
                var saved=File.Exists(path)?File.ReadAllText(path).Trim():"";
                return lastMode=saved=="long"?"long":"diary";
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return "diary";}
        }
        private set{
            if(lastMode==value)return;
            lastMode=value;
            try{Disk.Write(Path.Combine(store,"recording-mode.txt"),value);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        }
    }
    internal void SelectMode(string mode)
    {
        if(changing || closing || capture!=null || !RecordingModes.Known(mode) || LastMode==mode)return;
        LastMode=mode;
        Paint();
    }

    internal async Task<string?> Delete(string id,bool includeDrive){
        using var work=LocalWork();
        var warning=await queue.Delete(id,includeDrive,work.Token);
        work.Token.ThrowIfCancellationRequested();
        if(!changing && capture==null){message=queue.Notice;Paint();}
        // 已经报给网站录音库的，趁现在把网站那条也放进「最近删除」。
        if(!closing)_=Sync(false);
        return warning;
    }
    internal void Resume()=>_=Sync(false);
    private CancellationTokenSource? session,access;
    private RecorderSettings? settingsDialog;
    private CancellationTokenSource LocalWork()
    {
        if(access==null)throw new RecordingIssue("请先确认当前录音账号。");
        return CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,access.Token);
    }
    internal void Unlock(RecordingIdentity identity)
    {
        if(Reporter.Identity==identity)return;
        PauseForLogin();
        Reporter.Identity=identity;
        access=new();
        message="可以录音";RefreshSpeechRetry();
        RecoverInterrupted(identity);
        Paint();
    }
    internal void PauseForLogin()
    {
        session?.Cancel();
        session=null;
        view?.ShowSpeechRetry(false);
        access?.Cancel();
        access=null;
        Reporter.Identity=RecordingIdentity.Locked;
        settingsDialog?.Close();
        if(capture!=null && !changing)_=Stop();
        message="请先确认录音账号";
        Paint();
    }
    internal void ResumeAfterLogin()
    {
        if(access==null)return;
        session??=new();
        nextWork=DateTimeOffset.UtcNow.AddMinutes(1);
        _=Sync(false,afterLogin:true);
    }
    internal Task Retry(string id) => Sync(true,id);
    internal WidgetRecorder(string root, Func<Action,IRecordingCapture>? captureFactory=null,System.Net.Http.HttpClient? modelHttp=null)
    {
        makeCapture=captureFactory??(interrupted=>new MicrophoneCapture(interrupted));
        store=Path.Combine(root,"WidgetRecordings");
        Directory.CreateDirectory(store);
        Keys=new RecordingKeys(store,modelHttp??RecorderOAuth.Http);
        queue=new(store,modelHttp??RecorderOAuth.Http,async cancel=>RecorderOAuth.Grant() is {} grant ?
            await RecorderOAuth.Access(grant,cancel) : null,
            System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable,RecorderOAuth.UploadHttp,owner=>RecordingFolder.Selected(store,owner));
        Reporter.Identity=RecordingIdentity.Locked;
        queue.Changed+=(id,status,done)=>timer.Dispatcher.InvokeAsync(()=>{
            if(closing || access==null)return;
            try{new RecordingLibrary(store,Reporter.Identity).Read(id);}
            catch(Exception){return;}
            if(!changing && capture==null){message=status;Paint();}
            Changed?.Invoke(id,status,done);
        });
        timer.Tick+=async (_,_)=>{
            if(elapsed.Elapsed>=limit && !changing) await Stop();
            if(elapsed.IsRunning)ScheduleClockTick();
            Paint();
            if(!settingsOpen && nextWork<=DateTimeOffset.UtcNow){nextWork=DateTimeOffset.UtcNow.AddMinutes(1);await Sync(false);}
        };
        timer.Start();
    }
    // The idle timer starts with the window, independently of each capture. A tick at
    // 0.99 s followed by one at 2.01 s used to skip 00:01. Aim just past the next
    // stopwatch boundary and recompute each time so dispatcher jitter cannot accumulate.
    private void ScheduleClockTick() => timer.Interval=TimeSpan.FromMilliseconds(1020-elapsed.ElapsedMilliseconds%1000);

    private void RecoverInterrupted(RecordingIdentity identity)
    {
        // The app is single-instance per profile. Recover an interrupted capture before starting the worker.
        foreach(var dir in Directory.EnumerateDirectories(store))
        {
            try
            {
                string path=Path.Combine(dir,"job.json");
                if(!File.Exists(path))path=Path.Combine(dir,"capture.json");
                if(!File.Exists(path))continue;
                var saved=RecordingJob.Read(path);
                if(saved?.Phase!="capturing" || saved.Id==job?.Id || !identity.Owns(saved))continue;
                var audio=new FileInfo(Path.Combine(dir,RecordingFiles.Audio));
                if(!audio.Exists || audio.Length==0)continue;
                saved.Seconds=Math.Min(RecordingModes.Minutes(saved.Mode)*60,audio.Length/8000.0);
                if(saved.NeedsClassification)saved.AwaitChoice();
                else {saved.Phase="queued";saved.Status="已恢复中断的录音";}
                saved.Save(dir);
            }
            catch(Exception){message="部分本机录音需核对";}
        }
    }
    internal event Action<bool,string>? StateChanged;
    internal async Task Toggle(Window owner)
    {
        if(speaking || changing || closing || explaining)return;
        if(capture!=null){await Stop();return;}
        if(!settingsOpen && access!=null)await StartExplained(owner);
    }
    internal async Task Classify(string id,string mode,bool yesterday,string title)
    {
        using var work=LocalWork();
        await queue.Classify(id,mode,yesterday,title,work.Token);
        work.Token.ThrowIfCancellationRequested();
        SelectMode(mode);
        _=Sync(false,id);
    }
    private async Task StartExplained(Window owner)
    {
        if(await Start() is not {} problem || closing || explaining)return;
        explaining=true;
        try
        {
            var dialog=new RecordingProblemWindow(problem);
            if(owner.IsVisible){dialog.Owner=owner;dialog.WindowStartupLocation=WindowStartupLocation.CenterOwner;}
            else dialog.WindowStartupLocation=WindowStartupLocation.CenterScreen;
            dialog.ShowDialog();
        }
        catch(Exception){/* 说明窗口打不开时，挂件顶栏和按钮提示里仍写着原因。 */}
        finally{explaining=false;}
    }
    internal void Attach(GlassTodoWindow window)
    {
        view=(GlassTodoView)window.Content;
        view.EnableRecorder(()=>Toggle(window),()=>Settings(window),
            release=>Speak(release),()=>Speak(null));
        RefreshSpeechRetry();
        window.Closed+=(_,_)=>view=null;
        Paint();
    }
    internal async Task Shutdown()
    {
        closing=true;timer.Stop();lifetime.Cancel();
        while(changing || speaking) await Task.Delay(25);
        if(capture!=null)await Stop();
    }
    private string Dir=>Path.Combine(store,job!.Id);
    private void Paint() { StateChanged?.Invoke(capture!=null && elapsed.IsRunning,message); view?.RecorderState(capture!=null && elapsed.IsRunning,changing || speaking,
        elapsed.Elapsed,message.Length==0?queue.Notice:message); }
    private async Task<RecordingStartProblem?> Start()
    {
        var startedBy=access;
        changing=true;message="正在打开麦克风";Paint();
        RecordingStartProblem? problem=null;
        bool opening=false;
        try
        {
            IRecordingCapture? current=null;
            current=makeCapture(()=>Application.Current.Dispatcher.InvokeAsync(async ()=>{if(!closing && ReferenceEquals(current,capture))await Stop();}));
            capture=current;
            job=new RecordingJob{Scope=Reporter.Scope,RecordingScope=Reporter.Identity!.Owner};Directory.CreateDirectory(Dir);
            job.Started=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
            job.NeedsClassification=true;
            job.PreferredMode=LastMode;
            job.Save(Dir);
            Disk.Write(Path.Combine(Dir,"capture.json"),JsonSerializer.Serialize(job));
            opening=true;
            await capture.Start(Dir);
            elapsed.Restart();ScheduleClockTick();message="录音中";
        }
        catch(Exception error)
        {
            problem=RecordingStartProblem.From(error,opening);
            Discard();
            message=problem.Short;
            Remember(problem,error);
        }
        finally {changing=false;Paint();}
        if(startedBy!=access && capture!=null)await Stop();
        if(closing && capture!=null)await Stop();
        return problem;
    }
    /// <summary>没录成时收拾这一条：放掉麦克风，删掉还没录进声音的文件夹。收拾不掉也不影响下次录。</summary>
    private void Discard()
    {
        try{capture?.Dispose();}
        catch(Exception){/* 麦克风本来就没打开。 */}
        capture=null;
        try{
            if(job!=null && !File.Exists(Path.Combine(Dir,RecordingFiles.Audio))){
                File.Delete(Path.Combine(Dir,"job.json"));File.Delete(Path.Combine(Dir,"capture.json"));
                if(!Directory.EnumerateFileSystemEntries(Dir).Any())Directory.Delete(Dir);
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        job=null;elapsed.Reset();
    }
    /// <summary>把最近一次没录成的原因和 Windows 原本的报错记在录音文件夹的 last-start-error.txt，排查时看。</summary>
    private void Remember(RecordingStartProblem problem,Exception error)
    {
        try{
            Disk.Write(Path.Combine(store,"last-start-error.txt"),
                $"{DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm:ss}（北京时间）{problem.Short}，错误码 {problem.Code}\n{error}\n");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
    }
    private async Task Stop()
    {
        if(changing || job==null || capture==null)return;
        var startedBy=access;
        changing=true;elapsed.Stop();timer.Interval=TimeSpan.FromSeconds(1);message="正在保存原音";Paint();
        string? savedId=null;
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
            job.AwaitChoice();
            job.Save(Dir);
            message=job.Status;
            if(startedBy==access && access!=null && Reporter.Owns(job))savedId=job.Id;
        }
        catch(Exception){message="录音未完整写入，请检查本机存储";}
        finally {job=null;changing=false;elapsed.Reset();Paint();}
        if(!closing && savedId!=null){
            Changed?.Invoke(savedId,message,false);
            ClassificationRequested?.Invoke(savedId);
        }
    }
    private async Task Sync(bool retry,string? id=null,bool afterLogin=false)
    {
        if(session==null || closing)return;
        using var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,session.Token);
        try {await Task.Run(()=>queue.Run(retry,work.Token,id,afterLogin));work.Token.ThrowIfCancellationRequested();if(!changing && capture==null)message=queue.Notice;}
        catch(OperationCanceledException) when(work.IsCancellationRequested){}
        catch(Exception){message="本机队列需核对";}
        Paint();
    }
    internal void Settings(Window owner)
    {
        if(settingsOpen || access==null)return;
        settingsOpen=true;
        try
        {
            var dialog=settingsDialog=new RecorderSettings(store,message,()=>_=Sync(false),Keys,Reporter.Identity!);
            if(owner.IsVisible)dialog.Owner=owner;else dialog.WindowStartupLocation=WindowStartupLocation.CenterScreen;
            dialog.ShowDialog();
            if(dialog.Retry || dialog.Changed)_=Sync(dialog.Retry);
        }
        catch(Exception){message="暂时无法打开录音设置";Paint();}
        finally {settingsOpen=false;settingsDialog=null;}
    }
}
#endif
