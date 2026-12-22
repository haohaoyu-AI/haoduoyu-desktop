using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Recorder;

/// <summary>
/// 3.9.8 录音模式：四件套按模式分文件夹、本条说明的新字段、随手记存碎碎念、报给网站录音库，
/// 以及网站录音库开关关着或接口不可用时照旧工作。网站接口用进程内的合成实现，校验规则照网站录音库。
/// </summary>
internal static class ModeTests
{
    internal static readonly RecordingIdentity Session=new(new string('4',64),"fixture");
    private static void Expect(bool ok,string what){if(!ok)throw new Exception(what);}

    private static (RecordingJob Job,string Dir) Done(string store,string mount,string mode,DateTimeOffset started,string day,string transcript,string analysis,byte[] mp3,string title="",double seconds=61.4)
    {
        var job=new RecordingJob{RecordingScope=Session.Owner,Phase="done",Status="整理好了",Mode=mode,Started=started,BusinessDay=day,
            DayBasis=day==started.ToString("yyyy-MM-dd")?"recording":"manual",Title=title,Seconds=seconds,SyncRoot=mount};
        var dir=Directory.CreateDirectory(Path.Combine(store,job.Id)).FullName;
        File.WriteAllBytes(Path.Combine(dir,RecordingFiles.Audio),mp3);
        File.WriteAllText(Path.Combine(dir,RecordingFiles.Transcript),transcript);
        File.WriteAllText(Path.Combine(dir,RecordingFiles.Analysis),analysis);
        job.Save(dir);
        return (job,dir);
    }

    private static JsonObject Manifest(string text)=>JsonNode.Parse(text.Split("```json\n")[1].Split("\n```")[0])!.AsObject();

    private static async Task AccountIsolation(string root,byte[] mp3)
    {
        string store=Directory.CreateDirectory(Path.Combine(root,"shared-profile")).FullName;
        var a=new RecordingIdentity("a","first");
        var b=new RecordingIdentity("b","second");
        using var http=new HttpClient(new GoogleFixture());
        var queue=new RecordingQueue(store,http,_=>throw new Exception("Unexpected cloud access"),()=>false);
        var local=new RecordingLibrary(store);
        var pending=new RecordingJob{RecordingScope=a.Owner,Scope=a.Scope,NeedsClassification=true,Seconds=1};
        pending.AwaitChoice();
        var other=new RecordingJob{RecordingScope=b.Owner,Scope=a.Scope,Phase="done",Mode="diary"};
        var old=new RecordingJob{Scope=a.Scope,Owner=a.Owner,Phase="done"};
        var orphan=new RecordingJob{Phase="done"};
        foreach(var item in new[]{pending,other,old,orphan}){
            var dir=Directory.CreateDirectory(local.DirectoryFor(item.Id)).FullName;
            item.Save(dir);
            File.WriteAllText(Path.Combine(dir,RecordingFiles.Transcript),item.Id);
            File.WriteAllBytes(Path.Combine(dir,RecordingFiles.Audio),mp3);
        }
        Expect(local.List().Count==4 && new RecordingLibrary(store,RecordingIdentity.Locked).List().Count==0,"Shared index or lock");
        var rows=new RecordingLibrary(store,a).List();
        Expect(rows.Count==1 && rows.Single().Id==pending.Id,"Never claim old alias hashes or legacy workspace jobs");
        Expect(new RecordingLibrary(store,b).List().Single().Id==other.Id,"Stable owner must override even a matching legacy scope");
        Expect(new RecordingLibrary(store,a with {Scope="rotated"}).List().Single().Id==pending.Id,"Account survived workspace rotation");
        queue.Reporter.Identity=b;
        foreach(var denied in new[]{old,orphan,pending}){
            try{await queue.Delete(denied.Id,true,default);throw new Exception("Cross-account deletion");}catch(RecordingIssue){}
            Expect(File.ReadAllBytes(Path.Combine(local.DirectoryFor(denied.Id),RecordingFiles.Audio)).SequenceEqual(mp3),"Original changed");
        }
        try{await queue.Classify(pending.Id,"diary",false,"",default);throw new Exception("Cross-account classification");}catch(RecordingIssue){}
        queue.Reporter.Identity=a;
        await queue.Classify(pending.Id,"diary",false,"",default);
        Expect(local.Read(pending.Id).RecordingScope==a.Owner && local.Read(pending.Id).Phase=="queued","Owner could not classify");
        Expect(!RecordingLibrary.Places(other).Any(p=>p.Text.Contains("算进")),"Missing diary date produced a fragment");
        other.BusinessDay="2026-12-02";
        Expect(RecordingLibrary.Places(other).Any(p=>p.Text=="算进 12月2日 的日记"),"Diary day missing");
    }

