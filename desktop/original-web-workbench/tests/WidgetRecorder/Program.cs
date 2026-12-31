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
    await HistoryTests.Check(dir);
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

    var job=new RecordingJob{RecordingScope=ModeTests.Session.Owner,Started=new DateTimeOffset(2026,12,3,23,59,59,TimeSpan.FromHours(8)),Seconds=1,Phase="queued"};
    // 导出只读已经停止的本机 MP3，即使未归档、未转写也可用。
    var exportStore=Directory.CreateDirectory(Path.Combine(dir,"export")).FullName;
    var libraryForExport=new RecordingLibrary(exportStore,ModeTests.Session);
    var exportJob=new RecordingJob{RecordingScope=ModeTests.Session.Owner,Started=DateTimeOffset.Parse("2026-12-30T17:00:00Z"),
        Seconds=1,Phase="queued",Mode="long",Title="合成/原声"};
    var exportDir=Directory.CreateDirectory(libraryForExport.DirectoryFor(exportJob.Id)).FullName;
    var sourceMp3=Path.Combine(exportDir,RecordingFiles.Audio);
    File.Copy(audio.Path,sourceMp3);
    exportJob.Save(exportDir);
    var copyMp3=Path.Combine(exportStore,libraryForExport.AudioName(exportJob));
    await libraryForExport.SaveAudio(exportJob.Id,copyMp3,default);
    if(Path.GetFileName(copyMp3)!="合成_原声 2026-12-31.mp3" ||
        !File.ReadAllBytes(copyMp3).SequenceEqual(File.ReadAllBytes(audio.Path)))throw new Exception("Local download changed MP3 or Beijing date");
    async Task RejectCopy(string path){
        try{await libraryForExport.SaveAudio(exportJob.Id,path,default);throw new Exception("Accepted unsafe or incomplete MP3");}
        catch(RecordingIssue){}
    }
    await RejectCopy(sourceMp3);
    var rejectedCopy=Path.Combine(exportStore,"missing.mp3");
    exportJob.Seconds=300;
    exportJob.Save(exportDir);
    await RejectCopy(rejectedCopy);
    exportJob.Phase="capturing";
    exportJob.Seconds=1;
    exportJob.Save(exportDir);
    await RejectCopy(rejectedCopy);
    if(File.Exists(rejectedCopy) || !File.ReadAllBytes(sourceMp3).SequenceEqual(File.ReadAllBytes(audio.Path)))throw new Exception("Export modified source");
    Directory.Delete(exportStore,true);
    var fake=new GoogleFixture(); using var http=new HttpClient(fake);
    var drive=new RecordingDrive(http,"synthetic-token",dir);
    await drive.Archive(job,dir,false,default);
    if(fake.Count!=6)throw new Exception("Expected four folders, audio and early description");
    if(fake.Description()["transcript_complete"]!.GetValue<bool>())throw new Exception("Early description marked complete");
    var website=new RecordingWebsite(http);
    await website.Generate(job,dir,default);
    await website.Generate(job,dir,default);
    if(fake.ModelCalls!=1)throw new Exception("Successful segment was billed twice");
    await drive.Archive(job,dir,true,default);
    int count=fake.Count;
    job.DriveIds.Clear(); // Simulate loss of the queue's cloud receipt cache.
    if(!await drive.Archive(job,dir,false,default))throw new Exception("Recovered complete job would be re-billed");
    var info=fake.Description();
    if(fake.Count!=8 || fake.Count!=count || info["files"]!.AsArray().Count!=3 ||
        info["created_at"]!.GetValue<string>()!="2026-12-03T23:59:59+08:00" ||
        !info["content_complete"]!.GetValue<bool>())throw new Exception("Archive compatibility or deduplication failed");
    bool online=false;
    var queued=new RecordingJob{RecordingScope=ModeTests.Session.Owner,Phase="queued",Seconds=1};
    string pending=Directory.CreateDirectory(Path.Combine(dir,queued.Id)).FullName;
    File.Copy(Path.Combine(dir,RecordingFiles.Audio),Path.Combine(pending,RecordingFiles.Audio));
    queued.Save(pending);
    var queue=new RecordingQueue(dir,http,_=>Task.FromResult<string?>("test"),()=>online);
    queue.Reporter.Identity=ModeTests.Session;
    await queue.Run(false,default);
    if(fake.ModelCalls!=1 || !queue.Notice.Contains("等待联网"))throw new Exception("Offline job not retained");
    var stages=new List<string>();
    queue.Changed+=(id,status,done)=>{if(id==queued.Id)stages.Add(status);};
    online=true;
    await queue.Run(false,default);
    var receipt=JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(Path.Combine(pending,"job.json")))!;
    if(receipt.Phase!="done" || fake.ModelCalls!=2 || !File.Exists(Path.Combine(pending,RecordingFiles.Audio)))
        throw new Exception("Queued recording did not finish after reconnection");
    var indexed=new RecordingLibrary(dir).List().Single();
    if(indexed.Title!="合成整理" || !indexed.Transcript.Contains("合成转写") || !indexed.HasAudio ||
        !stages.SequenceEqual(new[]{"上传中","转写中","正在保存整理结果","整理好了"}))throw new Exception("Offline library or progress missing");
    foreach(var name in new[]{RecordingFiles.Audio,RecordingFiles.Transcript,RecordingFiles.Analysis})
    {
        var path=Path.Combine(pending,name);
        var expected=File.ReadAllBytes(path);
        File.Delete(path);
        await drive.Restore(receipt,pending,name,default);
        if(!File.ReadAllBytes(path).SequenceEqual(expected))throw new Exception("Cache restore differs");
    }
    if(Environment.GetEnvironmentVariable("RUNNER_TEMP") is {} evidenceRoot)
        File.Copy(Path.Combine(pending,RecordingFiles.Audio),Path.Combine(evidenceRoot,"recording-tone.mp3"),true);
    await queue.Run(true,default);
    if(fake.ModelCalls!=2)throw new Exception("Completed job billed again");
    fake.Limited=true;
    var waiting=new RecordingJob{RecordingScope=ModeTests.Session.Owner,Phase="queued",Seconds=1};
    string limited=Directory.CreateDirectory(Path.Combine(dir,waiting.Id)).FullName;
    File.Copy(Path.Combine(dir,RecordingFiles.Audio),Path.Combine(limited,RecordingFiles.Audio));
    waiting.Save(limited);
    await queue.Run(false,default);
    await queue.Run(false,default);
    var held=JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(Path.Combine(limited,"job.json")))!;
    if(fake.ModelCalls!=3 || held.Paused || held.Attempts!=1 || held.ModelCalls!=0 || held.RetryAfter<=DateTimeOffset.UtcNow)
        throw new Exception("Daily quota rejection caused a retry or discarded the pending job");
    var unstableRoot=Directory.CreateDirectory(Path.Combine(dir,"transient-fixture")).FullName;
    var unstable=new RecordingJob{RecordingScope=ModeTests.Session.Owner,Phase="audio",Seconds=1};
    var unstableDir=Directory.CreateDirectory(Path.Combine(unstableRoot,unstable.Id)).FullName;
    File.Copy(Path.Combine(dir,RecordingFiles.Audio),Path.Combine(unstableDir,RecordingFiles.Audio));
    unstable.Save(unstableDir);
    var unstableHttp=new GoogleFixture{Unavailable=true};
    using var retryHttp=new HttpClient(unstableHttp);
    var unstableQueue=new RecordingQueue(unstableRoot,retryHttp,_=>Task.FromResult<string?>("test"),()=>true);
    unstableQueue.Reporter.Identity=ModeTests.Session;
    for(int n=0;n<5;n++){
        await unstableQueue.Run(true,default);
        var state=JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(Path.Combine(unstableDir,"job.json")))!;
        if(state.ModelCalls!=0 || state.Paused || state.Blocked)
            throw new Exception("Transient Gemini error exhausted retry budget or accrued estimated cost");
    }
    unstableHttp.Unavailable=false;
    await unstableQueue.Run(true,default);
    if(!File.Exists(Path.Combine(unstableDir,RecordingFiles.Analysis)))throw new Exception("Gemini did not recover after five 503 replies");
    string longStore=Directory.CreateDirectory(Path.Combine(dir,"long-fixture")).FullName;
    var longJob=new RecordingJob{RecordingScope=ModeTests.Session.Owner,Phase="queued",Seconds=3600,Attempts=4};
    string longDir=Directory.CreateDirectory(Path.Combine(longStore,longJob.Id)).FullName;
    string longMp3=Path.Combine(longDir,RecordingFiles.Audio);
    var tone=RecordingFiles.Chunks(File.ReadAllBytes(Path.Combine(dir,RecordingFiles.Audio))).Single();
    using(var output=File.Create(longMp3))
        while(output.Length+tone.Count<=28800000)output.Write(tone.AsSpan());
    long length=new FileInfo(longMp3).Length;
    if(length<28700000 || RecordingDrive.UploadDeadline((int)length)<TimeSpan.FromMinutes(30))
        throw new Exception("Maximum length audio would time out on slow upload");
    longJob.Save(longDir);
    var longFake=new GoogleFixture{Unavailable=true};
    using var longHttp=new HttpClient(longFake);
    bool driveReady=false;
    var longQueue=new RecordingQueue(longStore,longHttp,_=>driveReady?Task.FromResult<string?>("test"):
        throw new RecordingIssue("Drive 授权失效或暂不可用",credential:"Drive"),()=>true,longHttp);
    longQueue.Reporter.Identity=ModeTests.Session;
    RecordingJob LongState()=>JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(Path.Combine(longDir,"job.json")))!;
    await longQueue.Run(false,default);
    if(LongState().Credential!="Drive" || LongState().Attempts!=5)throw new Exception("Drive credential pause missing");
    driveReady=true;
    RecordingQueue.CredentialsChanged(longStore,"Gemini");
    await longQueue.Run(false,default);
    if(longFake.Count!=0)throw new Exception("Unrelated credential change resumed Drive");
    RecordingQueue.CredentialsChanged(longStore,"Drive");
    await longQueue.Run(false,default);
    if(LongState().Paused || LongState().RetryAfter<=DateTimeOffset.UtcNow || LongState().Attempts!=1 || longFake.LargestAudio!=length)
        throw new Exception("Reconnect did not upload full hour, reset attempts, and pause on invalid AI key");
    longFake.Unavailable=false;
    var unknown=new RecordingJob{RecordingScope=ModeTests.Session.Owner,Phase="audio",Paused=true,Status="上次 AI 请求结果未知"};
    var unknownDir=Directory.CreateDirectory(Path.Combine(longStore,unknown.Id)).FullName;
    unknown.Save(unknownDir);
    await longQueue.Run(true,default,longJob.Id);
    string audioHash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(longMp3))).ToLowerInvariant();
    var archived=longFake.Description()["files"]!.AsArray().Single(f=>f!["role"]!.GetValue<string>()=="audio")!;
    if(LongState().Phase!="done" || LongState().Attempts!=0 || longFake.ModelCalls!=9 ||
        archived["size"]!.GetValue<long>()!=length || archived["sha256"]!.GetValue<string>()!=audioHash ||
        !JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(Path.Combine(unknownDir,"job.json")))!.Paused)
        throw new Exception("Long recording credential recovery, segment count or archive checksum failed");
    var localStore=Directory.CreateDirectory(Path.Combine(dir,"folder-fixture")).FullName;
    var mount=Path.Combine(localStore,"mount","好多鱼录音");
    var localJob=new RecordingJob{RecordingScope=ModeTests.Session.Owner,Phase="queued",SyncRoot=mount,Seconds=1};
    var localDir=Directory.CreateDirectory(Path.Combine(localStore,localJob.Id)).FullName;
    File.Copy(wav,Path.Combine(localDir,"unrelated.txt"));
    File.Copy(Path.Combine(dir,RecordingFiles.Audio),Path.Combine(localDir,RecordingFiles.Audio));localJob.Save(localDir);
    using var mountHttp=new HttpClient(new GoogleFixture());
    var localQueue=new RecordingQueue(localStore,mountHttp,_=>Task.FromResult<string?>(null),()=>true,syncFolder:_=>mount);
    localQueue.Reporter.Identity=ModeTests.Session;
    var localIndex=new RecordingLibrary(localStore);
    await localQueue.Run(false,default);
    if(localIndex.Read(localJob.Id).Paused || localIndex.Read(localJob.Id).Status!=RecordingFolder.Waiting || Directory.Exists(mount))
        throw new Exception("An unmounted folder must be retained for automatic retry");
    RecordingFolder.Select(localStore,ModeTests.Session.Owner,mount+Path.DirectorySeparatorChar);
    if(RecordingFolder.Selected(localStore,ModeTests.Session.Owner)!=mount)throw new Exception("Nested archive root");
    await localQueue.Run(false,default);
    if(localIndex.Read(localJob.Id).Phase!="done")throw new Exception("Mount did not resume job: "+localIndex.Read(localJob.Id).Status);
    var remote=RecordingFolder.DirectoryFor(mount,localJob);
    using(var locked=File.Open(Path.Combine(localDir,RecordingFiles.Audio),FileMode.Open,FileAccess.Read,FileShare.None)){
        try{await localQueue.Delete(localJob.Id,true,default);throw new Exception("Locked deletion succeeded");}
        catch(IOException){}
        if(Directory.GetFiles(remote).Length!=4 || !Directory.Exists(localDir))throw new Exception("Locked delete damaged recording");
    }
    var manifest=Path.Combine(remote,RecordingFiles.Info);
    var originalInfo=File.ReadAllText(manifest);
    File.WriteAllText(manifest,originalInfo.Replace(localJob.NoteId,"999"));
    if(await localQueue.Delete(localJob.Id,true,default)==null || Directory.Exists(localDir) || Directory.GetFiles(remote).Length!=4)
        throw new Exception("Foreign archive ownership or local-first ordering failed");
    File.WriteAllText(manifest,originalInfo);
    File.WriteAllText(Path.Combine(remote,"主人加的文件.txt"),"保留");
    RecordingFolder.Delete(localJob);
    if(Directory.GetFiles(remote).Length!=1 || !File.Exists(Path.Combine(remote,"主人加的文件.txt")))
        throw new Exception("Unrelated cloud file lost");
    // Exercise whole-batch acknowledgement and local changes made while an import is in flight.
    var importHandler=new ImportFixture();
    using var importHttp=new HttpClient(importHandler);
    var keys=new RecordingKeys(localStore,importHttp);
    var secret=Guid.NewGuid().ToString("N");
    keys.Add("旧录音",secret);
    var id=keys.List().Current;
    try{
        foreach(var status in new[]{HttpStatusCode.ServiceUnavailable,HttpStatusCode.Created,HttpStatusCode.OK}){
            importHandler.Status=status;
            try{await keys.Import(default);throw new Exception("Incomplete receipt accepted");}catch(RecordingIssue){}
            if(keys.Secret(id)!=secret)throw new Exception("Unconfirmed import removed credential");
        }
        importHandler.Suffix=secret[^4..];
        var changed=Guid.NewGuid().ToString("N");
        importHandler.BeforeReply=()=>RecorderSecrets.Write("Gemini-"+id,changed);
        try{await keys.Import(default);throw new Exception("Changed local credential removed");}catch(RecordingIssue){}
        if(keys.Secret(id)!=changed || keys.List().Keys.Count!=1)throw new Exception("Concurrent change lost");
        importHandler.BeforeReply=null;
        importHandler.Suffix=changed[^4..];
        await keys.Import(default);
        if(keys.Secret(id)!="" || keys.List().Keys.Count!=0)throw new Exception("Import left a local copy");
    }finally{keys.Delete(id);}
    await ModeTests.Run(Directory.CreateDirectory(Path.Combine(dir,"modes")).FullName,File.ReadAllBytes(Path.Combine(dir,RecordingFiles.Audio)));
    StartProblemTests.Run();
    LimitTests.Run();
    await SiteLoginTests.Run();
    Console.WriteLine($"Verified {length} bytes of synthetic MP3, eight segments and credential-specific automatic recovery.");
    Console.WriteLine("Windows synthetic MP3, early diary metadata, four archive files, restart deduplication, and successful segment checkpoint verified.");
}
finally {Directory.Delete(dir,true);}

