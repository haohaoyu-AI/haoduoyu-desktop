using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haoduoyu.OriginalUi.Recorder;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

var dir=Directory.CreateTempSubdirectory("widget-recorder-ci-").FullName;
try
{
    // Encode synthetic audio with the same Windows MP3 profile used for the microphone.
    string wav=Path.Combine(dir,"synthetic.wav");
    using(var writer=new BinaryWriter(File.Create(wav)))
    {
        const int rate=44100;
        writer.Write("RIFF"u8);writer.Write(36+rate*2);writer.Write("WAVEfmt "u8);
        writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(rate);
        writer.Write(rate*2);writer.Write((short)2);writer.Write((short)16);
        writer.Write("data"u8);writer.Write(rate*2);
        for(int i=0;i<rate;i++) writer.Write((short)(3000*Math.Sin(2*Math.PI*440*i/rate)));
    }
    var folder=await StorageFolder.GetFolderFromPathAsync(dir);
    var audio=await folder.CreateFileAsync(RecordingFiles.Audio);
    var profile=MediaEncodingProfile.CreateMp3(AudioEncodingQuality.Medium);
    profile.Audio.ChannelCount=1;profile.Audio.SampleRate=44100;profile.Audio.Bitrate=64000;
    var prepared=await new MediaTranscoder().PrepareFileTranscodeAsync(await StorageFile.GetFileFromPathAsync(wav),audio,profile);
    if(!prepared.CanTranscode)throw new Exception("Windows MP3 codec unavailable");
    await prepared.TranscodeAsync();

    var job=new RecordingJob{Started=new DateTimeOffset(2026,12,3,23,59,59,TimeSpan.FromHours(8)),Seconds=1,Phase="queued"};
    var fake=new GoogleFixture(); using var http=new HttpClient(fake);
    var drive=new RecordingDrive(http,"synthetic-token",dir);
    await drive.Archive(job,dir,false,default);
    if(fake.Count!=6)throw new Exception("Expected four folders, audio and early description");
    if(fake.Description()["transcript_complete"]!.GetValue<bool>())throw new Exception("Early description marked complete");
    var gemini=new RecordingGemini(http,"synthetic-key",dir);
    await gemini.Generate(job,dir,default);
    await gemini.Generate(job,dir,default);
    if(fake.ModelCalls!=1)throw new Exception("Successful segment was billed twice");
    await drive.Archive(job,dir,true,default);
    int count=fake.Count;
    job.DriveIds.Clear(); // Simulate loss of the queue's cloud receipt cache.
    if(!await drive.Archive(job,dir,false,default))throw new Exception("Recovered complete job would be re-billed");
    var info=fake.Description();
    if(fake.Count!=8 || fake.Count!=count || info["files"]!.AsArray().Count!=3 ||
        info["created_at"]!.GetValue<string>()!="2026-12-03T23:59:59+08:00" ||
        !info["content_complete"]!.GetValue<bool>())throw new Exception("Archive compatibility or deduplication failed");
    var calls=RecordingGemini.ReadUsage(dir);
    if(calls.Requests!=1 || calls.Dollars<=0)throw new Exception("Missing usage");
    File.Delete(Path.Combine(dir,"segment-0.json"));fake.Block=true;
    try{await gemini.Generate(job,dir,default);throw new Exception("Safety block ignored");}
    catch(RecordingIssue issue) when(issue.Blocked){}
    bool online=false;
    fake.Block=false;
    var queued=new RecordingJob{Phase="queued",Seconds=1};
    string pending=Directory.CreateDirectory(Path.Combine(dir,queued.Id)).FullName;
    File.Copy(Path.Combine(dir,RecordingFiles.Audio),Path.Combine(pending,RecordingFiles.Audio));
    queued.Save(pending);
    var queue=new RecordingQueue(dir,http,_=>Task.FromResult<string?>("test"),()=>"test",()=>online);
    await queue.Run(false,default);
    if(fake.ModelCalls!=2 || !queue.Notice.Contains("等待联网"))throw new Exception("Offline job not retained");
    online=true;
    await queue.Run(false,default);
    var receipt=JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(Path.Combine(pending,"job.json")))!;
    if(receipt.Phase!="done" || fake.ModelCalls!=3 || !File.Exists(Path.Combine(pending,RecordingFiles.Audio)))
        throw new Exception("Queued recording did not finish after reconnection");
    await queue.Run(true,default);
    if(fake.ModelCalls!=3)throw new Exception("Completed job billed again");
    fake.Limited=true;
    var waiting=new RecordingJob{Phase="queued",Seconds=1};
    string limited=Directory.CreateDirectory(Path.Combine(dir,waiting.Id)).FullName;
    File.Copy(Path.Combine(dir,RecordingFiles.Audio),Path.Combine(limited,RecordingFiles.Audio));
    waiting.Save(limited);
    await queue.Run(false,default);
    await queue.Run(true,default);
    var held=JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(Path.Combine(limited,"job.json")))!;
    if(fake.ModelCalls!=4 || held.Paused || held.Attempts!=0 || held.ModelCalls!=0 || held.RetryAfter<=DateTimeOffset.UtcNow)
        throw new Exception("Daily quota rejection caused a retry or discarded the pending job");
    Console.WriteLine("Windows synthetic MP3, early diary metadata, four archive files, restart deduplication, usage, and safety refusal verified.");
}
finally {Directory.Delete(dir,true);}

