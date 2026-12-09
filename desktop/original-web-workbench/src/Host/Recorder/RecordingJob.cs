using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed class RecordingJob
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset Started { get; set; } = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
    public double Seconds { get; set; }
    public string Phase { get; set; } = "capturing";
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
    public string RootId { get; set; } = "";
    public Dictionary<string,string> DriveIds { get; set; } = new();
    public string NoteId => new System.Numerics.BigInteger(Convert.FromHexString(Id),isUnsigned:true,isBigEndian:true).ToString(CultureInfo.InvariantCulture);
    public string FolderName => $"{Started:yyyy-MM-dd}_录音{Started:HHmmss}_{NoteId.PadLeft(6,'0')[^6..]}";
    public void Progress()
    {
        Attempts=0;
        Paused=false;
        RetryAfter=default;
        Credential=CredentialVersion="";
    }
    public void Save(string dir) => Disk.Write(Path.Combine(dir,"job.json"), JsonSerializer.Serialize(this));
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
            files.Add(new {path=$"01-语音速记/{job.Started:yyyy-MM}/{job.FolderName}/{name}",
                sha256=Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant(),size=file.Length,role});
        }
        var info=new {note_id=job.NoteId,note_type="audio",classification="01-语音速记",
            created_at=job.Started.ToString("yyyy-MM-dd'T'HH:mm:sszzz",CultureInfo.InvariantCulture),
            edited_at=(string?)null,source_version="",transcript_complete=complete,content_complete=complete,
            empty_audio=false,warnings=Array.Empty<string>(),files};
        var options=new JsonSerializerOptions { WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        return "# 本条说明\n\n```json\n"+JsonSerializer.Serialize(info,options)+"\n```\n";
    }

    // Every chunk starts on an MPEG-1 Layer III frame, so the model receives playable MP3 data.
    // The Windows encoder is configured for 44.1 kHz mono at 64 kbps.
    internal static List<ArraySegment<byte>> Chunks(byte[] bytes)
    {
        const int framesPerChunk=18375; // 8 min * 44100 / 1152
        int pos=0;
        if(bytes.AsSpan().StartsWith("ID3"u8) && bytes.Length>=10)
            pos=10+((bytes[6]&127)<<21)+((bytes[7]&127)<<14)+((bytes[8]&127)<<7)+(bytes[9]&127);
        var chunks=new List<ArraySegment<byte>>();
        int start=pos,count=0;
        while(pos+4<=bytes.Length)
        {
            int rateIndex=bytes[pos+2]>>4;
            if(bytes[pos]!=255 || (bytes[pos+1]&254)!=250 || (bytes[pos+2]&12)!=0 || rateIndex is 0 or 15) break;
            ReadOnlySpan<int> rates=[0,32,40,48,56,64,80,96,112,128,160,192,224,256,320];
            int size=144000*rates[rateIndex]/44100+((bytes[pos+2]>>1)&1);
            if(pos+size>bytes.Length) break;
            pos+=size;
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
        return chunks;
    }
}

internal sealed class RecordingIssue(string message, bool transient=false, bool blocked=false,string credential="") : Exception(message)
{
    internal string Credential { get; }=credential;
    internal bool Transient { get; }=transient;
    internal bool Blocked { get; }=blocked;
}
