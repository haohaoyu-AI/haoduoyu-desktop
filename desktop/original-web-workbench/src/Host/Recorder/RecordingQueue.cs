using System.IO;
using Haoduoyu.OriginalUi.Policy;
using System.Net.Http;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed class RecordingQueue(string store,HttpClient http,Func<CancellationToken,Task<string?>> accessToken,
    Func<bool> online,HttpClient? uploadHttp=null, Func<string,string?>? syncFolder=null)
{
    private readonly SemaphoreSlim gate=new(1);
    internal RecordingReporter Reporter { get; }=new(store,http);
    internal string Notice { get; private set; }="可以录音";
    internal event Action<string,string,bool>? Changed;
    /// <summary>此刻真的在处理的那一条。存盘的「转写中」可能是上次中断留下的，不能当作还在转。</summary>
    internal volatile string? Active;
    private void Report(RecordingJob job,string dir,string status,bool complete=false)
    {
        Notice=status;
        job.Status=status;
        job.Save(dir);
        Changed?.Invoke(job.Id,status,complete);
    }
    internal static void CredentialsChanged(string store,string provider) =>
        Disk.Write(Path.Combine(store,provider+".version"),Guid.NewGuid().ToString("N"));

    internal async Task Classify(string id,string mode,bool yesterday,string title,CancellationToken cancel)
    {
        await gate.WaitAsync(cancel);
        try{
            cancel.ThrowIfCancellationRequested();
            var library=new RecordingLibrary(store,Reporter.Identity);
            var dir=library.DirectoryFor(id);
            FileSystemTrust.RejectLinksInExistingPath(dir);
            var job=library.Read(id);
            if(job.Phase!="unclassified" || !job.NeedsClassification || !Reporter.Owns(job))
                throw new RecordingIssue("请核对录音和当前工作区。");
            if(!RecordingModes.Known(mode) || (mode!="long" && job.Seconds>RecordingModes.Minutes(mode)*60))
                throw new RecordingIssue("请选择适合这段时长的分类。");
            var day=job.Started.ToOffset(TimeSpan.FromHours(8));
            bool previous=mode=="diary" && yesterday;
            job.Mode=mode;
            job.BusinessDay=(previous?day.AddDays(-1):day).ToString("yyyy-MM-dd");
            job.DayBasis=previous?"manual":"recording";
            job.Title=mode=="long"?RecordingReporter.Clip(title,40):"";
            job.NeedsClassification=false;
            job.Phase="queued";
            job.Paused=false;
            cancel.ThrowIfCancellationRequested();
            Report(job,dir,"已存本机 · 等待同步");
        }
        finally{gate.Release();}
    }

    internal async Task<string?> Delete(string id,bool includeDrive,CancellationToken cancel)
    {
        await gate.WaitAsync(cancel);
        try{
            cancel.ThrowIfCancellationRequested();
            var library=new RecordingLibrary(store,Reporter.Identity);
            var local=library.DirectoryFor(id);
            FileSystemTrust.RejectLinksInExistingPath(local);
            var job=library.Read(id);
            if(!Reporter.Owns(job))throw new RecordingIssue("请核对录音和当前账号。");
            if(job.Phase=="capturing")throw new RecordingIssue("请先停止录音");
            var tombstone=Path.Combine(store,"removed",id);
            FileSystemTrust.RejectLinksInExistingPath(tombstone);
            Directory.CreateDirectory(Path.GetDirectoryName(tombstone)!);
            // All recorder cache files are direct children of the job folder.
            foreach(var entry in Directory.EnumerateFileSystemEntries(local)){
                FileSystemTrust.RejectLinksInExistingPath(entry);
                if((File.GetAttributes(entry)&(FileAttributes.Directory|FileAttributes.ReadOnly))!=0)
                    throw new RecordingIssue("本机录音文件夹里有额外目录或只读文件，请先检查。");
                using var probe=File.Open(entry,FileMode.Open,FileAccess.Read,FileShare.None);
            }
            cancel.ThrowIfCancellationRequested();
            Directory.Move(local,tombstone);
            try{Directory.Delete(tombstone,true);}
            catch{if(Directory.Exists(tombstone))Directory.Move(tombstone,local);throw;}
            try{Reporter.Remember(job);}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
            Notice=library.List().FirstOrDefault(r=>r.Failed)?.Status??"可以录音";
            if(!includeDrive)return null;
            try{
                if(job.SyncRoot.Length>0)RecordingFolder.Delete(job);
                else if(job.DriveIds.ContainsKey(id)){
                    var token=await accessToken(cancel)??throw new RecordingIssue("无法连接原先的云端硬盘账号");
                    await new RecordingDrive(http,token,store).Trash(job,cancel);
                }
                return null;
            }catch(Exception){return "电脑上的已删除。云端硬盘里那份没删成，请到云端硬盘核对。";}
        }finally{gate.Release();}
    }

    private string Version(string provider)
    {
        string path=Path.Combine(store,provider+".version");
        return File.Exists(path)?File.ReadAllText(path):"";
    }
    internal async Task Run(bool retry,CancellationToken cancel,string? onlyId=null,bool afterLogin=false)
    {
        if(afterLogin || retry || onlyId!=null) await gate.WaitAsync(cancel);
        else if(!await gate.WaitAsync(0,cancel)) return;
        try
        {
            if(afterLogin)Reporter.ResetLogin();
            foreach(string dir in Directory.EnumerateDirectories(store).Order())
            {
                cancel.ThrowIfCancellationRequested();
                if(onlyId!=null && Path.GetFileName(dir)!=onlyId) continue;
                string path=Path.Combine(dir,"job.json");
                if(!File.Exists(path)) continue;
                RecordingJob job;
                try {job=RecordingJob.Read(path)!;}
                catch(JsonException){Notice="本机任务需核对";continue;}
                if(!Reporter.Owns(job) || job.NeedsClassification || job.Phase is "done" or "capturing" or "unclassified") continue;

                if(afterLogin && job.Status==RecordingWebsite.LoginRequired)job.RetryAfter=default;
                var driveVersion=Version("Drive");
                var geminiVersion=Version("Gemini");
                // Jobs created by the first preview only carried a generic status.
                string credential=job.Credential.Length!=0?job.Credential:job.Status switch {
                    "Drive 授权失效或暂不可用" or "请检查 Drive 授权和容量"=>"Drive",
                    "请检查 Gemini 密钥和 API 限制"=>"Gemini",
                    _=>""};
                string version=credential=="Drive"?driveVersion:geminiVersion;
                if(job.Paused && !job.Blocked && credential!="" && (credential=="Gemini" || version!=job.CredentialVersion || credential=="Drive" && syncFolder?.Invoke(job.RecordingScope!)!=null))
                {
                    job.CredentialVersion=version;job.Paused=false;job.RetryAfter=default;job.Save(dir);
                }
                if(job.Paused && job.Attempts>=5 && job.Status is ("已存本机 · 等待网络恢复" or "其他窗口正在归档录音" or "Drive 暂不可用" or "等待核对上传结果" or "Gemini 限流或暂不可用"))
                    job.Paused=false;
                if(job.Status.StartsWith("Gemini 配额受限"))job.RetryAfter=default;
                if(job.Status==RecordingFolder.Waiting && job.SyncRoot.Length>0 && Directory.Exists(job.SyncRoot))job.RetryAfter=default;
                if(retry && onlyId==job.Id && job.Blocked){
                    job.Blocked=false;
                    job.ModelCalls=0;
                }
                if(retry && onlyId==job.Id)job.RetryAfter=default;
                if(job.Blocked || job.Paused && !retry || !retry && job.RetryAfter>DateTimeOffset.UtcNow) continue;
                // 只差归档的，等主人选好文件夹再动，不重新转写。
                if(job.Unfiled && job.SyncRoot.Length==0 && syncFolder!=null && syncFolder(job.RecordingScope!)==null)continue;
                if(!online() && syncFolder==null){Report(job,dir,"已存本机 · 等待联网");continue;}
                Active=job.Id;
                try
                {
                    bool oldUpload=job.DriveIds.Count>0 && job.SyncRoot.Length==0;
                    var folder=oldUpload?null:job.SyncRoot.Length==0?syncFolder?.Invoke(job.RecordingScope!):job.SyncRoot;
                    cancel.ThrowIfCancellationRequested();
                    if(folder!=null)RecordingFolder.CheckMount(folder);
                    RecordingDrive? drive=null;
                    bool unfiled=false;
                    if(folder==null){
                        // A new job with no selected folder must not inherit the last Windows Drive grant.
                        // The website still transcribes it; the archive and the library report wait for a folder.
                        var token=syncFolder!=null && (!oldUpload || job.Account.Length==0)?null:await accessToken(cancel);
                        if(token==null && oldUpload){Report(job,dir,"已存本机 · 等待连接原来的云端硬盘");continue;}
                        if(token==null)unfiled=true;
                        else drive=new RecordingDrive(http,token,store,uploadHttp);
                    }
                    async Task<bool> Archive(bool complete){
                        if(folder==null)return await drive!.Archive(job,dir,complete,cancel);
                        await RecordingFolder.Archive(folder,job,dir,complete,cancel);
                        return false;
                    }
                    if(unfiled && job.Phase!="text" && !job.AutoTranscribe){
                        // 以前录的不自己开始花钱。主人点了这一条才转，之后断网重试也算这一次。
                        if(!retry || onlyId!=job.Id){
                            if(!job.Paused && job.Status!=RecordingFolder.Earlier){
                                job.Status=RecordingFolder.Earlier;job.Save(dir);
                                Changed?.Invoke(job.Id,job.Status,false);
                            }
                            continue;
                        }
                        job.AutoTranscribe=true;job.Save(dir);
                    }
                    if(unfiled && !online()){Report(job,dir,"已存本机 · 等待联网");continue;}
                    if(unfiled && job.Phase=="queued"){job.Progress();job.Phase="audio";job.Save(dir);}
                    if(job.Phase=="queued")
                    {
                        Report(job,dir,"上传中");
                        bool archived=await Archive(false);
                        cancel.ThrowIfCancellationRequested();
                        if(archived)
                        {
                            job.Progress();job.Phase="done";Report(job,dir,job.WebsiteNotice.Length==0?"整理好了":"整理好了 · "+job.WebsiteNotice,true);
                            continue;
                        }
                        job.Progress();job.Phase="audio";job.Status="原音已存 Drive";job.Save(dir);
                    }
                    if(job.Phase=="audio")
                    {
                        if(!online()){Report(job,dir,"原音已保存，联网后自动整理");continue;}
                        Report(job,dir,"转写中");
                        await new RecordingWebsite(http).Generate(job,dir,cancel);
                        cancel.ThrowIfCancellationRequested();
                        job.Progress();job.Phase="text";job.ArchivePending=unfiled;job.Save(dir);
                    }
                    if(unfiled){
                        // 走到这里时文字已经在本机。网站要写明已归档的位置，所以等真的归档了再报。
                        job.Progress();job.ArchivePending=true;Report(job,dir,RecordingFolder.Unfiled,true);
                        continue;
                    }
                    Report(job,dir,"正在保存整理结果");
                    await Archive(true);
                    cancel.ThrowIfCancellationRequested();
                    // 补归档的那次不再弹「整理好了」，主人之前已经看过文字。
                    bool first=!job.ArchivePending;
                    job.Progress();job.ArchivePending=false;job.Phase="done";
                    Report(job,dir,job.WebsiteNotice.Length==0?"整理好了":"整理好了 · "+job.WebsiteNotice,first);
                    foreach(var file in Directory.EnumerateFiles(dir,"segment-*.json")) File.Delete(file);

                }
                catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
                catch(Exception ex)
                {
                    cancel.ThrowIfCancellationRequested();
                    System.Diagnostics.Trace.TraceWarning($"Recording queue {job.Phase}: {ex.GetType().Name} 0x{ex.HResult:X8} at {ex.TargetSite?.Name}");
                    job.Attempts++;
                    var issue=ex as RecordingIssue;
                    if(ex is IOException && job.SyncRoot.Length>0 && !Directory.Exists(job.SyncRoot))issue=new RecordingIssue(RecordingFolder.Waiting,true);
                    bool temporary=issue?.Transient ?? (ex is HttpRequestException or TaskCanceledException);
                    job.Credential=issue?.Credential??"";
                    job.CredentialVersion=job.Credential=="Drive"?driveVersion:job.Credential=="Gemini"?geminiVersion:"";
                    job.Blocked=issue?.Blocked??false;
                    if(issue!=null) job.Status=issue.Message;
                    else job.Status=temporary?"已存本机 · 等待网络恢复":"原音已保留 · 请在设置核对";
                    job.Paused=!temporary;
                    var next=DateTimeOffset.UtcNow.AddMinutes(Math.Min(60,Math.Pow(2,Math.Min(6,job.Attempts))));
                    if(job.RetryAfter<next)job.RetryAfter=next;
                    Report(job,dir,job.Status);
                }
            }
            Active=null;
            if(online())await Publish(onlyId,cancel,afterLogin,retry);
        }
        finally {Active=null;gate.Release();}
    }

    // 录完的随手记存进碎碎念、各模式报给网站录音库。失败只记下次再试，不改录音本身的状态。
    private async Task Publish(string? onlyId,CancellationToken cancel,bool afterLogin,bool retry)
    {
        try{await Reporter.FlushDeletions(cancel);}
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
        catch(Exception){}
        foreach(string dir in Directory.EnumerateDirectories(store).Order())
        {
            cancel.ThrowIfCancellationRequested();
            if(onlyId!=null && Path.GetFileName(dir)!=onlyId) continue;
            string path=Path.Combine(dir,"job.json");
            if(!File.Exists(path)) continue;
            RecordingJob job;
            try {job=RecordingJob.Read(path)!;}
            catch(Exception ex) when(ex is JsonException or IOException){continue;}
            bool manual=retry && onlyId==job.Id;
            if(!Reporter.Owns(job) || !RecordingReporter.Pending(job,manual)) continue;
            if(afterLogin)job.LibraryRetryAfter=default;
            var before=(job.NoteSaved,job.Library,job.NoteNeedsCheck);
            try{await Reporter.Publish(job,dir,cancel,manual);}
            catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
            catch(Exception){}
            if(before!=(job.NoteSaved,job.Library,job.NoteNeedsCheck))Changed?.Invoke(job.Id,job.Status,false);
        }
    }
}