sealed class GoogleFixture : HttpMessageHandler
{
    private readonly Dictionary<string,JsonObject> objects=new();
    private readonly Dictionary<string,byte[]> contents=new();
    private int nextId;
    public int Count=>objects.Count;
    private int NextMinute;
    public int ModelCalls;
    public bool Limited,Unavailable;
    public long LargestAudio;
    private string description="";
    public JsonObject Description()=>JsonNode.Parse(description.Split("```json\n")[1].Split("\n```")[0])!.AsObject();
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
    {
        var uri=request.RequestUri!;
        HttpResponseMessage Ok(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value))};
        if(uri.Host=="haoduoyu.xyz" && uri.AbsolutePath=="/api/v1/recording/process"){
            ModelCalls++;
            if(request.Method!=HttpMethod.Post || request.Headers.GetValues("Origin").Single()!="https://haoduoyu.xyz" ||
                request.Headers.GetValues("X-Public-Business").Single()!="1" || request.Content?.Headers.ContentType?.MediaType!="audio/mpeg")
                throw new Exception("Incorrect website recording contract");
            int start=int.Parse(request.Headers.GetValues("X-Recording-Start-Minute").Single());
            if(!Unavailable && !Limited && start!=0 && start!=NextMinute)throw new Exception("Unexpected segment offset");
            if(Unavailable || Limited)return new(HttpStatusCode.ServiceUnavailable);
            NextMinute=start+8;
            return Ok(new {data=new {transcript="0:00 合成转写",analysis="合成整理"}});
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
            if(uri.Query=="?alt=media")return new(HttpStatusCode.OK){Content=new ByteArrayContent(contents[id])};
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
            contents[id]=data;
            if(saved["name"]!.GetValue<string>()==RecordingFiles.Audio)LargestAudio=Math.Max(LargestAudio,data.LongLength);
            saved["md5Checksum"]=Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();
            if(saved["name"]!.GetValue<string>()==RecordingFiles.Info)description=System.Text.Encoding.UTF8.GetString(data);
        }
        return Ok(saved);
    }
}

sealed class ImportFixture:HttpMessageHandler
{
    internal string? Suffix;
    internal HttpStatusCode Status;
    internal Action? BeforeReply;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel){
        if(request.Method!=HttpMethod.Post || request.RequestUri?.AbsoluteUri!="https://haoduoyu.xyz/api/v1/ai-keys/import")
            throw new Exception("Unexpected import route");
        BeforeReply?.Invoke();
        var keys=Suffix==null?Array.Empty<object>():new object[]{new {type="gemini",note="旧录音",last4=Suffix}};
        return Task.FromResult(new HttpResponseMessage(Status){Content=new StringContent(JsonSerializer.Serialize(new {data=new {keys}}))});
    }
}