    private static async Task ArchiveOwners(string root,byte[] mp3)
    {
        string store=Directory.CreateDirectory(Path.Combine(root,"archive-owners")).FullName;
        var a=new RecordingIdentity(new string('1',64),"shared");
        var b=new RecordingIdentity(new string('2',64),"shared");
        var other=Path.Combine(store,"B");
        RecordingFolder.Select(store,b.Owner,other);
        File.WriteAllText(Path.Combine(store,"sync-folder.txt"),RecordingFolder.Selected(store,b.Owner)!);
        using var http=new HttpClient(new GoogleFixture());
        var queue=new RecordingQueue(store,http,_=>throw new Exception("Borrowed global Drive grant"),()=>false,
            syncFolder:owner=>RecordingFolder.Selected(store,owner));
        var job=new RecordingJob{RecordingScope=a.Owner,Scope=a.Scope,Mode="long",Phase="queued",Seconds=1};
        var dir=Directory.CreateDirectory(Path.Combine(store,job.Id)).FullName;
        var original=Path.Combine(dir,RecordingFiles.Audio);
        File.WriteAllBytes(original,mp3);
        job.Save(dir);
        queue.Reporter.Identity=b;
        await queue.Run(true,default);
        queue.Reporter.Identity=a;
        await queue.Run(true,default,job.Id);
        Expect(RecordingJob.Read(Path.Combine(dir,"job.json")) is {Phase:"queued",SyncRoot:""} &&
            !Directory.EnumerateFiles(other,"*",SearchOption.AllDirectories).Any(),"A inherited B's destination");

        RecordingFolder.Select(store,a.Owner,Path.Combine(store,"A"));
        var mine=RecordingFolder.Selected(store,a.Owner)!;
        queue.Reporter.Identity=b;
        RecordingFolder.Select(store,b.Owner,Path.Combine(store,"B2"));
        queue.Reporter.Identity=a;
        await queue.Run(true,default,job.Id);
        var saved=RecordingJob.Read(Path.Combine(dir,"job.json"))!;
        Expect(saved.SyncRoot==mine && File.ReadAllBytes(original).SequenceEqual(mp3) &&
            File.ReadAllBytes(Path.Combine(RecordingFolder.DirectoryFor(mine,saved),RecordingFiles.Audio)).SequenceEqual(mp3) &&
            !Directory.EnumerateFiles(Path.Combine(store,"B2"),"*",SearchOption.AllDirectories).Any(),"A's retry crossed accounts");
    }

