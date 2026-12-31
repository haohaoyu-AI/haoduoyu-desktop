using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

// Only /auth/me login=true + recordingScope is a recording owner. Legacy Owner (a local
// hash of a display alias), Scope (a mutable workspace) and missing fields prove nothing.
internal sealed record RecordingIdentity(string Owner,string Scope)
{
    internal static readonly RecordingIdentity Locked=new("","");
    internal bool Owns(string? recordingScope)=>Owner.Length>0 && recordingScope==Owner;
    internal bool Owns(RecordingJob job)=>Owns(job.RecordingScope);
}

internal sealed class RecordingJob
{
    public string? RecordingScope {get;init;}
    public string? Owner {get;init;}
    public string? Scope {get;init;}
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset Started { get; set; } = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
    public double Seconds { get; set; }
    public string Phase { get; set; } = "capturing";
    // 旧版中断任务没有这个标记，恢复时仍按原来的模式处理。
    public bool NeedsClassification {get;set;}
    public string PreferredMode {get;set;}="";
    internal void AwaitChoice()
    {
        Phase="unclassified";
        Paused=true;
        Status="已存本机 · 待归类";
    }
    public string WebsiteNotice { get; set; } = "";
    public string Status { get; set; } = "等待联网";
    public bool Paused { get; set; }
    public string Credential { get; set; } = "";
    public string CredentialVersion { get; set; } = "";
    public bool Blocked { get; set; }
    public int Attempts { get; set; }
    public int ModelCalls { get; set; }
    public DateTimeOffset RetryAfter { get; set; }
    public string Account { get; set; } = "";
    public string SyncRoot { get; set; } = "";
    // 3.11.4 起录的才有这个标记：没选保存文件夹也自动转成文字。以前录的没有，等主人点「转成文字」才转，免得更新后自己花 API 的钱。
    public bool AutoTranscribe { get; set; }
    // 没选保存文件夹：文字已经在本机，还没归档，也没报给网站。选好文件夹后接着归档再报，不重新转写。
    public bool ArchivePending { get; set; }
    internal bool Unfiled => ArchivePending && Phase=="text";
    public string RootId { get; set; } = "";
    public Dictionary<string,string> DriveIds { get; set; } = new();
    // 3.9.8 起录音页选的模式。旧版本录的没有模式，照旧进 01-语音速记、不报网站录音库。
    public string Mode { get; set; } = "";
    public string BusinessDay { get; set; } = "";
    public string DayBasis { get; set; } = "";
    public string Title { get; set; } = "";
    // 随手记存进碎碎念用的编号和日期。重试时沿用同一个编号，网站按编号去重。
    public string NoteEntryId { get; set; } = "";
    public string NoteDate { get; set; } = "";
    public string? PendingNoteText { get; set; }
    public bool NoteNeedsCheck { get; set; }
    public bool NoteDeleted { get; set; }
    public bool NoteSaved { get; set; }
    // 报给网站录音库的结果：空 = 还没报，done = 网站收下了，rejected = 网站不收（不再重试）。
    public string Library { get; set; } = "";
    public int LibraryVersion { get; set; }
    public DateTimeOffset LibraryRetryAfter { get; set; }
    public string NoteId => new System.Numerics.BigInteger(Convert.FromHexString(Id),isUnsigned:true,isBigEndian:true).ToString(CultureInfo.InvariantCulture);
    public string FolderName => $"{Started:yyyy-MM-dd}_录音{Started:HHmmss}_{NoteId.PadLeft(6,'0')[^6..]}";
    public string Classification => RecordingModes.Folder(Mode);
    public string RecordingUuid => Guid.ParseExact(Id,"N").ToString("D");
    public string DrivePath => $"好多鱼录音/{Classification}/{Started:yyyy-MM}/{FolderName}";
    public void Progress()
    {
        Attempts=0;
        Paused=false;
        RetryAfter=default;
        Credential=CredentialVersion="";
    }
    // Keep the library and workspace counter from opening the index while Windows replaces it.
    // The lock covers only job.json, never a network call or audio processing.
    private static readonly object IndexLock=new();
    internal static RecordingJob? Read(string path)
    {
        lock(IndexLock){
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            return JsonSerializer.Deserialize<RecordingJob>(stream);
        }
    }
    public void Save(string dir)
    {
        var json=JsonSerializer.Serialize(this);
        lock(IndexLock)Disk.Write(Path.Combine(dir,"job.json"),json);
    }
}

