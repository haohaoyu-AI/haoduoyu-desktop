#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Haoduoyu.NativeSticky;

namespace Haoduoyu.OriginalUi.Recorder;

/// <summary>录音页「录一段」里选的模式。日记可以算进昨天；长录音可以先起名字。</summary>
internal sealed record RecordingChoice(string Mode,bool Yesterday=false,string Title="");

internal sealed class WidgetRecorder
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
    private TimeSpan limit=TimeSpan.FromMinutes(60);
    private string message="";
    internal event Action<string,string,bool>? Changed;
    internal TimeSpan Elapsed=>elapsed.Elapsed;
    internal bool IsRecording=>elapsed.IsRunning;
    internal RecordingKeys Keys {get;}
    internal string Store => store;
    internal RecordingReporter Reporter => queue.Reporter;
    /// <summary>正在录的这一条的模式和上限；没在录时为空。</summary>
    internal string RecordingMode => capture!=null ? job?.Mode ?? "" : "";
    internal TimeSpan Limit => limit;
    /// <summary>右上角麦克风、挂件和快捷键一点就录，用录音页上次选的模式；第一次是随手记。</summary>
    private string? lastMode;
    internal string LastMode
    {
        get{
            if(lastMode!=null)return lastMode;
            try{
                var path=Path.Combine(store,"recording-mode.txt");
                var saved=File.Exists(path)?File.ReadAllText(path).Trim():"";
                return lastMode=RecordingModes.Known(saved)?saved:"note";
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return "note";}
        }
        private set{
            if(lastMode==value)return;
            lastMode=value;
            try{Disk.Write(Path.Combine(store,"recording-mode.txt"),value);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        }
    }
    internal event Action<string>? ModeChanged;
    internal void SelectMode(string mode)
    {
        if(changing || closing || capture!=null || !RecordingModes.Known(mode) || LastMode==mode)return;
        LastMode=mode;
        ModeChanged?.Invoke(mode);
        Paint();
    }

    internal async Task<string?> Delete(string id,bool includeDrive){
        var warning=await queue.Delete(id,includeDrive,lifetime.Token);
        if(!changing && capture==null){message=queue.Notice;Paint();}
        // 已经报给网站录音库的，趁现在把网站那条也放进「最近删除」。
        if(!closing)_=Sync(false);
        return warning;
    }
    internal bool OtherWorkspace {get;set;}
    internal void Resume()=>_=Sync(false);
    private CancellationTokenSource? session=new();
    internal void PauseForLogin()
    {
        session?.Cancel();
        session=null;
    }
    internal void ResumeAfterLogin()
    {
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
            System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable,RecorderOAuth.UploadHttp,()=>RecordingFolder.Find(store));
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
                saved.Seconds=Math.Min(RecordingModes.Minutes(saved.Mode)*60,audio.Length/8000.0);saved.Phase="queued";saved.Status="已恢复中断的录音";saved.Save(dir);
            }
            catch(Exception){message="部分本机录音需核对";}
        }
        timer.Tick+=async (_,_)=>{
            if(elapsed.Elapsed>=limit && !changing) await Stop();
            Paint();
            if(!settingsOpen && nextWork<=DateTimeOffset.UtcNow){nextWork=DateTimeOffset.UtcNow.AddMinutes(1);await Sync(false);}
        };
        timer.Start();
    }
    internal event Action<bool,string>? StateChanged;
    internal async Task Toggle(Window owner)
    {
        if(changing || closing || settingsOpen || explaining)return;
        if(capture!=null){await Stop();return;}
        await Begin(owner,new RecordingChoice(LastMode));
    }
    /// <summary>录音页选好模式后开始录。正在录时不做任何事，免得误停。</summary>
    internal async Task Begin(Window owner,RecordingChoice choice)
    {
        if(changing || closing || settingsOpen || explaining || capture!=null || !RecordingModes.Known(choice.Mode))return;
        if(OtherWorkspace){message="请登录原工作区再录音";Paint();return;}
        SelectMode(choice.Mode);
        try {
            if((RecordingFolder.Selected(store)==null && RecordingFolder.Find(store)==null && RecorderOAuth.Grant()==null) && !Settings(owner,true))return;
        } catch(Exception ex) when(ex is RecordingIssue or JsonException){message="录音设置未能读取，请检查保存文件夹。";Paint();return;}
        if(!closing)await StartExplained(owner,choice);
    }
    /// <summary>
    /// 开始录音。麦克风打不开时，挂件顶栏写一句放得下的短话，同时弹出说明窗口写全原因和下一步，
    /// 能直接打开对应的 Windows 设置页。快捷键、挂件、右上角麦克风和录音页都走这里。
    /// </summary>
    private async Task StartExplained(Window owner,RecordingChoice choice)
    {
        if(await Start(choice) is not {} problem || closing || explaining)return;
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
            ()=>SelectMode(LastMode switch {"note"=>"diary","diary"=>"long",_=>"note"}));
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
        elapsed.Elapsed,message.Length==0?queue.Notice:message,RecordingModes.Label(LastMode)); }
    private async Task<RecordingStartProblem?> Start(RecordingChoice choice)
    {
        changing=true;message="正在打开麦克风";Paint();
        RecordingStartProblem? problem=null;
        bool opening=false;
        try
        {
            IRecordingCapture? current=null;
            current=makeCapture(()=>Application.Current.Dispatcher.InvokeAsync(async ()=>{if(!closing && ReferenceEquals(current,capture))await Stop();}));
            capture=current;
            job=new RecordingJob();Directory.CreateDirectory(Dir);
            job.Started=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
            // 算进哪天按开始录的北京时间；日记点了「昨天」就记在前一天。
            bool yesterday=choice.Mode=="diary" && choice.Yesterday;
            job.Mode=choice.Mode;
            job.BusinessDay=(yesterday?job.Started.AddDays(-1):job.Started).ToString("yyyy-MM-dd");
            job.DayBasis=yesterday?"manual":"recording";
            job.Title=choice.Mode=="long"?RecordingReporter.Clip(choice.Title,40):"";
            limit=TimeSpan.FromMinutes(RecordingModes.Minutes(choice.Mode));
            job.Save(Dir);
            Disk.Write(Path.Combine(Dir,"capture.json"),JsonSerializer.Serialize(job));
            opening=true;
            await capture.Start(Dir);
            elapsed.Restart();message="录音中";
        }
        catch(Exception error)
        {
            problem=RecordingStartProblem.From(error,opening);
            Discard();
            message=problem.Short;
            Remember(problem,error);
        }
        finally {changing=false;Paint();}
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
    private async Task Sync(bool retry,string? id=null,bool afterLogin=false)
    {
        if(session==null || closing)return;
        using var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,session.Token);
        try {await Task.Run(()=>queue.Run(retry,work.Token,id,afterLogin));if(!changing && capture==null)message=queue.Notice;}
        catch(OperationCanceledException) when(work.IsCancellationRequested){}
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
            if(dialog.StartRequested && !onboarding && capture==null && !changing)_=StartExplained(owner,new RecordingChoice(LastMode));
            return dialog.StartRequested;
        }
        catch(Exception){message="暂时无法打开录音设置";Paint();return false;}
        finally {settingsOpen=false;}
    }
}
#endif