    /// <summary>
    /// 没选保存文件夹：新录的自动转写，文字只留在本机，不报网站；后来选了文件夹，归档好再报一次，不重新转写。
    /// 3.11.4 之前录的不自己开始，主人点了哪条才转哪条。
    /// </summary>
    private static async Task WithoutFolder(string root,byte[] mp3)
    {
        var store=Directory.CreateDirectory(Path.Combine(root,"without-folder")).FullName;
        var site=new FolderlessSite();
        using var http=new HttpClient(site);
        bool online=false;
        var queue=new RecordingQueue(store,http,_=>throw new Exception("Borrowed the old Drive grant"),()=>online,
            syncFolder:owner=>RecordingFolder.Selected(store,owner));
        queue.Reporter.Identity=Session;
        var announced=new List<string>();
        var working=new List<bool>();
        queue.Changed+=(id,status,complete)=>{if(complete)announced.Add(status);if(status=="转写中")working.Add(queue.Active==id);};
        var start=new DateTimeOffset(2026,12,20,9,0,0,TimeSpan.FromHours(8));
        var library=new RecordingLibrary(store,Session);
        string Folder(RecordingJob item)=>library.DirectoryFor(item.Id);
        RecordingEntry Row(RecordingJob item)=>library.List().Single(r=>r.Id==item.Id);
        RecordingJob Seed(int minute)
        {
            // 旧版存下的 job.json 里没有自动转写的标记。
            var item=new RecordingJob{RecordingScope=Session.Owner,Scope=Session.Scope,Mode="diary",Phase="queued",Started=start.AddMinutes(minute),
                BusinessDay="2026-12-20",DayBasis="recording",Seconds=1,Status="已存本机 · 请选择录音保存文件夹"};
            var text=JsonNode.Parse(JsonSerializer.Serialize(item))!.AsObject();
            text.Remove("AutoTranscribe");
            File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Folder(item)).FullName,RecordingFiles.Audio),mp3);
            File.WriteAllText(Path.Combine(Folder(item),"job.json"),text.ToJsonString());
            return item;
        }

        // 以前录的两条：离线、联网、全部重试都只等着，不花钱。
        RecordingJob chosen=Seed(0),untouched=Seed(1);
        Expect(Row(chosen) is {NeedsStart:true,CanRetry:true,Failed:false,SetupHint:null} && Row(chosen).Status==RecordingFolder.Earlier,
            "Earlier recording is unclear before the first run: "+Row(chosen));
        await queue.Run(false,default);
        online=true;
        await queue.Run(false,default);
        await queue.Run(true,default);
        foreach(var item in new[]{chosen,untouched})
            Expect(library.Read(item.Id) is {Phase:"queued",AutoTranscribe:false,Attempts:0,Paused:false} && Row(item) is {NeedsStart:true,CanRetry:true,Failed:false} &&
                Row(item).Status==RecordingFolder.Earlier && queue.Notice=="可以录音","Earlier recording did not wait: "+Row(item));
        Expect(site.Processed==0 && site.Reports.Count==0,"Earlier recordings were transcribed without the owner");
        // 点一条，只转这一条。第一次断网，联网后接着走，不用再点。
        online=false;
        await queue.Run(true,default,chosen.Id);
        Expect(library.Read(chosen.Id) is {Phase:"queued",AutoTranscribe:true} && site.Processed==0,"Offline start was lost");
        online=true;
        await queue.Run(false,default);
        Expect(library.Read(chosen.Id) is {Phase:"text",ArchivePending:true,Library:""} && Row(untouched).NeedsStart && site.Processed==1,
            "Starting one earlier recording did not stay with that one");

        // 新录的自动转写。文字看得到，网站没收到任何已归档的说法。
        var job=new RecordingJob{AutoTranscribe=true,RecordingScope=Session.Owner,Scope=Session.Scope,Mode="diary",Phase="queued",Started=start.AddMinutes(2),
            BusinessDay="2026-12-20",DayBasis="recording",Seconds=1,Status="已存本机 · 等待同步"};
        var audio=Path.Combine(Directory.CreateDirectory(Folder(job)).FullName,RecordingFiles.Audio);
        File.WriteAllBytes(audio,mp3);
        job.Save(Folder(job));
        await queue.Run(false,default);
        var saved=library.Read(job.Id);
        Expect(saved is {Phase:"text",ArchivePending:true,Library:"",SyncRoot:"",Paused:false} && site.Processed==2 && site.Reports.Count==0 &&
            File.ReadAllText(Path.Combine(Folder(job),RecordingFiles.Transcript)).Contains("合成转写") && File.ReadAllBytes(audio).SequenceEqual(mp3),
            "Folderless job was not transcribed, or was reported before it was archived: "+JsonSerializer.Serialize(saved));
        var row=Row(job);
        Expect(row is {NeedsFolder:true,NeedsStart:false,Failed:false,CanRetry:false,Archived:false,SetupHint:null,InLibrary:false,PendingUpload:false} && row.Status==RecordingFolder.Unfiled &&
            row.Transcript.Length>0 && row.Places!.Any(p=>!p.Done && p.Text.Contains("网站和手机看不到")) && !row.Places!.Any(p=>p.Text.StartsWith("已存 Drive") || p.Text=="网站和手机也能看到"),
            "Folderless job claims to be archived, reported or failed: "+row);
        var receipt=File.GetLastWriteTimeUtc(Path.Combine(Folder(job),"job.json"));
        await queue.Run(false,default);
        await queue.Run(true,default,job.Id);
        Expect(site.Processed==2 && site.Reports.Count==0 && announced.SequenceEqual(new[]{RecordingFolder.Unfiled,RecordingFolder.Unfiled}) &&
            File.GetLastWriteTimeUtc(Path.Combine(Folder(job),"job.json"))==receipt,"Waiting for a folder repeated work");

        // 「转写中」只给真的在转的那条。上次中断留下的写明在等，并留着「重试」。
        Expect(working.Count==2 && working.All(w=>w) && queue.Active==null,"Queue does not say which recording it is working on");
        var stale=row with {Status="转写中",CanRetry=false,NeedsFolder=false};
        Expect(RecordingLibrary.Show(stale,false,stale.Id) is {Status:"转写中",CanRetry:false} && RecordingLibrary.Show(stale,true,null).Status=="转写中" &&
            RecordingLibrary.Show(stale,false,null) is {Status:RecordingLibrary.Queued,CanRetry:true,Failed:false} && RecordingLibrary.Show(row,false,row.Id)==row,
            "Interrupted recording looks busy or has no retry");

        // 选好文件夹：转过的只归档，再各报一次；以前没转的照旧版的规矩开始整理。
        site.Archived=()=>Directory.GetFiles(Path.Combine(store,"later"),RecordingFiles.Transcript,SearchOption.AllDirectories).Length;
        RecordingFolder.Select(store,Session.Owner,Path.Combine(store,"later"));
        await queue.Run(false,default);
        await queue.Run(false,default);
        Expect(site.Processed==3 && site.Reports.Order().SequenceEqual(new[]{chosen,untouched,job}.Select(j=>j.RecordingUuid).Order()) && announced.Count==3,
            $"Choosing a folder later repeated a transcription or report: {site.Processed} transcriptions, {site.Reports.Count} reports, {announced.Count} notices");
        foreach(var item in new[]{chosen,untouched,job}){
            saved=library.Read(item.Id);
            var target=RecordingFolder.DirectoryFor(RecordingFolder.Selected(store,Session.Owner)!,saved);
            Expect(saved is {Phase:"done",ArchivePending:false,Library:"done"} && Row(item) is {Archived:true,InLibrary:true,NeedsStart:false,NeedsFolder:false} &&
                Directory.GetFiles(target).Length==4 && File.ReadAllBytes(Path.Combine(target,RecordingFiles.Audio)).SequenceEqual(mp3) &&
                Manifest(File.ReadAllText(Path.Combine(target,RecordingFiles.Info)))["content_complete"]!.GetValue<bool>(),
                "Archive incomplete after choosing a folder: "+JsonSerializer.Serialize(saved));
        }
    }

    private sealed class FolderlessSite:HttpMessageHandler
    {
        internal int Processed;
        internal readonly List<string> Reports=new();
        internal Func<int> Archived=()=>0;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
        {
            static HttpResponseMessage Ok(object data)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new {data}))};
            if(request.RequestUri!.Host!="haoduoyu.xyz" || request.Headers.GetValues("X-Recording-Owner").Single()!=Session.Owner)
                throw new Exception("Folderless audio left for "+request.RequestUri);
            switch(request.RequestUri.AbsolutePath){
                case "/api/v1/recording/process":Processed++;return Ok(new {transcript="0:00 合成转写",analysis="## 合成标题\n\n要点"});
                case "/api/v1/recordings/enabled":return Ok(new {enabled=true});
                case "/api/v1/recordings" when request.Method==HttpMethod.Post:
                    var body=JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancel))!;
                    Expect(body["drive_path"]!.GetValue<string>().StartsWith("好多鱼录音/01-语音速记/2026-12/"),"Report must name the archive place");
                    Expect(Archived()==3,"Reported before the files were in the chosen folder");
                    Reports.Add(body["id"]!.GetValue<string>());return Ok(new {version=1});
                default:throw new Exception("Unexpected route "+request.RequestUri);
            }
        }
    }

    private static async Task MidnightReply(string root,byte[] mp3)
    {
        var now=new DateTimeOffset(2026,12,17,23,59,59,TimeSpan.FromHours(8));
        using var http=new HttpClient(new GoogleFixture());
        var reporter=new RecordingReporter(root,http){Identity=Session,Now=()=>now,NoteTimeout=TimeSpan.FromMilliseconds(100)};
        var (job,dir)=Done(root,root,"note",now,"2026-12-17","0:00 原文","## 摘要",mp3);
        job.Library="done";
        var late=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent=new List<RecordingNote>();
        reporter.SaveNote=(note,_)=>{sent.Add(note);return late.Task;};
        await reporter.Publish(job,dir,default);
        now=now.AddSeconds(2);
        late.SetResult(true);
        var retry=RecordingJob.Read(Path.Combine(dir,"job.json"))!;
        File.WriteAllText(Path.Combine(dir,RecordingFiles.Transcript),"0:00 后来的文本");
        reporter.SaveNote=(note,_)=>{sent.Add(note);return Task.FromResult(true);};
        await reporter.Publish(retry,dir,default);
        Expect(sent.Count==2 && sent[0]==sent[1] && sent[0].Text=="原文" && retry.NoteSaved &&
            retry.NoteDate=="2026-12-17" && retry.PendingNoteText==null,"Midnight replay changed the original PUT");

        // A timeout is ambiguous. Only the server's explicit rejection permits a new date.
        var (missing,folder)=Done(root,root,"note",now.AddSeconds(-2),"2026-12-17","0:00 另一条","## 摘要",mp3);
        missing.Library="done";
        missing.NoteDate="2026-12-17";
        sent.Clear();
        reporter.SaveNote=(note,_)=>{sent.Add(note);if(sent.Count==1)throw new NoteDayRejected();return Task.FromResult(true);};
        await reporter.Publish(missing,folder,default);
        Expect(missing.NoteSaved && sent.Count==2 && sent[0].Id==sent[1].Id && sent[1].Date=="2026-12-18" &&
            sent[1].Text=="12月17日 23:59 的录音\n另一条","Explicit today-only rejection stuck");
    }

    private sealed class NoteApi(string scenario):HttpMessageHandler
    {
        internal readonly List<JsonElement> Puts=new();
        internal int Reads;
        internal bool Recovered;
        internal string? Reported;
        private string owner=Session.Owner;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
        {
            static HttpResponseMessage Json(int status,object value)=>new((HttpStatusCode)status){Content=new StringContent(JsonSerializer.Serialize(value))};
            var path=request.RequestUri!.AbsolutePath;
            Expect(request.Headers.GetValues("Cookie").Single()=="matrix_session="+new string('a',64),"Unpinned note cookie");
            if(path=="/api/v1/auth/me")return Json(200,new {data=new {login=true,recordingScope=owner}});
            Expect(request.Headers.GetValues("X-Recording-Owner").Single()==Session.Owner,"Missing recording owner");
            if(path=="/api/v1/recordings/enabled")return Json(200,new {data=new {enabled=true}});
            if(path=="/api/v1/recordings" && request.Method==HttpMethod.Post){
                var report=JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(cancel));
                Reported=report.GetProperty("note_entry_id").GetString();
                return Json(200,new {data=new {version=1}});
            }
            Expect(path.StartsWith("/api/v1/note-entries/") && request.Headers.GetValues("X-Note-Labels-Version").Single()=="3","Note contract");
            var id=path.Split('/').Last();
            if(request.Method==HttpMethod.Put){
                var put=JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(cancel));
                Puts.Add(put);
                Expect(put.GetProperty("save_id").GetString()==id && put.GetProperty("version").GetInt32()==0,"Overwriting existing note");
                if(scenario=="midnight")return Puts.Count==1
                    ?Json(400,new {error=new {code="NOTES_TODAY_ONLY"}}):Json(200,new {data=new {id}});
                if(scenario=="switch")owner=new string('6',64);
                return Json(409,new {error=new {code=scenario=="legacy"?"IDEMPOTENCY_CONFLICT":"VERSION_CONFLICT"}});
            }
            Expect(request.Method==HttpMethod.Get,"Unexpected note mutation");
            Reads++;
            if(!Recovered && scenario=="missing")return Json(404,new {error=new {code="NOT_FOUND"}});
            if(!Recovered && scenario=="mismatch")id=Guid.NewGuid().ToString("D");
            return Json(200,new {data=new {id,category="life",version=2,can_edit=Recovered || scenario!="readonly",date="2026-12-17",
                deleted=scenario=="deleted",text="网页上后来修改的原文"}});
        }
    }

    private static async Task NoteReplay(string root,byte[] mp3)
    {
        var cookies=SiteLogin.Cookies;
        SiteLogin.Cookies=()=>Task.FromResult<string?>("matrix_session="+new string('a',64));
        try{
            foreach(string scenario in new[]{"midnight","edited","deleted","legacy","missing","mismatch","readonly","switch"}){
                string store=Directory.CreateDirectory(Path.Combine(root,"replay-"+scenario)).FullName;
                var api=new NoteApi(scenario);
                using var http=new HttpClient(new SiteLoginHandler(api));
                var queue=new RecordingQueue(store,http,_=>throw new Exception("Unexpected Drive call"),()=>true);
                queue.Reporter.Identity=Session;
                queue.Reporter.UseNotes(http);
                var start=new DateTimeOffset(2026,12,17,23,59,59,TimeSpan.FromHours(8));
                queue.Reporter.Now=()=>start.AddSeconds(2);
                var (job,dir)=Done(store,store,"note",start,"2026-12-17","0:00 原文","## 摘要",mp3);
                job.NoteEntryId=Guid.NewGuid().ToString("D");
                job.NoteDate=scenario=="legacy"?"2026-12-18":"2026-12-17";
                job.Save(dir);
                RecordingJob Read()=>RecordingJob.Read(Path.Combine(dir,"job.json"))!;
                await queue.Run(false,default);
                if(scenario=="midnight"){
                    Expect(api.Puts.Count==2 && api.Reads==0 && api.Puts[0].GetProperty("date").GetString()=="2026-12-17" &&
                        api.Puts[1].GetProperty("date").GetString()=="2026-12-18" &&
                        api.Puts.All(p=>p.GetProperty("save_id").GetString()==job.NoteEntryId) &&
                        api.Puts[1].GetProperty("text").GetString()=="12月17日 23:59 的录音\n原文","Real today-only HTTP response did not advance the note");
                }else if(scenario is "missing" or "mismatch" or "readonly" or "switch"){
                    await queue.Run(false,default);
                    await queue.Run(true,default);
                    var row=new RecordingLibrary(store,Session).List().Single();
                    Expect(Read() is {NoteSaved:false,NoteNeedsCheck:true,PendingNoteText:"原文"} && row.CanRetry &&
                        row.Status.Contains("暂停补传") && api.Puts.Count==1 && api.Reads==(scenario=="switch"?0:1) &&
                        api.Reported==null && File.ReadAllBytes(Path.Combine(dir,RecordingFiles.Audio)).SequenceEqual(mp3),"Unverified conflict retried or lost audio: "+scenario);
                    if(scenario=="switch")continue;
                    api.Recovered=true;
                    await queue.Run(true,default,job.Id);
                    Expect(api.Puts.Count==1 && api.Reads==2,"Manual retry must only read the note");
                }else Expect(api.Reads==1 && api.Puts.Count==1,"Conflict replay wrote the note twice");
                var saved=Read();
                Expect(saved.NoteSaved && !saved.NoteNeedsCheck && saved.PendingNoteText==null &&
                    saved.NoteDate==(scenario=="midnight"?"2026-12-18":"2026-12-17") && saved.NoteDeleted==(scenario=="deleted") &&
                    saved.Library=="done" && api.Reported==job.NoteEntryId,"Note confirmation failed: "+scenario);
            }
        }finally{SiteLogin.Cookies=cookies;}
    }

    private static async Task PendingChoice(string root,byte[] mp3)
    {
        var store=Directory.CreateDirectory(Path.Combine(root,"pending-choice")).FullName;
        var library=new RecordingLibrary(store);
        using var http=new HttpClient(new GoogleFixture());
        var queue=new RecordingQueue(store,http,_=>throw new Exception("Access before classification"),()=>false);
        queue.Reporter.Identity=Session;
        var job=new RecordingJob{RecordingScope=Session.Owner,NeedsClassification=true,Seconds=601,Started=new DateTimeOffset(2026,12,16,16,1,0,TimeSpan.Zero)};
        var dir=Directory.CreateDirectory(library.DirectoryFor(job.Id)).FullName;
        var path=Path.Combine(dir,RecordingFiles.Audio);
        File.WriteAllBytes(path,mp3);
        job.AwaitChoice();
        job.Save(dir);
        await queue.Run(true,default,job.Id);
        Expect(library.List().Single() is {Unclassified:true,CanRetry:false,HasAudio:true,Failed:false},"Retry consumed local audio");
        try{
            await queue.Classify(job.Id,"note",false,"",default);
            throw new Exception("Overlong note accepted");
        }catch(RecordingIssue){}
        await queue.Classify(job.Id,"diary",true,"",default);
        try{
            await queue.Classify(job.Id,"long",false,"",default);
            throw new Exception("Reclassified a queued job");
        }catch(RecordingIssue){}
        Expect(library.Read(job.Id) is {Mode:"diary",BusinessDay:"2026-12-16",DayBasis:"manual",Phase:"queued",Paused:false} &&
            File.ReadAllBytes(path).SequenceEqual(mp3),"Classification changed the original or used the wrong day");
    }

    internal static async Task Run(string root,byte[] mp3)
    {
        await AccountIsolation(root,mp3);
        await ArchiveOwners(root,mp3);
        await MidnightReply(root,mp3);
        await NoteReplay(root,mp3);
        await PendingChoice(root,mp3);
        await WithoutFolder(root,mp3);
        // 日记和随手记的正文去掉时间点和分段标记，长录音保留。
        var plain=RecordingFiles.Plain("【0:00 起】\n0:00 第一段。\n\n[0:31] 第二段 （1:02） 继续。\n\n【8:00 起】\n8:00：第三段\r\n");
        Expect(plain=="第一段。\n\n第二段 继续。\n\n第三段","Timestamps not removed: "+plain);
        Expect(RecordingReporter.Clip(" a\u0001b\u0007\tc"+new string('长',50),5)=="ab\tc长" && RecordingReporter.Clip("x\ud800y",10)=="x\ufffdy",
            "Control characters, lone surrogates or clipping");

        // 四件套：随手记和日记进 01-语音速记，长录音进 02-长录音；本条说明写上模式和算进哪天。
        var mount=Directory.CreateDirectory(Path.Combine(root,"mode-mount","好多鱼录音")).FullName;
        var source=Directory.CreateDirectory(Path.Combine(root,"mode-source")).FullName;
        var midnight=new DateTimeOffset(2026,12,10,0,30,0,TimeSpan.FromHours(8));
        foreach(var (mode,day,title,folder,type,expectedTitle) in new[]{
            ("note","2026-12-10","","01-语音速记","note_audio","合成标题"),
            ("diary","2026-12-09","","01-语音速记","audio","合成标题"),
            ("long","2026-12-10","读书会 第 3 期","02-长录音","local_audio","读书会 第 3 期")})
        {
            var (job,dir)=Done(source,mount,mode,midnight,day,"0:00 合成转写\n\n0:05 第二句","## 合成标题\n\n要点",mp3,title);
            job.Phase="text";job.SyncRoot="";
            await RecordingFolder.Archive(mount,job,dir,true,default);
            var target=RecordingFolder.DirectoryFor(mount,job);
            Expect(target==Path.Combine(mount,folder,"2026-12",job.FolderName) && Directory.GetFiles(target).Length==4,"Wrong archive folder for "+mode+": "+target);
            var info=Manifest(File.ReadAllText(Path.Combine(target,RecordingFiles.Info)));
            Expect(info["classification"]!.GetValue<string>()==folder && info["note_type"]!.GetValue<string>()==type &&
                info["mode"]!.GetValue<string>()==mode && info["business_day"]!.GetValue<string>()==day &&
                info["day_basis"]!.GetValue<string>()==(day=="2026-12-09"?"manual":"recording") && info["source"]!.GetValue<string>()=="desktop" &&
                info["title"]!.GetValue<string>()==expectedTitle && info["duration_ms"]!.GetValue<long>()==61400 &&
                info["recording_id"]!.GetValue<string>()==job.RecordingUuid &&
                info["files"]!.AsArray().All(f=>f!["path"]!.GetValue<string>().StartsWith(folder+"/2026-12/"+job.FolderName+"/")),
                "Unexpected description for "+mode+": "+info.ToJsonString());
            Expect(job.DrivePath=="好多鱼录音/"+folder+"/2026-12/"+job.FolderName,"Drive path for "+mode);
        }
        var (legacy,legacyDir)=Done(source,mount,"",midnight,"","0:00 旧录音","## 旧录音",mp3);
        legacy.SyncRoot="";
        await RecordingFolder.Archive(mount,legacy,legacyDir,true,default);
        var legacyInfo=Manifest(File.ReadAllText(Path.Combine(RecordingFolder.DirectoryFor(mount,legacy),RecordingFiles.Info)));
        Expect(!legacyInfo.ContainsKey("mode") && legacyInfo["note_type"]!.GetValue<string>()=="audio" && legacyInfo["classification"]!.GetValue<string>()=="01-语音速记",
            "Recordings from 3.9.7 must keep the previous description");

        // Drive 接口：02-长录音下的月份目录单独记，不会和 01-语音速记 的混用。
        var driveRoot=Directory.CreateDirectory(Path.Combine(root,"mode-drive")).FullName;
        var google=new GoogleFixture();
        using(var googleHttp=new HttpClient(google)){
            var drive=new RecordingDrive(googleHttp,"synthetic-token",driveRoot);
            foreach(var mode in new[]{"diary","long"}){
                var (job,dir)=Done(driveRoot,"",mode,midnight,"2026-12-10","0:00 合成","## 合成",mp3);
                job.Phase="queued";job.SyncRoot="";job.Save(dir);
                await drive.Archive(job,dir,false,default);
                Expect(google.Description()["classification"]!.GetValue<string>()==RecordingModes.Folder(mode),"Drive description classification for "+mode);
            }
            var folders=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(driveRoot,"folders-test.json")))!;
            Expect(folders.ContainsKey("type-01-语音速记") && folders.ContainsKey("type-02-长录音") && folders.ContainsKey("month-2026-12") &&
                folders.ContainsKey("month-02-长录音-2026-12") && folders["month-2026-12"]!=folders["month-02-长录音-2026-12"],
                "Drive month folders are shared between modes: "+string.Join(",",folders.Keys));
        }

        // 报给网站录音库：开关关着、接口 503 时安静地等；开了以后按网站的规则报一次。
        var store=Directory.CreateDirectory(Path.Combine(root,"mode-store")).FullName;
        var site=new LibraryFixture{Enabled=false};
        using var web=new HttpClient(site);
        var clock=new DateTimeOffset(2026,12,10,9,0,0,TimeSpan.FromHours(8));
        var reporter=new RecordingReporter(store,web){Identity=Session,Now=()=>clock};
        var (diary,diaryDir)=Done(store,mount,"diary",new DateTimeOffset(2026,12,10,0,40,0,TimeSpan.FromHours(8)),"2026-12-09",
            "【0:00 起】\n0:00 今天把绿萝换了大盆。\n\n【8:00 起】\n8:00 晚上想早点睡。","## 给绿萝换盆\n\n换了大盆。",mp3);
        await reporter.Publish(diary,diaryDir,default);
        Expect(site.Posts.Count==0 && diary.Library=="" && site.EnabledCalls==1,"Switched-off library received a report");
        await reporter.Publish(diary,diaryDir,default);
        Expect(site.EnabledCalls==1,"Switch state should be cached between queue runs");
        site.EnabledStatus=503;clock=clock.AddMinutes(11);
        await reporter.Publish(diary,diaryDir,default);
        Expect(site.Posts.Count==0 && diary.Library=="" && diary.Status=="整理好了","Unavailable library changed the recording");
        site.EnabledStatus=200;site.Enabled=true;clock=clock.AddMinutes(11);
        await reporter.Publish(diary,diaryDir,default);
        var report=site.Posts.Single();
        Expect(report["mode"]!.GetValue<string>()=="diary" && report["source"]!.GetValue<string>()=="desktop" &&
            report["id"]!.GetValue<string>()==diary.RecordingUuid && report["business_day"]!.GetValue<string>()=="2026-12-09" &&
            report["day_basis"]!.GetValue<string>()=="manual" && report["transcript"]!.GetValue<string>()=="今天把绿萝换了大盆。\n\n晚上想早点睡。" &&
            report["organize_md"]!.GetValue<string>()=="## 给绿萝换盆\n\n换了大盆。" && report["drive_path"]!.GetValue<string>()==diary.DrivePath &&
            report["started_at"]!.GetValue<long>()==diary.Started.ToUnixTimeMilliseconds() && report["duration_ms"]!.GetValue<long>()==61400 &&
            !report.ContainsKey("title") && !report.ContainsKey("note_entry_id"),"Unexpected diary report: "+report.ToJsonString());
        var saved=JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(Path.Combine(diaryDir,"job.json")))!;
        Expect(saved.Library=="done" && saved.LibraryVersion==1 && !RecordingReporter.Pending(saved),"Report receipt not saved");
        await reporter.Publish(saved,diaryDir,default);
        Expect(site.Posts.Count==1,"Reported recording sent twice");

        // 网站暂时出错：过 15 分钟再试；时长按模式上限报，名字和带时间点的转写都带上。
        var (lecture,lectureDir)=Done(store,mount,"long",clock.AddHours(-2),"2026-12-10","0:00 第一讲\n\n30:00 第二讲","## 利率\n\n要点",mp3,"读书会 第 3 期",3600.7);
        site.PostStatus=500;
        await reporter.Publish(lecture,lectureDir,default);
        Expect(lecture.Library=="" && lecture.LibraryRetryAfter==clock.AddMinutes(15) && site.Posts.Count==2,"Server error not retried later");
        await reporter.Publish(lecture,lectureDir,default);
        Expect(site.Posts.Count==2,"Retried before the wait");
        site.PostStatus=200;clock=clock.AddMinutes(16);
        await reporter.Publish(lecture,lectureDir,default);
        var long_=site.Posts.Last();
        Expect(lecture.Library=="done" && long_["title"]!.GetValue<string>()=="读书会 第 3 期" && long_["duration_ms"]!.GetValue<long>()==3_600_000 &&
            long_["transcript"]!.GetValue<string>()=="0:00 第一讲\n\n30:00 第二讲" && long_["drive_path"]!.GetValue<string>().StartsWith("好多鱼录音/02-长录音/"),
            "Unexpected long report: "+long_.ToJsonString());

        // 网站明确不收：记下原因，不再每分钟重试。
        var (rejected,rejectedDir)=Done(store,mount,"diary",clock.AddHours(-1),"2026-12-10","0:00 一句","## 一句",mp3);
        site.PostStatus=400;
        await reporter.Publish(rejected,rejectedDir,default);
        Expect(rejected.Library=="rejected:VALIDATION_ERROR" && !RecordingReporter.Pending(rejected),"Rejected report should stop: "+rejected.Library);
        site.PostStatus=200;

        // 随手记：先存进碎碎念（网站没打开时等下次，编号不变），再带上碎碎念编号报给网站。隔天才存的写明哪天录的。
        var notes=new List<RecordingNote>();
        bool websiteOpen=false;
        reporter.SaveNote=(saving,_)=>{notes.Add(saving);return Task.FromResult(websiteOpen);};
        var (note,noteDir)=Done(store,mount,"note",new DateTimeOffset(2026,12,9,21,48,0,TimeSpan.FromHours(8)),"2026-12-09",
            "0:00 下午三点去楼下取快递。","## 取快递\n\n下午三点去楼下取快递。",mp3);
        int before=site.Posts.Count;
        await reporter.Publish(note,noteDir,default);
        var pending=JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(Path.Combine(noteDir,"job.json")))!;
        Expect(site.Posts.Count==before && !pending.NoteSaved && Guid.TryParseExact(pending.NoteEntryId,"D",out _) && pending.NoteDate=="2026-12-10",
            "随手记 reported before its 碎碎念 was saved");
        websiteOpen=true;
        await reporter.Publish(pending,noteDir,default);
        Expect(notes.Count==2 && notes.All(n=>n.Id==pending.NoteEntryId && n.Date=="2026-12-10") &&
            notes[1].Text=="12月9日 21:48 的录音\n下午三点去楼下取快递。","Unexpected 碎碎念: "+notes[1].Text);
        var noteReport=site.Posts.Last();
        Expect(pending.NoteSaved && pending.Library=="done" && noteReport["note_entry_id"]!.GetValue<string>()==pending.NoteEntryId &&
            noteReport["mode"]!.GetValue<string>()=="note" && noteReport["transcript"]!.GetValue<string>()=="下午三点去楼下取快递。",
            "随手记 report missing its 碎碎念 id");
        Expect(RecordingReporter.NoteText(new RecordingJob{Started=clock,BusinessDay=clock.ToString("yyyy-MM-dd")},"0:00 今天的",clock.ToString("yyyy-MM-dd"))=="今天的",
            "Same-day 碎碎念 must not carry a date");
        // 网站页面卡住：存碎碎念等到上限就放手，不报网站，录音队列接着处理别的；下次用同一个编号再存。
        var (stuck,stuckDir)=Done(store,mount,"note",clock.AddMinutes(-5),"2026-12-10","0:00 买两斤青菜。","## 买青菜",mp3);
        reporter.SaveNote=(_,_)=>new TaskCompletionSource<bool>().Task;
        reporter.NoteTimeout=TimeSpan.FromMilliseconds(200);
        int stuckPosts=site.Posts.Count;
        var waited=System.Diagnostics.Stopwatch.StartNew();
        await reporter.Publish(stuck,stuckDir,default);
        Expect(waited.Elapsed<TimeSpan.FromSeconds(10) && !stuck.NoteSaved && Guid.TryParseExact(stuck.NoteEntryId,"D",out _) && site.Posts.Count==stuckPosts,
            "A stuck 碎碎念 save held the queue or was reported");
        var places=RecordingLibrary.Places(pending);
        Expect(places.Any(p=>p.Done && p.Text=="已存进 12月10日 的碎碎念") && places.Any(p=>p.Text=="网站和手机也能看到") &&
            places.Any(p=>p.Text=="已存 Drive：好多鱼录音 / 01-语音速记 / 2026-12"),"List does not show where 随手记 went");
        var entry=new RecordingLibrary(store).List().Single(r=>r.Id==pending.Id);
        Expect(entry.Mode=="note" && entry.InLibrary && entry.Status=="整理好了","List entry mode or library flag");

        // 本机删掉报过的：联网时把网站那条放进「最近删除」。开关关着时先记着，开了再删。
        var queue=new RecordingQueue(store,web,_=>Task.FromResult<string?>(null),()=>true,syncFolder:_=>mount);
        queue.Reporter.Identity=Session;
        var queueClock=clock;
        queue.Reporter.Now=()=>queueClock;
        await queue.Delete(saved.Id,false,default);
        var tombstone=Path.Combine(store,"library-deletes",saved.Id+".json");
        Expect(File.Exists(tombstone) && !Directory.Exists(diaryDir),"Deletion was not remembered for the website");
        site.Enabled=false;
        await queue.Run(false,default);
        Expect(File.Exists(tombstone) && site.Deletes.Count==0,"Switched-off library lost the pending deletion");
        site.Enabled=true;queueClock=queueClock.AddMinutes(11);
        await queue.Run(false,default);
        Expect(!File.Exists(tombstone) && site.Deletes.Single()==saved.RecordingUuid+" {\"version\":1}","Website copy was not moved to 最近删除");
        await queue.Delete(rejected.Id,false,default);
        Expect(!File.Exists(Path.Combine(store,"library-deletes",rejected.Id+".json")),"Unreported recording should not touch the website");
        Console.WriteLine("Recording modes: folders, descriptions, 碎碎念, website library reports, retries and deletions verified.");
    }
}

