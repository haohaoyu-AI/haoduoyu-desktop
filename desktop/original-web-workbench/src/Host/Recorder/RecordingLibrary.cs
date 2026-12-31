using System.Text;
using System.IO;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed record RecordingEntry(string Id,string Title,string Date,string Duration,string Status,
    string Analysis,string Transcript,bool HasAudio,bool HasFolder,bool CanRetry,bool Archived,bool Failed,string? SetupHint,
    string Mode="",RecordingPlace[]? Places=null,bool InLibrary=false,bool Unclassified=false,string PreferredMode="",double Seconds=0,bool PendingUpload=false,bool NeedsFolder=false,bool NeedsStart=false);

/// <summary>录音去了哪儿：碎碎念、哪天的日记、Drive 文件夹、网站录音库。Done 为 false 时还在等。</summary>
internal sealed record RecordingPlace(string Text,bool Done);

internal sealed class RecordingLibrary(string store,RecordingIdentity? identity)
{
    // The installer verifier runs this same call against the original 3.10.0 binary.
    internal RecordingLibrary(string store):this(store,null){}
    internal string DirectoryFor(string id)
    {
        if (!Guid.TryParseExact(id,"N",out _)) throw new RecordingIssue("录音编号无效");
        return Path.Combine(store,id);
    }

    internal RecordingJob Read(string id)
    {
        var path=Path.Combine(DirectoryFor(id),"job.json");
        var job=RecordingJob.Read(path);
        return job?.Id==id && (identity==null || identity.Owns(job)) ? job : throw new RecordingIssue("本机录音索引需核对");
    }

    internal static string Title(RecordingJob job,string analysis)
    {
        // 长录音录之前起了名字就用这个名字。
        if(job.Mode=="long" && job.Title.Length>0)return job.Title;
        var first=analysis.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.TrimStart('#',' ','*') ?? "";
        var text=new string(first.EnumerateRunes().Take(28).SelectMany(r=>r.ToString()).ToArray());
        return text.Length==0 ? $"录音 {job.Started:MM-dd HH:mm}" : text;
    }

