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
    // 音量条单独走得快一点，读不到音量也不影响录音和计时。
    private readonly DispatcherTimer levelTimer=new(){Interval=TimeSpan.FromMilliseconds(150)};
    private IRecordingCapture? capture;
    private readonly Func<Action,IRecordingCapture> makeCapture;
    private RecordingJob? job;
    private GlassTodoView? view;
    private bool changing,closing,settingsOpen,explaining;
    // live：这段录音开着，暂停也算。paused：暂停中，文件还开着，计时停住。
    private bool live,paused;
    // 正在打开、暂停或继续麦克风时来了停止的理由，先记下，忙完马上停。
    private string? stopReason;
    private int hintStage;
    private DateTimeOffset nextWork;
    private string message="";
    internal event Action<string,string,bool>? Changed;
    internal TimeSpan Elapsed=>elapsed.Elapsed;
    internal bool IsRecording=>live;
    internal bool IsPaused=>live && paused;
    /// <summary>录音中要让主人知道的时长限制，没有就是空的。</summary>
    internal string Hint=>live?RecordingLimits.Hint(elapsed.Elapsed):"";
    /// <summary>音量条的长度（0 到 1）。没在录、暂停或读不到音量时为 null。</summary>
    internal double? Level=>live && !paused && capture?.Level is {} peak?RecordingLimits.Meter(peak):null;
    internal event Action? LevelChanged;
    /// <summary>快到时长限制，或录音不是主人自己停的。</summary>
    internal event Action<string>? Noticed;
    internal event Action? ManageKeysRequested;
    internal RecordingKeys Keys {get;}
    internal string Store => store;
    internal System.Net.Http.HttpClient WebsiteHttp {get;}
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
        PauseForLogin(keepRecording:true);
        Reporter.Identity=identity;
        access=new();
        ConfirmOwner(identity.Owner);
        if(!changing)message=capture==null?"可以录音":paused?"已暂停":"录音中";
        RefreshSpeechRetry();
        RecoverInterrupted(identity);
        Paint();
    }
    /// <summary>刷新页面时接着录。核对出来换了账号才停，原音归开录时的账号。</summary>
    internal void ConfirmOwner(string owner)
    {
        if(capture!=null && job?.RecordingScope!=owner)EndRecording("换了账号，录音已停止并存在本机，归原来的账号");
    }
    /// <summary>
    /// 账号没核实之前，不读本机录音，也不上传。keepRecording：页面刷新、断网或网页崩溃，账号多半没变，
    /// 正在录的接着往本机录，等 Unlock 核对；确定退出登录时不留，停下来存在开录时的账号名下。
    /// </summary>
    internal void PauseForLogin(bool keepRecording=false)
    {
        session?.Cancel();
        session=null;
        view?.ShowSpeechRetry([]);
        access?.Cancel();
        access=null;
        Reporter.Identity=RecordingIdentity.Locked;
        settingsDialog?.Close();
        if(capture==null)message="请先确认录音账号";
        else if(!keepRecording)EndRecording("登录状态变了，录音已停止并存在本机，归原来的账号");
        Paint();
    }
    private void EndRecording(string reason)
    {
        if(capture==null)return;
        if(changing)stopReason=reason;
        else _=Stop(reason);
    }
    internal void ResumeAfterLogin()
    {
        if(access==null)return;
        session??=new();
        nextWork=DateTimeOffset.UtcNow.AddMinutes(1);
        _=Sync(false,afterLogin:true);
    }
    internal Task Retry(string id) => Sync(true,id);
    internal bool Connected=>session!=null;
    internal string? Active=>queue.Active;
    internal WidgetRecorder(string root, Func<Action,IRecordingCapture>? captureFactory=null,System.Net.Http.HttpClient? modelHttp=null)
    {
        makeCapture=captureFactory??(interrupted=>new MicrophoneCapture(interrupted));
        store=Path.Combine(root,"WidgetRecordings");
        Directory.CreateDirectory(store);
        WebsiteHttp=modelHttp??RecorderOAuth.Http;
        Keys=new RecordingKeys(store,WebsiteHttp);
        queue=new(store,WebsiteHttp,async cancel=>RecorderOAuth.Grant() is {} grant ?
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
            if(live && !paused){
                if(elapsed.Elapsed>=RecordingLimits.Whole && !changing)await Stop(RecordingLimits.WholeReached);
                else{ScheduleClockTick();RemindLimit();}
            }
            Paint();
            if(!settingsOpen && nextWork<=DateTimeOffset.UtcNow){nextWork=DateTimeOffset.UtcNow.AddMinutes(1);await Sync(false);}
        };
        timer.Start();
        levelTimer.Tick+=(_,_)=>{view?.RecorderLevel(Level);LevelChanged?.Invoke();};
    }
    private void RemindLimit()
    {
        int stage=RecordingLimits.Stage(elapsed.Elapsed);
        if(stage<=hintStage)return;
        hintStage=stage;
        Noticed?.Invoke(RecordingLimits.Hint(elapsed.Elapsed));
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
    /// <summary>暂停或继续。写的还是同一个文件，暂停的时间不算进时长，也不占 60 分钟的上限。</summary>
    internal async Task TogglePause()
    {
        if(!live || changing || closing || capture is not {} current)return;
        changing=true;Paint();
        try
        {
            if(paused){
                await current.Resume().WaitAsync(TimeSpan.FromSeconds(5));
                paused=false;elapsed.Start();ScheduleClockTick();message="录音中";
            }else{
                elapsed.Stop();
                await current.Pause().WaitAsync(TimeSpan.FromSeconds(5));
                paused=true;timer.Interval=TimeSpan.FromSeconds(1);message="已暂停";
            }
        }
        catch(Exception error)
        {
            // 说不清麦克风现在是什么状态时，先把已经录到的存好，不让主人以为还在录。
            if(paused)stopReason??="没能接着录，前面录到的已存在本机";
            else if(error is TimeoutException)stopReason??="暂停没有回应，录音已停止，录到的已存在本机";
            else if(stopReason==null){elapsed.Start();ScheduleClockTick();Noticed?.Invoke("暂停没成功，录音还在继续");}
        }
        finally{changing=false;Paint();}
        await FinishDeferred();
    }
    private async Task FinishDeferred()
    {
        if(capture!=null && (stopReason!=null || closing))await Stop(stopReason);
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
            if(owner.IsVisible && owner.WindowState!=WindowState.Minimized){dialog.Owner=owner;dialog.WindowStartupLocation=WindowStartupLocation.CenterOwner;}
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
            release=>Speak(release),id=>Speak(null,id),TogglePause);
        RefreshSpeechRetry();
        window.Closed+=(_,_)=>view=null;
        Paint();
    }
    internal async Task Shutdown()
    {
        closing=true;timer.Stop();levelTimer.Stop();lifetime.Cancel();
        while(changing || speaking) await Task.Delay(25);
        if(capture!=null)await Stop();
    }
    private string Dir=>Path.Combine(store,job!.Id);
    private void Paint() { StateChanged?.Invoke(live,message); view?.RecorderState(live,changing || speaking,
        elapsed.Elapsed,message.Length==0?queue.Notice:message,paused,Hint); }
    private async Task<RecordingStartProblem?> Start()
    {
        changing=true;stopReason=null;hintStage=0;message="正在打开麦克风";Paint();
        RecordingStartProblem? problem=null;
        bool opening=false;
        try
        {
            IRecordingCapture? current=null;
            current=makeCapture(()=>Application.Current.Dispatcher.InvokeAsync(()=>{
                if(!closing && ReferenceEquals(current,capture))EndRecording("麦克风断开或录不下去了，录音已停止，录到的已存在本机");
            }));
            capture=current;
            job=new RecordingJob{AutoTranscribe=true,Scope=Reporter.Scope,RecordingScope=Reporter.Identity!.Owner};Directory.CreateDirectory(Dir);
            job.Started=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
            job.NeedsClassification=true;
            job.PreferredMode=LastMode;
            job.Save(Dir);
            Disk.Write(Path.Combine(Dir,"capture.json"),JsonSerializer.Serialize(job));
            opening=true;
            await capture.Start(Dir);
            elapsed.Restart();live=true;paused=false;ScheduleClockTick();levelTimer.Start();message="录音中";
        }
        catch(Exception error)
        {
            problem=RecordingStartProblem.From(error,opening);
            Discard();
            message=problem.Short;
            Remember(problem,error);
        }
        finally {changing=false;Paint();}
        await FinishDeferred();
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
        job=null;live=false;stopReason=null;elapsed.Reset();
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
    /// <summary>停下并存好。reason 不为空时不是主人自己停的，要说清楚为什么停。</summary>
    private async Task Stop(string? reason=null)
    {
        if(changing || job is not {} finished || capture==null)return;
        changing=true;live=paused=false;stopReason=null;
        elapsed.Stop();levelTimer.Stop();timer.Interval=TimeSpan.FromSeconds(1);message="正在保存原音";Paint();
        bool saved=false;
        try
        {
            try {await capture.Stop();} finally {capture.Dispose();capture=null;}
        }
        catch(Exception){message="录音已中断";}
        try
        {
            finished.Seconds=elapsed.Elapsed.TotalSeconds;
            var audio=new FileInfo(Path.Combine(Dir,RecordingFiles.Audio));
            if(!audio.Exists || audio.Length==0)throw new IOException();
            finished.AwaitChoice();
            finished.Save(Dir);
            message=finished.Status;
            saved=true;
        }
        catch(Exception){message="录音未完整写入，请检查本机存储";}
        finally {job=null;changing=false;stopReason=null;elapsed.Reset();Paint();}
        if(!saved)Noticed?.Invoke("录音没有完整存下来，请检查这台电脑的剩余空间");
        else if(reason!=null)Noticed?.Invoke(reason);
        if(closing || !saved)return;
        if(access!=null && Reporter.Owns(finished))Changed?.Invoke(finished.Id,message,false);
        // 账号还没核实时也交给窗口记着，核对是同一个账号后再问存到哪里。
        ClassificationRequested?.Invoke(finished.Id);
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
            if(dialog.ManageKeys)ManageKeysRequested?.Invoke();
        }
        catch(Exception){message="暂时无法打开录音设置";Paint();}
        finally {settingsOpen=false;settingsDialog=null;}
    }
}
#endif
