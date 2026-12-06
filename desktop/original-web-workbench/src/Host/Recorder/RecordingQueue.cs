using System.IO;
using Haoduoyu.OriginalUi.Policy;
using System.Net.Http;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed class RecordingQueue(string store,HttpClient http,Func<CancellationToken,Task<string?>> accessToken,
    Func<string> geminiKey,Func<bool> online,HttpClient? uploadHttp=null, Func<string?>? syncFolder=null,RecordingKeys? keys=null)
{
    private readonly SemaphoreSlim gate=new(1);
    internal string Notice { get; private set; }="可以录音";
    /// <summary>Set by the main window: hands one MP3 piece to haoduoyu.xyz when 「OpenAI」 is chosen.</summary>
    internal Func<byte[],CancellationToken,Task<SegmentResult>>? Website { get; set; }
    internal event Action<string,string,bool>? Changed;
    private void Report(RecordingJob job,string dir,string status,bool complete=false)
    {
        Notice=status;
        job.Status=status;
        job.Save(dir);
        Changed?.Invoke(job.Id,status,complete);
    }
    internal static void CredentialsChanged(string store,string provider) =>
        Disk.Write(Path.Combine(store,provider+".version"),Guid.NewGuid().ToString("N"));

    internal async Task<string?> Delete(string id,bool includeDrive,CancellationToken cancel)
    {
        await gate.WaitAsync(cancel);
        try{
            var library=new RecordingLibrary(store);
            var local=library.DirectoryFor(id);
            FileSystemTrust.RejectLinksInExistingPath(local);
            var job=library.Read(id);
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
            Directory.Move(local,tombstone);
            try{Directory.Delete(tombstone,true);}
            catch{if(Directory.Exists(tombstone))Directory.Move(tombstone,local);throw;}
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
    internal async Task Run(bool retry,CancellationToken cancel,string? onlyId=null)
    {
        if(retry || onlyId!=null) await gate.WaitAsync(cancel);
        else if(!await gate.WaitAsync(0,cancel)) return;
        try
        {
            foreach(string dir in Directory.EnumerateDirectories(store).Order())
            {
                cancel.ThrowIfCancellationRequested();
                if(onlyId!=null && Path.GetFileName(dir)!=onlyId) continue;
                string path=Path.Combine(dir,"job.json");
                if(!File.Exists(path)) continue;
                RecordingJob job;
                try {job=JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(path))!;}
                catch(JsonException){Notice="本机任务需核对";continue;}
                if(job.Phase is "done" or "capturing") continue;

                var driveVersion=Version("Drive");
                var geminiVersion=Version("Gemini");
                // Jobs created by the first preview only carried a generic status.
                string credential=job.Credential.Length!=0?job.Credential:job.Status switch {
                    "Drive 授权失效或暂不可用" or "请检查 Drive 授权和容量"=>"Drive",
                    "请检查 Gemini 密钥和 API 限制"=>"Gemini",
                    _=>""};
                string version=credential=="Drive"?driveVersion:geminiVersion;
                if(job.Paused && !job.Blocked && credential!="" && (version!=job.CredentialVersion || credential=="Drive" && syncFolder?.Invoke()!=null))
                {
                    job.CredentialVersion=version;job.Paused=false;job.RetryAfter=default;job.Save(dir);
                }
                if(job.Paused && job.Attempts>=5 && job.Status is ("已存本机 · 等待网络恢复" or "其他窗口正在归档录音" or "Drive 暂不可用" or "等待核对上传结果" or "Gemini 限流或暂不可用"))
                    job.Paused=false;
                if(job.Status.StartsWith("Gemini 配额受限") && job.CredentialVersion!=geminiVersion)job.RetryAfter=default;
                if(job.Status==RecordingFolder.Waiting && job.SyncRoot.Length>0 && Directory.Exists(job.SyncRoot))job.RetryAfter=default;
                if(retry && onlyId==job.Id && job.Blocked){
                    job.Blocked=false;
                    job.ModelCalls=0;
                }
                if(retry && onlyId==job.Id)job.RetryAfter=default;
                if(job.Blocked || job.Paused && !retry || !retry && job.RetryAfter>DateTimeOffset.UtcNow) continue;
                if(!online() && syncFolder==null){Report(job,dir,"已存本机 · 等待联网");continue;}
                try
                {
                    bool oldUpload=job.DriveIds.Count>0 && job.SyncRoot.Length==0;
                    var folder=oldUpload?null:job.SyncRoot.Length==0?(syncFolder?.Invoke()??RecordingFolder.Selected(store)):job.SyncRoot;
                    if(folder!=null)RecordingFolder.CheckMount(folder);
                    RecordingDrive? drive=null;
                    if(folder==null){
                        var token=await accessToken(cancel);
                        if(token==null){
                            Report(job,dir,oldUpload?"已存本机 · 等待连接原来的云端硬盘":File.Exists(Path.Combine(store,"sync-folder.txt"))?RecordingFolder.Waiting:"已存本机 · 请选择录音保存文件夹");continue;
                        }
                        drive=new RecordingDrive(http,token,store,uploadHttp);
                    }
                    async Task<bool> Archive(bool complete){
                        if(folder==null)return await drive!.Archive(job,dir,complete,cancel);
                        await RecordingFolder.Archive(folder,job,dir,complete,cancel);
                        return false;
                    }
                    if(job.Phase=="queued")
                    {
                        Report(job,dir,"上传中");
                        if(await Archive(false))
                        {
                            job.Progress();job.Phase="done";Report(job,dir,"整理好了",true);
                            continue;
                        }
                        job.Progress();job.Phase="audio";job.Status="原音已存 Drive";job.Save(dir);
                    }
                    if(job.Phase=="audio")
                    {
                        if(!online()){Report(job,dir,"原音已保存，联网后自动整理");continue;}
                        if(RecordingProvider.Read(store)==RecordingProvider.OpenAi){
                            if(Website==null){Report(job,dir,"原音已保存 · 打开工作台主窗口后用 OpenAI 整理");continue;}
                            Report(job,dir,"转写中");
                            await new RecordingWebsite(Website).Generate(job,dir,cancel);
                        }else{
                            string key=keys==null?geminiKey():keys.List().Current;
                            if(key.Length==0){Report(job,dir,"原音已存 Drive · 请设置 Gemini");continue;}
                            Report(job,dir,"转写中");
                            if(keys!=null)await keys.Generate(http,job,dir,cancel);
                            else await new RecordingGemini(http,key,store).Generate(job,dir,cancel);
                        }
                        job.Progress();job.Phase="text";job.Save(dir);
                    }
                    Report(job,dir,"正在保存整理结果");
                    await Archive(true);
                    job.Progress();job.Phase="done";Report(job,dir,"整理好了",true);
                    foreach(var file in Directory.EnumerateFiles(dir,"segment-*.json")) File.Delete(file);

                }
                catch(RecordingQuota quota)
                {
                    job.Paused=false;job.CredentialVersion=geminiVersion;job.RetryAfter=quota.Reset;
                    job.Status="Gemini 配额受限 · 太平洋时间次日零点后继续";
                    Report(job,dir,job.Status);
                }
                catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
                catch(Exception ex)
                {
                    job.Attempts++;
                    var issue=ex as RecordingIssue;
                    if(ex is IOException && job.SyncRoot.Length>0 && !Directory.Exists(job.SyncRoot))issue=new RecordingIssue(RecordingFolder.Waiting,true);
                    bool temporary=issue?.Transient ?? (!job.Paused && ex is HttpRequestException or TaskCanceledException);
                    job.Credential=issue?.Credential??"";
                    job.CredentialVersion=job.Credential=="Drive"?driveVersion:job.Credential=="Gemini"?geminiVersion:"";
                    job.Blocked=issue?.Blocked??false;
                    if(issue!=null) job.Status=issue.Message;
                    else if(!job.Paused) job.Status=temporary?"已存本机 · 等待网络恢复":"原音已保留 · 请在设置核对";
                    job.Paused=!temporary;
                    var next=DateTimeOffset.UtcNow.AddMinutes(Math.Min(60,Math.Pow(2,Math.Min(6,job.Attempts))));
                    if(job.RetryAfter<next)job.RetryAfter=next;
                    Report(job,dir,job.Status);
                }
            }
        }
        finally {gate.Release();}
    }
}
