using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed class NoteConflict : Exception { }
internal sealed record NoteReceipt(string Date,bool Deleted);
internal sealed class NoteDayRejected : Exception { }
internal sealed record RecordingNote(string Id,string Date,string Text,string? RecordingScope=null,string? Label=null);

/// <summary>
/// 录完、整理成文字以后：随手记存进今天的碎碎念；四件套真的归档以后，再把这一条报给网站录音库，网站和手机都能看到。
/// 网站收到就记成「已存 Drive」，没有只报文字的办法，所以没选保存文件夹的先不报。
/// 网站录音库的开关关着、接口不可用或连不上时什么也不提示，下次再试；本机列表和 Drive 四件套照旧。
/// </summary>
internal sealed class RecordingReporter(string store,HttpClient http)
{
    private static readonly TimeSpan CheckEvery=TimeSpan.FromMinutes(10), RetryEvery=TimeSpan.FromMinutes(15);
    private static readonly Regex Unsafe=new(@"[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]");
    private DateTimeOffset checkedAt=DateTimeOffset.MinValue;
    private bool enabled;
    internal volatile RecordingIdentity Identity=RecordingIdentity.Locked;
    internal string? Scope=>Identity.Scope;
    internal bool Owns(RecordingJob job)=>Identity.Owns(job);
    internal void ResetLogin()=>checkedAt=DateTimeOffset.MinValue;

    /// <summary>使用与录音归属匹配的会话存一条碎碎念。true 表示网站已经有这一条（含之前已存好的），false 表示稍后再试。</summary>
    internal Func<RecordingNote,CancellationToken,Task<bool>>? SaveNote { get; set; }
    private RecordingWebsite? noteSite;
    internal void UseNotes(HttpClient client)
    {
        noteSite=new RecordingWebsite(client);
        SaveNote=noteSite.SaveNote;
    }
    internal Func<DateTimeOffset> Now { get; set; }=()=>DateTimeOffset.UtcNow;
    /// <summary>网站页面卡住时，存碎碎念最多等这么久，免得录音队列一直等着。</summary>
    internal TimeSpan NoteTimeout { get; set; }=TimeSpan.FromMinutes(1);
    internal string Deletions=>Path.Combine(store,"library-deletes");

    internal static string Today(DateTimeOffset now)=>now.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd");

    /// <summary>录完的一条还差什么：随手记的碎碎念，或报给网站录音库。</summary>
    internal static bool Pending(RecordingJob job,bool manual=false)=>(manual || !job.NoteNeedsCheck) && RecordingModes.Known(job.Mode) &&
        ((job.Phase=="done" || job.Unfiled) && job.Mode=="note" && !job.NoteSaved || job.Phase=="done" && job.Library.Length==0);

    internal async Task Publish(RecordingJob job,string dir,CancellationToken cancel,bool manual=false)
    {
        if(!Owns(job) || !Pending(job,manual))return;
        if(job.Mode=="note" && !job.NoteSaved){
            await SaveToNotes(job,dir,cancel);
            // 先存好碎碎念再报网站，网站就不会再替这一条记一遍碎碎念。
            if(!job.NoteSaved)return;
        }
        if(job.Phase=="done" && job.Library.Length==0 && job.LibraryRetryAfter<=Now())await Report(job,dir,cancel);
    }

    internal static string NoteText(RecordingJob job,string transcript,string today)
    {
        var started=job.Started.ToOffset(TimeSpan.FromHours(8));
        var day=job.BusinessDay.Length>0?job.BusinessDay:started.ToString("yyyy-MM-dd");
        // 和网站录音库补记碎碎念的写法一致：不是今天录的，开头写明哪天几点录的。
        string prefix=day==today?"":$"{started.Month}月{started.Day}日 {started.Hour}:{started.Minute:00} 的录音\n";
        return Fit(prefix+RecordingFiles.Plain(transcript),60000);
    }