sealed class GoogleFixture : HttpMessageHandler
{
    private readonly Dictionary<string,JsonObject> objects=new();
    private int nextId;
    public int Count=>objects.Count;
    public int ModelCalls;
    public bool Block,Limited;
    private string description="";
    public JsonObject Description()=>JsonNode.Parse(description.Split("```json\n")[1].Split("\n```")[0])!.AsObject();
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
    {
        var uri=request.RequestUri!;
        HttpResponseMessage Ok(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value))};
        if(uri.Host=="generativelanguage.googleapis.com")
        {
            ModelCalls++;
            if(!request.Headers.Contains("x-goog-api-key"))throw new Exception("Missing API credential header");
            if(Limited)return new(HttpStatusCode.TooManyRequests);
            if(Block)return Ok(new {promptFeedback=new {blockReason="SAFETY"}});
            return Ok(new {candidates=new[]{new {finishReason="STOP",content=new {parts=new[]{new {text="{\"transcript\":\"0:00 合成转写\",\"analysis\":\"合成整理\"}"}}}}},
                usageMetadata=new {promptTokenCount=256,candidatesTokenCount=10}});
        }
        if(uri.Host!="www.googleapis.com" || request.Headers.Authorization?.Scheme!="Bearer")throw new Exception("Unexpected destination");
        if(uri.AbsolutePath.EndsWith("/about"))return Ok(new {user=new {permissionId="test"}});
        if(uri.AbsolutePath.EndsWith("/generateIds"))return Ok(new {ids=new[]{(++nextId).ToString()}});
        string id=uri.Segments.Last();
        if(request.Method==HttpMethod.Get)
        {
            if(id=="files")
            {
                var q=System.Web.HttpUtility.ParseQueryString(uri.Query)["q"]!;
                return Ok(new {files=objects.Values.Where(x=>q.Contains("value='"+x["appProperties"]!["widgetKey"]+"'"))});
            }
            return objects.TryGetValue(id,out var item)?Ok(item):new(HttpStatusCode.NotFound);
        }
        JsonObject metadata;
        byte[]? data=null;
        if(request.Content is MultipartContent multi)
        {
            metadata=JsonNode.Parse(await multi.First().ReadAsStringAsync(cancel))!.AsObject();
            data=await multi.Last().ReadAsByteArrayAsync(cancel);
        }
        else metadata=JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancel))!.AsObject();
        if(request.Method==HttpMethod.Post)
        {
            id=metadata["id"]!.GetValue<string>();
            objects.Add(id,metadata);metadata["trashed"]=false;
        }
        else objects[id]["appProperties"]=metadata["appProperties"]!.DeepClone();
        var saved=objects[id];
        if(data!=null)
        {
            saved["md5Checksum"]=Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();
            if(saved["name"]!.GetValue<string>()==RecordingFiles.Info)description=System.Text.Encoding.UTF8.GetString(data);
        }
        return Ok(saved);
    }
}