internal static class Disk
{
    internal static void Write(string path, string value)
    {
        var temp=path+".tmp";
        using (var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
        {
            var bytes=System.Text.Encoding.UTF8.GetBytes(value);
            stream.Write(bytes);
            stream.Flush(true);
        }
        File.Move(temp,path,true);
    }
}

internal static class RecordingFiles
{
    internal const string Audio="音频.mp3", Info="本条说明.md", Transcript="语音转文字.md", Analysis="AI整理.md";
    internal static string Description(RecordingJob job,string dir,bool complete)
    {
        var files=new List<object>();
        foreach(var (name,role) in new[]{(Transcript,"transcript"),(Analysis,"ai"),(Audio,"audio")})
        {
            if(!complete && name!=Audio) continue;
            using var file=File.OpenRead(Path.Combine(dir,name));
            files.Add(new {path=$"{job.Classification}/{job.Started:yyyy-MM}/{job.FolderName}/{name}",
                sha256=Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant(),size=file.Length,role});
        }
        var options=new JsonSerializerOptions { WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        string created=job.Started.ToString("yyyy-MM-dd'T'HH:mm:sszzz",CultureInfo.InvariantCulture);
        object info=job.Mode.Length==0
            ? new {note_id=job.NoteId,note_type="audio",classification="01-语音速记",created_at=created,
                edited_at=(string?)null,source_version="",transcript_complete=complete,content_complete=complete,
                empty_audio=false,warnings=Array.Empty<string>(),files}
            : new {note_id=job.NoteId,note_type=RecordingModes.NoteType(job.Mode),classification=job.Classification,created_at=created,
                edited_at=(string?)null,source_version="",transcript_complete=complete,content_complete=complete,
                empty_audio=false,warnings=Array.Empty<string>(),files,
                mode=job.Mode,business_day=job.BusinessDay,day_basis=job.DayBasis,source="desktop",
                title=job.Title.Length>0||!complete?job.Title:RecordingLibrary.Title(job,File.ReadAllText(Path.Combine(dir,Analysis))),
                duration_ms=(long)Math.Round(job.Seconds*1000),recording_id=job.RecordingUuid};
        return "# 本条说明\n\n```json\n"+JsonSerializer.Serialize(info,options)+"\n```\n";
    }

    // 日记和随手记的正文不带时间点：去掉每段开头的「0:00」「[12:30]」和分段标记「【8:00 起】」。
    // 长录音保留时间点，方便对着听。
    internal static string Plain(string transcript)
    {
        var stamp=new System.Text.RegularExpressions.Regex(@"^[ \t]*[\[\(（【]?\d{1,3}:\d{2}(?::\d{2})?[\]\)）】]?[ \t]*(?:[-–—:：][ \t]*)?",System.Text.RegularExpressions.RegexOptions.Multiline);
        var inline=new System.Text.RegularExpressions.Regex(@"[ \t]?[\[（(【]\d{1,3}:\d{2}(?::\d{2})?[\]）)】]");
        var lines=transcript.ReplaceLineEndings("\n").Split('\n')
            .Where(line=>!System.Text.RegularExpressions.Regex.IsMatch(line.Trim(),@"^【\d{1,3}:\d{2} 起】$"))
            .Select(line=>inline.Replace(stamp.Replace(line,""),"").TrimEnd());
        var text=System.Text.RegularExpressions.Regex.Replace(string.Join("\n",lines),@"\n{3,}","\n\n");
        return text.Trim();
    }

    // Every chunk starts on an MPEG-1 Layer III frame, so the model receives playable MP3 data.
    // The Windows encoder is configured for 44.1 kHz mono at 64 kbps.
    internal static List<ArraySegment<byte>> Chunks(byte[] bytes,double? exportSeconds=null)
    {
        const int framesPerChunk=18375; // 8 min * 44100 / 1152
        int pos=0;
        if(bytes.AsSpan().StartsWith("ID3"u8) && bytes.Length>=10)
            pos=10+((bytes[6]&127)<<21)+((bytes[7]&127)<<14)+((bytes[8]&127)<<7)+(bytes[9]&127);
        var chunks=new List<ArraySegment<byte>>();
        int start=pos,count=0,frames=0;
        while(pos+4<=bytes.Length)
        {
            int rateIndex=bytes[pos+2]>>4;
            if(bytes[pos]!=255 || (bytes[pos+1]&254)!=250 || (bytes[pos+2]&12)!=0 || rateIndex is 0 or 15) break;
            ReadOnlySpan<int> rates=[0,32,40,48,56,64,80,96,112,128,160,192,224,256,320];
            int size=144000*rates[rateIndex]/44100+((bytes[pos+2]>>1)&1);
            if(pos+size>bytes.Length) break;
            pos+=size;
            frames++;
            if(++count==framesPerChunk)
            {
                chunks.Add(new(bytes,start,pos-start));
                start=pos;
                count=0;
            }
        }
        if(pos>start) chunks.Add(new(bytes,start,pos-start));
        if(chunks.Count==0) throw new RecordingIssue("MP3 编码异常，请保留本机原音");
        if(bytes.Length-pos>128) throw new RecordingIssue("MP3 帧不完整，请保留本机原音");
        if(exportSeconds is double expected){
            // 录音计时器与编码器起停有偏差。仅导出时检查尾帧及明显短于计时的截断文件。
            if(pos!=bytes.Length && !(bytes.Length-pos==128 && bytes.AsSpan(pos).StartsWith("TAG"u8)))
                throw new RecordingIssue("MP3 尾帧不完整，未下载。请核对本机原声。");
            double seconds=frames*1152.0/44100;
            if(seconds+2<expected)
                throw new RecordingIssue($"本机原声只有约 {seconds:F0} 秒，录音记录为 {expected:F0} 秒。未下载，请核对备份。");
        }
        return chunks;
    }
}

internal static class RecordingModes
{
    internal static bool Known(string mode)=>mode is "note" or "diary" or "long";
    internal static int Minutes(string mode)=>mode switch{"note"=>10,"diary"=>30,_=>60};
    internal static string Folder(string mode)=>mode=="long"?"02-长录音":"01-语音速记";
    // 日记沿用旧的 audio（美国服务器的日记任务认它）；长录音是 local_audio，不进日记；
    // 随手记已经存进碎碎念，用单独的 note_audio，免得又被写进日记。
    internal static string NoteType(string mode)=>mode switch{"long"=>"local_audio","note"=>"note_audio",_=>"audio"};
    internal static string Label(string mode)=>mode switch{"note"=>"随手记","diary"=>"日记","long"=>"长录音",_=>""};
}

internal sealed class RecordingIssue(string message, bool transient=false, bool blocked=false,string credential="") : Exception(message)
{
    internal string Credential { get; }=credential;
    internal bool Transient { get; }=transient;
    internal bool Blocked { get; }=blocked;
}
