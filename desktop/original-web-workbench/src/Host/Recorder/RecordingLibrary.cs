using System.Text;
using System.IO;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed record RecordingEntry(string Id,string Title,string Date,string Duration,string Status,
    string Analysis,string Transcript,bool HasAudio,bool HasFolder,bool CanRetry,bool Archived,bool Failed,string? SetupHint);

internal sealed class RecordingLibrary(string store)
{
    internal string DirectoryFor(string id)
    {
        if (!Guid.TryParseExact(id,"N",out _)) throw new RecordingIssue("录音编号无效");
        return Path.Combine(store,id);
    }

    internal RecordingJob Read(string id)
    {
        var path=Path.Combine(DirectoryFor(id),"job.json");
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        var job=JsonSerializer.Deserialize<RecordingJob>(stream);
        return job?.Id==id ? job : throw new RecordingIssue("本机录音索引需核对");
    }

    internal static string Title(RecordingJob job,string analysis)
    {
        var first=analysis.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.TrimStart('#',' ','*') ?? "";
        var text=new string(first.EnumerateRunes().Take(28).SelectMany(r=>r.ToString()).ToArray());
        return text.Length==0 ? $"录音 {job.Started:MM-dd HH:mm}" : text;
    }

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
                string? setupHint=job.Phase=="done"?null:job.Status switch{
                    "已存本机 · 请选择录音保存文件夹" or "已存本机 · 请在录音设置连接 Drive"=>"先选好录音的保存位置，之前的录音就会自动整理。",
                    "原音已存 Drive · 请设置 Gemini"=>"先保存一把 Gemini 钥匙，之前的录音就会自动整理。",
                    _=>null
                };
                bool done=job.Phase=="done";
                bool pending=job.Status is "上传中" or "转写中" or "正在保存整理结果" or "已存本机 · 等待同步" or "已恢复中断的录音";
                bool failed=!done && (!pending || job.Blocked || job.Paused || job.Attempts>0);
                string reason=pending?"上次整理中断，请重试。":setupHint??Status(job);
                string status=done?(job.WebsiteNotice.Length==0?"整理好了":"整理好了 · "+job.WebsiteNotice):failed?"失败 · "+reason:"转写中";
                items.Add((time,new(id,Title(job,summary),time.ToString("yyyy-MM-dd HH:mm"),
                    $"{(int)duration.TotalMinutes}:{duration.Seconds:00}",status,
                    summary,Text(RecordingFiles.Transcript),File.Exists(Path.Combine(dir,RecordingFiles.Audio)),
                    job.SyncRoot.Length>0 || job.DriveIds.ContainsKey(id),failed,done,failed,setupHint)));
            }
            catch(Exception ex) when(ex is JsonException or IOException or RecordingIssue or UnauthorizedAccessException)
            { /* One unreadable receipt should not hide other recordings. */ }
        }
        return items.OrderByDescending(item=>item.Time).Select(item=>item.Entry).ToArray();
    }
}
