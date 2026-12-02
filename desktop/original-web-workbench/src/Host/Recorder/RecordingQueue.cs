using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed class RecordingQueue(string store,HttpClient http,Func<CancellationToken,Task<string?>> accessToken,
    Func<string> geminiKey,Func<bool> online)
{
    private readonly SemaphoreSlim gate=new(1);
    internal string Notice { get; private set; }="可以录音";
    internal async Task Run(bool retry,CancellationToken cancel)
    {
        if(!await gate.WaitAsync(0,cancel)) return;
        try
        {
            foreach(string dir in Directory.EnumerateDirectories(store).Order())
            {
                cancel.ThrowIfCancellationRequested();
                string path=Path.Combine(dir,"job.json");
                if(!File.Exists(path)) continue;
                RecordingJob job;
                try {job=JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(path))!;}
                catch(JsonException){Notice="本机任务需核对";continue;}
                if(job.Phase is "done" or "capturing") continue;
                Notice=job.Status;
                if(job.Blocked || job.Paused && !retry || !retry && job.RetryAfter>DateTimeOffset.UtcNow) continue;
                if(!online()){Notice="已存本机 · 等待联网";return;}
                try
                {
                    var token=await accessToken(cancel);
                    if(token==null){Notice="已存本机 · 请在录音设置连接 Drive";return;}
                    var drive=new RecordingDrive(http,token,store);
                    if(job.Phase=="queued")
                    {
                        if(await drive.Archive(job,dir,false,cancel))
                        {
                            job.Phase="done";job.Status="已核对 Drive 归档";job.Paused=false;job.Save(dir);Notice=job.Status;
                            continue;
                        }
                        job.Phase="audio";job.Status="原音已存 Drive";job.Save(dir);
                    }
                    if(job.Phase=="audio")
                    {
                        string key=geminiKey();
                        if(key.Length==0){Notice="原音已存 Drive · 请设置 Gemini";continue;}
                        await new RecordingGemini(http,key,store).Generate(job,dir,cancel);
                        job.Phase="text";job.Save(dir);
                    }
                    await drive.Archive(job,dir,true,cancel);
                    job.Phase="done";job.Paused=false;job.Status="四份文件已存 Drive";job.Save(dir);
                    foreach(var file in Directory.EnumerateFiles(dir,"segment-*.json")) File.Delete(file);
                    File.Delete(Path.Combine(dir,RecordingFiles.Transcript));File.Delete(Path.Combine(dir,RecordingFiles.Analysis));
                    Notice=job.Status;
                }
                catch(RecordingQuota quota)
                {
                    job.Paused=false;job.RetryAfter=quota.Reset;
                    job.Status="Gemini 配额受限 · 太平洋时间次日零点后继续";
                    job.Save(dir);Notice=job.Status;
                }
                catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
                catch(Exception ex)
                {
                    job.Attempts++;
                    var issue=ex as RecordingIssue;
                    bool temporary=issue?.Transient ?? (!job.Paused && ex is HttpRequestException or TaskCanceledException);
                    job.Blocked=issue?.Blocked??false;
                    if(issue!=null) job.Status=issue.Message;
                    else if(!job.Paused) job.Status=temporary?"已存本机 · 等待网络恢复":"原音已保留 · 请在设置核对";
                    job.Paused=!temporary || job.Attempts>=5;
                    var next=DateTimeOffset.UtcNow.AddMinutes(Math.Min(60,Math.Pow(2,Math.Min(6,job.Attempts))));
                    if(job.RetryAfter<next)job.RetryAfter=next;
                    job.Save(dir); Notice=job.Status;
                }
            }
        }
        finally {gate.Release();}
    }
}