/// <summary>合成的网站录音库，规则照网站 src/recordings.mjs 的 POST /recordings（source=desktop 带 drive_path）。</summary>
sealed class LibraryFixture:HttpMessageHandler
{
    internal bool Enabled=true;
    internal int EnabledStatus=200,PostStatus=200,EnabledCalls;
    internal readonly List<JsonObject> Posts=new();
    internal readonly List<string> Deletes=new();
    private readonly Dictionary<string,int> versions=new();
    private static readonly string[] Allowed=["id","mode","source","started_at","duration_ms","business_day","day_basis","title","transcript","note_entry_id","organize_md","drive_path"];

    private static void Validate(JsonObject body)
    {
        void Fail(string why)=>throw new Exception("Website would reject the report: "+why+" "+body.ToJsonString());
        if(body.Select(p=>p.Key).Any(k=>!Allowed.Contains(k)))Fail("unknown field");
        if(!Regex.IsMatch(body["id"]?.GetValue<string>()??"","^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$"))Fail("id");
        var mode=body["mode"]?.GetValue<string>();
        if(mode is not ("note" or "diary" or "long") || body["source"]?.GetValue<string>()!="desktop")Fail("mode or source");
        long started=body["started_at"]!.GetValue<long>(),duration=body["duration_ms"]!.GetValue<long>();
        if(duration<0 || duration>(mode=="note"?10:mode=="diary"?30:60)*60_000L)Fail("TOO_LONG");
        var recorded=DateTimeOffset.FromUnixTimeMilliseconds(started).ToOffset(TimeSpan.FromHours(8));
        var day=body["business_day"]?.GetValue<string>()??recorded.ToString("yyyy-MM-dd");
        var basis=day==recorded.ToString("yyyy-MM-dd")?"recording":day==recorded.AddDays(-1).ToString("yyyy-MM-dd")?"manual":null;
        if(basis==null || body["day_basis"] is {} given && given.GetValue<string>()!=basis)Fail("business day");
        bool Text(string key,int max,bool required){
            var value=body[key]?.GetValue<string>();
            if(value==null)return !required;
            return value.Length>0 && !Regex.IsMatch(value,@"[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]") && value.Trim().EnumerateRunes().Count()<=max;
        }
        if(!Text("title",40,false) || !Text("transcript",200000,true) || !Text("organize_md",60000,false))Fail("text");
        var path=body["drive_path"]?.GetValue<string>()??"";
        if(path.Length is 0 or >300 || path.Contains("..") || path.Any(char.IsControl))Fail("drive_path");
        if(body["note_entry_id"] is {} noteId && (mode!="note" || !Guid.TryParseExact(noteId.GetValue<string>(),"D",out _)))Fail("note_entry_id");
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
    {
        var uri=request.RequestUri!;
        if(uri.Host!="haoduoyu.xyz" || request.Headers.GetValues("X-Recording-Owner").Single()!=ModeTests.Session.Owner || request.Headers.GetValues("X-Public-Business").Single()!="1" ||
            request.Headers.GetValues("Origin").Single()!="https://haoduoyu.xyz")throw new Exception("Library request without website headers");
        HttpResponseMessage Json(int status,object value)=>new((HttpStatusCode)status){Content=new StringContent(JsonSerializer.Serialize(value))};
        if(uri.AbsolutePath=="/api/v1/recordings/enabled" && request.Method==HttpMethod.Get){
            EnabledCalls++;
            return EnabledStatus!=200?new((HttpStatusCode)EnabledStatus):Json(200,new {data=new {enabled=Enabled}});
        }
        if(!Enabled)return Json(404,new {error=new {code="NOT_FOUND",message="录音接口不存在"}});
        if(uri.AbsolutePath=="/api/v1/recordings" && request.Method==HttpMethod.Post){
            if(request.Content?.Headers.ContentType?.MediaType!="application/json")throw new Exception("Report is not JSON");
            var body=JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancel))!.AsObject();
            Posts.Add(body);
            if(PostStatus!=200)return Json(PostStatus,new {error=new {code=PostStatus==400?"VALIDATION_ERROR":"INTERNAL_ERROR",message="合成错误"}});
            Validate(body);
            var id=body["id"]!.GetValue<string>();
            versions[id]=1;
            return Json(200,new {data=new {id,mode=body["mode"]!.GetValue<string>(),version=1,drive_state="done",deleted_at=(long?)null}});
        }
        var one=Regex.Match(uri.AbsolutePath,"^/api/v1/recordings/([0-9a-f-]{36})$");
        if(one.Success){
            var id=one.Groups[1].Value;
            if(!versions.TryGetValue(id,out var version))return Json(404,new {error=new {code="NOT_FOUND",message="没有这条录音"}});
            if(request.Method==HttpMethod.Get)return Json(200,new {data=new {id,version,deleted_at=(long?)null}});
            if(request.Method==HttpMethod.Delete){
                Deletes.Add(id+" "+await request.Content!.ReadAsStringAsync(cancel));
                versions.Remove(id);
                return Json(200,new {data=new {id,version=version+1,deleted_at=1}});
            }
        }
        throw new Exception("Unexpected library route "+request.Method+" "+uri.AbsolutePath);
    }
}