    internal string AudioName(RecordingJob job)
    {
        var analysis=Path.Combine(DirectoryFor(job.Id),RecordingFiles.Analysis);
        var title=Title(job,File.Exists(analysis)?File.ReadAllText(analysis):"");
        return Policy.DownloadPolicy.AudioName(title,job.Started.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd"),".mp3");
    }

    internal async Task SaveAudio(string id,string path,CancellationToken cancel)
    {
        var job=Read(id);
        if(job.Phase=="capturing")throw new RecordingIssue("请先停止录音。");
        if(!Path.GetExtension(path).Equals(".mp3",StringComparison.OrdinalIgnoreCase))
            throw new RecordingIssue("请保留 .mp3 扩展名。");
        // 只新建副本，连另一个录音目录里的原声也不能覆盖。
        if(File.Exists(path))throw new RecordingIssue("已有同名文件，请换个名字下载。");
        var source=Path.Combine(DirectoryFor(id),RecordingFiles.Audio);
        Policy.FileSystemTrust.RejectLinksInExistingPath(source);
        if(!File.Exists(source))throw new RecordingIssue("本机缺少原声，请刷新录音库后从备份取回。");
        var bytes=await File.ReadAllBytesAsync(source,cancel);
        RecordingFiles.Chunks(bytes,job.Seconds);
        var temp=Path.Combine(Path.GetDirectoryName(path)!,Guid.NewGuid().ToString("N")+".part");
        try{
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true))
                await output.WriteAsync(bytes,cancel);
            cancel.ThrowIfCancellationRequested();
            File.Move(temp,path);
        }finally{File.Delete(temp);}
    }

    private static string Day(string day)=>DateOnly.TryParseExact(day,"yyyy-MM-dd",out var d)?$"{d.Month}月{d.Day}日":day;

    internal static RecordingPlace[] Places(RecordingJob job)
    {
        if(!RecordingModes.Known(job.Mode))return [];
        bool done=job.Phase=="done", ready=done || job.Unfiled;
        var places=new List<RecordingPlace>();
        if(job.Mode=="note"){
            var saved=DateOnly.TryParseExact(job.NoteDate,"yyyy-MM-dd",out _)?$"已存进 {Day(job.NoteDate)} 的碎碎念":"已存进碎碎念";
            places.Add(job.NoteNeedsCheck?new RecordingPlace("原声已保留，点重试只核对网站记录",false):
                job.NoteSaved?new RecordingPlace(job.NoteDeleted?"网站上的碎碎念已删除":saved,true):
                new RecordingPlace(ready?"等网站打开后存进碎碎念":"转好后存进碎碎念",false));
        }
        if(job.Mode=="diary" && DateOnly.TryParseExact(job.BusinessDay,"yyyy-MM-dd",out _))
            places.Add(new RecordingPlace($"算进 {Day(job.BusinessDay)} 的日记",false));
        if(job.Unfiled)places.Add(new RecordingPlace("还没选保存文件夹，网站和手机看不到",false));
        if(done)places.Add(new RecordingPlace($"已存 Drive：好多鱼录音 / {job.Classification} / {job.Started:yyyy-MM}",true));
        if(job.Library=="done")places.Add(new RecordingPlace("网站和手机也能看到",true));
        return places.ToArray();
    }

    internal const string Queued="等待整理 · 点「重试」可马上开始";
    /// <summary>列表里只有真的在处理的才写「转写中」。中断留下的或还在排队的，说清楚并留着「重试」。</summary>
    internal static RecordingEntry Show(RecordingEntry row,bool requested,string? active)=>
        requested || row.Status=="转写中" && row.Id==active?row with {Status="转写中",CanRetry=false,Failed=false,SetupHint=null,NeedsStart=false}:
        row.Status=="转写中"?row with {Status=Queued,CanRetry=true}:row;

    private static string Status(RecordingJob job)
    {
        if(job.Phase=="done")return "整理好了";
        if(job.Status.StartsWith("Gemini 配额受限"))return "钥匙额度已用完，恢复后会自动整理。";
        if(!job.Paused && !job.Blocked && job.Attempts==0)return job.Status;
        if(job.Status.Contains("MP3") || job.Status.Contains("未完整"))return "录音文件不完整，没法转成文字。原音还在电脑上。";
        if(job.Status.Contains("结果未知"))return "上次整理时连接中断。重试可能再次计费。";
        if(job.Status.Contains("没有返回") || job.Status.Contains("整理为空"))return "没有转出文字，录音可能太安静或太短。";
        return job.Status;
    }

    internal IReadOnlyList<RecordingEntry> List()
    {
        var items=new List<(DateTimeOffset Time,RecordingEntry Entry)>();
        foreach(var dir in Directory.EnumerateDirectories(store))
        {
            var id=Path.GetFileName(dir);
            if(!Guid.TryParseExact(id,"N",out _)) continue;
            try
            {
                var job=Read(id);
                if(job.Phase=="capturing") continue;
                string Text(string name) => File.Exists(Path.Combine(dir,name)) ? File.ReadAllText(Path.Combine(dir,name)) : "";
                var summary=Text(RecordingFiles.Analysis);
                var time=job.Started.ToOffset(TimeSpan.FromHours(8));
                var duration=TimeSpan.FromSeconds(job.Seconds);
                // 刚更新、队列还没走到的旧录音，状态还是旧版写的那句。
                bool earlier=job.Phase is "queued" or "audio" && !job.Paused && !job.AutoTranscribe && job.Status is RecordingFolder.Earlier or RecordingFolder.EarlierUnsorted;
                string? setupHint=job.Phase=="done" || job.Unfiled || earlier?null:job.Status switch{
                    RecordingFolder.EarlierUnsorted or "已存本机 · 请在录音设置连接 Drive"=>"先选好录音的保存位置，之前的录音就会自动整理。",
                    "原音已存 Drive · 请设置 Gemini"=>"先保存一把 Gemini 钥匙，之前的录音就会自动整理。",
                    _=>null
                };
                bool done=job.Phase=="done";
                bool pending=job.Status is "上传中" or "转写中" or "正在保存整理结果" or "已存本机 · 等待同步" or "已恢复中断的录音";
                bool unclassified=job.Phase=="unclassified", unfiled=job.Unfiled && !job.Paused;
                bool failed=!done && !unclassified && !unfiled && !earlier && (!pending || job.Blocked || job.Paused || job.Attempts>0);
                string reason=pending?"上次整理中断，请重试。":setupHint??Status(job);
                string status=job.NoteNeedsCheck?"碎碎念保存冲突，已暂停补传":unclassified?job.Status:earlier?RecordingFolder.Earlier:unfiled?(job.Attempts==0?RecordingFolder.Unfiled:"整理好了 · "+job.Status):done?(job.WebsiteNotice.Length==0?"整理好了":"整理好了 · "+job.WebsiteNotice):failed?"失败 · "+reason:"转写中";
                items.Add((time,new(id,Title(job,summary),time.ToString("yyyy-MM-dd HH:mm"),
                    $"{(int)duration.TotalMinutes}:{duration.Seconds:00}",status,
                    summary,Text(RecordingFiles.Transcript),File.Exists(Path.Combine(dir,RecordingFiles.Audio)),
                    job.SyncRoot.Length>0 || job.DriveIds.ContainsKey(id),failed || earlier || job.NoteNeedsCheck,done,failed,setupHint,
                    RecordingModes.Known(job.Mode)?job.Mode:"",Places(job),job.Library=="done",unclassified,job.PreferredMode,job.Seconds,RecordingReporter.Pending(job),unfiled,earlier)));
            }
            catch(Exception ex) when(ex is JsonException or IOException or RecordingIssue or UnauthorizedAccessException)
            { /* One unreadable receipt should not hide other recordings. */ }
        }
        return items.OrderByDescending(item=>item.Time).Select(item=>item.Entry).ToArray();
    }
}