    private async Task SaveToNotes(RecordingJob job,string dir,CancellationToken cancel)
    {
        if(SaveNote==null)return;
        // The server compares the entire PUT before checking today's date. A lost response
        // must replay the original id, date and text even after a restart or midnight.
        if(job.PendingNoteText==null){
            var transcript=Path.Combine(dir,RecordingFiles.Transcript);
            if(!File.Exists(transcript))return;
            if(job.NoteDate.Length==0)job.NoteDate=Today(Now());
            var text=NoteText(job,await File.ReadAllTextAsync(transcript,cancel),job.NoteDate);
            if(text.Length==0){job.NoteSaved=true;job.Save(dir);return;}
            if(job.NoteEntryId.Length==0)job.NoteEntryId=Guid.NewGuid().ToString("D");
            job.PendingNoteText=text;
            job.Save(dir);
        }
        for(int attempt=0;attempt<2;attempt++){
            cancel.ThrowIfCancellationRequested();
            if(!Owns(job))return;
            var note=new RecordingNote(job.NoteEntryId,job.NoteDate,job.PendingNoteText!,job.RecordingScope);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(NoteTimeout);
            try{
                if(!job.NoteNeedsCheck){
                    try{if(!await SaveNote(note,timeout.Token).WaitAsync(timeout.Token))return;}
                    catch(NoteConflict){
                        cancel.ThrowIfCancellationRequested();
                        if(!Owns(job))return;
                        // Persist before GET: even a crash or another lost response
                        // must not send this PUT again. Manual retries only read.
                        job.NoteNeedsCheck=true;
                        job.Save(dir);
                    }
                }
                NoteReceipt? receipt=null;
                if(job.NoteNeedsCheck){
                    if(noteSite==null)return;
                    receipt=await noteSite.VerifyNote(note,timeout.Token).WaitAsync(timeout.Token);
                    if(receipt==null)return;
                }
                cancel.ThrowIfCancellationRequested();
                if(!Owns(job))return;
                if(receipt!=null){job.NoteDate=receipt.Date;job.NoteDeleted=receipt.Deleted;}
                job.NoteSaved=true;job.NoteNeedsCheck=false;job.PendingNoteText=null;job.Save(dir);
                return;
            }
            catch(OperationCanceledException) when(!cancel.IsCancellationRequested){return;}
            catch(Exception ex) when(job.NoteNeedsCheck && ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException){return;}
            catch(NoteDayRejected){
                // NOTES_TODAY_ONLY is an explicit non-commit. No timeout, conflict or
                // transport failure permits rewriting the pending request.
                cancel.ThrowIfCancellationRequested();
                string today=Today(Now());
                if(attempt!=0 || job.NoteDate==today || !Owns(job))return;
                var date=job.Started.ToOffset(TimeSpan.FromHours(8));
                if(job.NoteDate==(job.BusinessDay.Length>0?job.BusinessDay:date.ToString("yyyy-MM-dd")))
                    job.PendingNoteText=Fit($"{date.Month}月{date.Day}日 {date.Hour}:{date.Minute:00} 的录音\n"+note.Text,60000);
                job.NoteDate=today;
                job.Save(dir);
            }
        }
    }

