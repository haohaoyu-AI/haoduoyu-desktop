using System.IO;

namespace Haoduoyu.OriginalUi.Recorder;

/// <summary>
/// Which service turns a recording into text: "gemini" uses this computer's Gemini keys,
/// "openai" sends each piece to haoduoyu.xyz, which uses the OpenAI key kept on the server.
/// </summary>
internal static class RecordingProvider
{
    internal const string Gemini="gemini", OpenAi="openai";
    private static string File(string store)=>Path.Combine(store,"recording-provider.txt");
    internal static string Read(string store)
    {
        try{
            var path=File(store);
            return System.IO.File.Exists(path) && System.IO.File.ReadAllText(path).Trim()==OpenAi ? OpenAi : Gemini;
        }catch(IOException){return Gemini;}
    }
    internal static void Write(string store,string value)
    {
        if(value is not (Gemini or OpenAi))throw new RecordingIssue("未知的整理方式");
        Disk.Write(File(store),value);
        // Recordings paused for a missing or rejected key may now go ahead with the other service.
        RecordingQueue.CredentialsChanged(store,"Gemini");
    }
    internal static string Label(string value)=>value==OpenAi?"OpenAI（网站服务器上的钥匙）":"Gemini（这台电脑的钥匙）";
}

/// <summary>Sends each ≤8-minute MP3 piece to the website and keeps every finished piece, like the Gemini path.</summary>
internal sealed class RecordingWebsite(Func<byte[],CancellationToken,Task<SegmentResult>> process)
{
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
                if(job.ModelCalls>=Math.Min(12,chunks.Count+3)) throw new RecordingIssue("此条已达 AI 尝试上限",blocked:true);
                job.ModelCalls++;job.Save(dir);
                result=await process(chunks[i].ToArray(),cancel);
                if(string.IsNullOrWhiteSpace(result.transcript) || string.IsNullOrWhiteSpace(result.analysis))
                    throw new RecordingIssue("原音已存 · 转写或整理为空");
                Disk.Write(path,System.Text.Json.JsonSerializer.Serialize(result));
                job.Progress();job.Save(dir);
            }
            string stamp=chunks.Count>1?$"【{i*8}:00 起】\n":"";
            text.Add(stamp+result.transcript);
            analysis.Add(result.analysis);
        }
        Disk.Write(Path.Combine(dir,RecordingFiles.Transcript),string.Join("\n\n",text));
        Disk.Write(Path.Combine(dir,RecordingFiles.Analysis),string.Join("\n\n",analysis));
    }
}
