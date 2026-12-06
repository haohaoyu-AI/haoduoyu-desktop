using System.Text;
using System.IO;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed record RecordingEntry(string Id,string Title,string Date,string Duration,string Status,
    string Analysis,string Transcript,bool HasAudio,bool HasFolder,bool CanRetry,bool Archived,bool Failed);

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
                items.Add((time,new(id,Title(job,summary),time.ToString("yyyy-MM-dd HH:mm"),
                    $"{(int)duration.TotalMinutes}:{duration.Seconds:00}",job.Phase=="done"?"整理好了":job.Status,
                    summary,Text(RecordingFiles.Transcript),File.Exists(Path.Combine(dir,RecordingFiles.Audio)),
                    job.SyncRoot.Length>0 || job.DriveIds.ContainsKey(id),job.Phase!="done" && (job.Paused || job.RetryAfter>DateTimeOffset.UtcNow) && !job.Blocked,job.Phase=="done",job.Phase!="done" && (job.Attempts>0 || job.Paused || job.Blocked))));
            }
            catch(Exception ex) when(ex is JsonException or IOException or RecordingIssue or UnauthorizedAccessException)
            { /* One unreadable receipt should not hide other recordings. */ }
        }
        return items.OrderByDescending(item=>item.Time).Select(item=>item.Entry).ToArray();
    }
}