    private async Task<bool> Enabled(string? owner,CancellationToken cancel)
    {
        if(Now()-checkedAt<CheckEvery)return enabled;
        checkedAt=Now();enabled=false;
        try{
            using var request=RecordingWebsite.Request(HttpMethod.Get,"recordings/enabled",owner);
            using var response=await Send(request,cancel);
            if((int)response.StatusCode!=200)return false;
            using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            enabled=doc.RootElement.GetProperty("data").GetProperty("enabled").GetBoolean();
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
        catch(Exception){enabled=false;}
        return enabled;
    }

    private async Task Report(RecordingJob job,string dir,CancellationToken cancel)
    {
        if(!await Enabled(job.RecordingScope,cancel))return;
        try{
            var transcript=await File.ReadAllTextAsync(Path.Combine(dir,RecordingFiles.Transcript),cancel);
            var analysisPath=Path.Combine(dir,RecordingFiles.Analysis);
            var analysis=File.Exists(analysisPath)?await File.ReadAllTextAsync(analysisPath,cancel):"";
            var body=new JsonObject{
                ["id"]=job.RecordingUuid,["mode"]=job.Mode,["source"]="desktop",
                ["started_at"]=job.Started.ToUnixTimeMilliseconds(),
                // 自动停在上限时会多出零点几秒，按模式的上限报。
                ["duration_ms"]=Math.Min((long)Math.Round(job.Seconds*1000),RecordingModes.Minutes(job.Mode)*60_000L),
                ["transcript"]=Clip(job.Mode=="long"?transcript:RecordingFiles.Plain(transcript),200_000),
                ["drive_path"]=job.DrivePath,
            };
            if(job.BusinessDay.Length>0){body["business_day"]=job.BusinessDay;body["day_basis"]=job.DayBasis.Length>0?job.DayBasis:"recording";}
            if(Clip(job.Title,40) is {Length:>0} title)body["title"]=title;
            if(Clip(analysis,60_000) is {Length:>0} organized)body["organize_md"]=organized;
            if(job.Mode=="note" && job.NoteSaved && job.NoteEntryId.Length>0)body["note_entry_id"]=job.NoteEntryId;
            using var request=RecordingWebsite.Request(HttpMethod.Post,"recordings",job.RecordingScope);
            request.Content=new StringContent(body.ToJsonString(),Encoding.UTF8,"application/json");
            using var response=await Send(request,cancel);
            int status=(int)response.StatusCode;
            if(status==200){
                using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
                cancel.ThrowIfCancellationRequested();
                if(!Owns(job))return;
                job.LibraryVersion=doc.RootElement.GetProperty("data").GetProperty("version").GetInt32();
                job.Library="done";
            }
            else if(status==404){checkedAt=Now();enabled=false;return;} // 开关刚关上
            else if(status is 400 or 409 or 413 or 422){
                // 网站明确不收（字段不对、时长超了、编号已被别的录音占用）。不再重试，免得每分钟敲一次。
                string code="";
                try{using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
                    code=doc.RootElement.GetProperty("error").GetProperty("code").GetString()??"";}
                catch(Exception ex) when(ex is JsonException or KeyNotFoundException or InvalidOperationException){}
                job.Library="rejected"+(code.Length>0?":"+code:"");
            }
            else job.LibraryRetryAfter=Now()+RetryEvery;
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
        catch(Exception){job.LibraryRetryAfter=Now()+RetryEvery;}
        cancel.ThrowIfCancellationRequested();
        if(Owns(job))job.Save(dir);
    }

    /// <summary>本机删掉一条已经报过的录音：记下来，联网时把网站录音库里的放进「最近删除」（30 天内能找回）。</summary>
    internal void Remember(RecordingJob job)
    {
        if(job.Library!="done" || job.RecordingScope==null)return;
        Directory.CreateDirectory(Deletions);
        Disk.Write(Path.Combine(Deletions,job.Id+".json"),JsonSerializer.Serialize(new {id=job.RecordingUuid,scope=job.Scope,recordingScope=job.RecordingScope}));
    }

    internal async Task FlushDeletions(CancellationToken cancel)
    {
        if(!Directory.Exists(Deletions))return;
        foreach(var path in Directory.EnumerateFiles(Deletions,"*.json").ToArray())
        {
            try{await Forget(path,cancel);}
            catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
            catch(Exception){}
        }
    }

    private async Task Forget(string path,CancellationToken cancel)
    {
        string id;
        string? account;
        using(var saved=JsonDocument.Parse(await File.ReadAllTextAsync(path,cancel))){
            account=saved.RootElement.TryGetProperty("recordingScope",out var owner)?owner.GetString():null;
            if(!Identity.Owns(account))return;
            id=saved.RootElement.GetProperty("id").GetString()!;
        }
        if(!Guid.TryParseExact(id,"D",out _))return;
        void Acknowledged(){
            cancel.ThrowIfCancellationRequested();
            if(Identity.Owns(account))File.Delete(path);
        }
        if(!await Enabled(account,cancel))return;
        using var read=RecordingWebsite.Request(HttpMethod.Get,"recordings/"+id,account);
        using var current=await Send(read,cancel);
        if((int)current.StatusCode==404){Acknowledged();return;} // 开关开着却找不到：网站上已经没有这一条
        if((int)current.StatusCode!=200)return;
        int version;
        using(var doc=JsonDocument.Parse(await current.Content.ReadAsStringAsync(cancel))){
            var data=doc.RootElement.GetProperty("data");
            if(data.TryGetProperty("deleted_at",out var deleted) && deleted.ValueKind!=JsonValueKind.Null){Acknowledged();return;}
            version=data.GetProperty("version").GetInt32();
        }
        using var remove=RecordingWebsite.Request(HttpMethod.Delete,"recordings/"+id,account);
        remove.Content=new StringContent(JsonSerializer.Serialize(new {version}),Encoding.UTF8,"application/json");
        using var response=await Send(remove,cancel);
        if((int)response.StatusCode is 200 or 404)Acknowledged();
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request,CancellationToken cancel)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        deadline.Token.ThrowIfCancellationRequested();
        var response=await http.SendAsync(request,deadline.Token);
        if(!deadline.IsCancellationRequested)return response;
        response.Dispose();
        throw new OperationCanceledException(deadline.Token);
    }

    /// <summary>去掉网站不收的控制字符，落单的代理项换成 U+FFFD，再按字数截断。</summary>
    internal static string Clip(string value,int maxRunes)
    {
        var clean=Unsafe.Replace(value,"").Trim();
        var builder=new StringBuilder();
        int count=0;
        foreach(var rune in clean.EnumerateRunes()){
            if(count==maxRunes)break;
            count++;
            builder.Append(rune.ToString());
        }
        return builder.ToString().Trim();
    }

    /// <summary>碎碎念一条最多 64 KB。按 UTF-8 字节截断，留一点余量。</summary>
    private static string Fit(string value,int maxBytes)
    {
        var clean=Clip(value,int.MaxValue);
        var builder=new StringBuilder();
        int bytes=0;
        foreach(var rune in clean.EnumerateRunes()){
            bytes+=rune.Utf8SequenceLength;
            if(bytes>maxBytes)break;
            builder.Append(rune.ToString());
        }
        return builder.ToString().Trim();
    }
}
