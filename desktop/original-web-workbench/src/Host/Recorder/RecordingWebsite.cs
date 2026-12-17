using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed record SegmentResult(string transcript,string analysis,string? notice=null);

internal sealed class RecordingWebsite(HttpClient http)
{
    internal const string LoginRequired="原音已保存，登录网站后自动整理";
    internal static HttpRequestMessage Request(HttpMethod method,string path,string? owner=null)
    {
        var request=new HttpRequestMessage(method,"https://haoduoyu.xyz/api/v1/"+path);
        if(owner!=null)request.Headers.Add("X-Recording-Owner",owner);
        request.Headers.Add("X-Public-Business","1");
        request.Headers.Add("Origin","https://haoduoyu.xyz");
        request.Headers.CacheControl=new(){NoStore=true};
        return request;
    }

    internal static async Task<JsonDocument> Send(HttpClient http,HttpRequestMessage request,CancellationToken cancel)
    {
        using var response=await http.SendAsync(request,cancel);
        var status=(int)response.StatusCode;
        // 网站打开登录后、窗口里还没登录（或登录已退出）：原音留在本机，隔一阵自动再试，登录以后就接着整理。
        if(status==401)throw new RecordingIssue(LoginRequired,true);
        if(status!=200)throw new RecordingIssue(status is >=500 or 408 or 429 ?
            "原音已保存，网站暂不可用，稍后自动整理":"网站未接受请求，请检查设置后重试",status is >=500 or 408 or 429);
        using var stream=await response.Content.ReadAsStreamAsync(cancel);
        return await JsonDocument.ParseAsync(stream,cancellationToken:cancel);
    }

    internal async Task Generate(RecordingJob job,string dir,CancellationToken cancel)
    {
        var bytes=await System.IO.File.ReadAllBytesAsync(Path.Combine(dir,RecordingFiles.Audio),cancel);
        var chunks=RecordingFiles.Chunks(bytes);
        var text=new List<string>();
        var analysis=new List<string>();
        for(int i=0;i<chunks.Count;i++)
        {
            string path=Path.Combine(dir,$"segment-{i}.json");
            SegmentResult result;
            if(System.IO.File.Exists(path)) result=System.Text.Json.JsonSerializer.Deserialize<SegmentResult>(await System.IO.File.ReadAllTextAsync(path,cancel))!;
            else
            {
                using var request=Request(HttpMethod.Post,"recording/process",job.RecordingScope);
                request.Content=new ByteArrayContent(chunks[i].ToArray());
                request.Content.Headers.ContentType=new("audio/mpeg");
                request.Headers.Add("X-Recording-Start-Minute",(i*8).ToString(System.Globalization.CultureInfo.InvariantCulture));
                using var data=await Send(http,request,cancel);
                cancel.ThrowIfCancellationRequested();
                result=data.RootElement.GetProperty("data").Deserialize<SegmentResult>() ?? throw new JsonException();
                if(string.IsNullOrWhiteSpace(result.transcript) || string.IsNullOrWhiteSpace(result.analysis))
                    throw new RecordingIssue("原音已存 · 转写或整理为空");
                Disk.Write(path,System.Text.Json.JsonSerializer.Serialize(result));
                job.Progress();job.Save(dir);
            }
            if(!string.IsNullOrWhiteSpace(result.notice))job.WebsiteNotice=result.notice;
            string stamp=chunks.Count>1?$"【{i*8}:00 起】\n":"";
            text.Add(stamp+result.transcript);
            analysis.Add(result.analysis);
        }
        Disk.Write(Path.Combine(dir,RecordingFiles.Transcript),string.Join("\n\n",text));
        Disk.Write(Path.Combine(dir,RecordingFiles.Analysis),string.Join("\n\n",analysis));
    }
}
