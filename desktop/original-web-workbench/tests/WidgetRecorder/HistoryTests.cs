using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Recorder;
using Haoduoyu.OriginalUi.Policy;

internal sealed class HistoryTests : HttpMessageHandler
{
    private const string Play="abcde123-0000-4111-8111-000000000001";
    private const string Detail="abcde123-0000-4111-8111-000000000002";
    private static readonly string Owner=ModeTests.Session.Owner;
    private byte[] audio=new byte[512*1024+27];
    private string login=Owner;
    private object flag=new {enabled=true};
    private HttpStatusCode? flagError;
    private bool expireOnFlag,expired,denyAudio,damaged;
    private int disconnectAt;
    private int parts,identityChecks,probes;
    private int details;
    private bool wrongId;
    private HttpStatusCode? detailError;
    private static void Expect(bool ok,string message){if(!ok)throw new Exception("History: "+message);}

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
    {
        Task<HttpResponseMessage> Json(object data)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(JsonSerializer.Serialize(new {data}))});
        var uri=request.RequestUri!;
        Expect(request.Method==HttpMethod.Get && uri.GetLeftPart(UriPartial.Authority)=="https://haoduoyu.xyz","only site GET");
        Expect(request.Headers.GetValues("Cookie").Single()=="matrix_session=synthetic","expected the fixture session");
        if(uri.AbsolutePath=="/api/v1/auth/me"){
            identityChecks++;
            if(expired)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            return Json(new {login=true,recordingScope=login});
        }
        Expect(request.Headers.CacheControl?.NoStore==true && request.Headers.GetValues("X-Diary-Owner").Single()==Owner,"owner and cache");
        if(uri.AbsolutePath=="/api/v1/recordings/enabled"){
            probes++;
            if(expireOnFlag)expired=true;
            if(flagError is {} status)return Task.FromResult(new HttpResponseMessage(status));
            return Json(flag);
        }
        if(uri.AbsolutePath=="/api/v1/history-recordings"){
            const string list="?results=1&group=clue&offset=";
            if(uri.Query==list+"0")
                return Json(new {result_version=1,items=new object[]{
                    new {title="保留的手改名",date="2018-03-04",original_title="原题",download_title="下载原名",status="normal",play=Play,extension=".mp3",
                        result_status="ready",detail_id=Detail,transcript="列表不能带到页面",ai_summary="不能出现在目录"},
                    new {title="待听",status="decode_anomaly",result_status="needs_review",detail_id=Play},
                    new {title="缺件",status="missing_audio",result_status="ready",detail_id=Play},
                    new {title="无效编号",status="normal",result_status="ready",detail_id="../private"}}});
            Expect(uri.Query==list+"25&q=a%26b&pending=1" || uri.Query==list+"0&from=2018-01-01&to=2018-12-31","unexpected list filters");
            return Json(new {items=new object[]{
                new {title="合成异常原件",status="duration_anomaly",review="legacy_md5",raw_date_hint="某年春季",duration_ms=1234,play=Play,extension=".MP3",result_status="ready",detail_id=Detail},
                new {title="缺件",status="missing_audio",play=Play,extension=".mp3"},
                new {title="不支持",status="normal",play=Play,extension=".exe"}},next=50});
        }
        if(uri.AbsolutePath=="/api/v1/history-recordings/details/"+Detail){
            details++;
            if(detailError is {} failure)return Task.FromResult(new HttpResponseMessage(failure));
            return Json(new {result_version=1,result_status="ready",detail_id=wrongId?Play:Detail,
                transcript=new string('鱼',120000)+"\n尾",ai_summary="摘要\n第二段"});
        }
        Expect(uri.AbsolutePath=="/api/v1/history-recordings/audio/"+Play,"unexpected route");
        if(denyAudio)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        if(++parts==disconnectAt)throw new HttpRequestException("Synthetic disconnect");
        var range=request.Headers.Range!.Ranges.Single();
        long start=range.From!.Value,end=Math.Min(Math.Min(audio.Length-1,start+512*1024-1),range.To??long.MaxValue);
        var content=new ByteArrayContent(audio,(int)start,(int)(end-start+1));
        content.Headers.ContentType=new MediaTypeHeaderValue("audio/mpeg");
        content.Headers.ContentRange=new ContentRangeHeaderValue(start,end,audio.Length+(damaged && start>0?1:0));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent){Content=content});
    }

    internal static async Task Check(string dir)
    {
        var site=new HistoryTests();
        new Random(42).NextBytes(site.audio);
        using var client=new HttpClient(new SiteLoginHandler(site));
        var old=SiteLogin.Cookies;
        var rejected=SiteLogin.RecordingRejected;
        int rejections=0;
        SiteLogin.RecordingRejected=_=>rejections++;
        SiteLogin.Cookies=()=>Task.FromResult<string?>("matrix_session=synthetic");
        try{
            var reader=new HistoryRecordings(client,Owner);
            foreach(var status in new[]{HttpStatusCode.Unauthorized,HttpStatusCode.Forbidden,HttpStatusCode.NotFound}){
                site.flagError=status;
                int checks=site.identityChecks,probes=site.probes;
                Expect(!await reader.Enabled(default) && rejections==0,"optional probe ended a valid session");
                Expect(site.probes==probes+1 && site.identityChecks==checks+(status==HttpStatusCode.NotFound?1:2),
                    "denied probe retried or identity not checked");
            }
            site.flagError=HttpStatusCode.Forbidden;
            site.expireOnFlag=true;
            Expect(!await reader.Enabled(default) && rejections==1,"expired session during probe");
            int sent=site.probes;
            Expect(!await reader.Enabled(default) && rejections==2 && site.probes==sent,"probe after logout");
            site.expireOnFlag=site.expired=false;
            site.flagError=null;
            Expect(!await reader.Enabled(default),"legacy server");
            site.flag=new {enabled=true,diaryPage=true,diaryScope=Owner,historyRecordings=false};
            Expect(!await reader.Enabled(default),"disabled");
            site.flag=new {enabled=true,diaryPage=true,diaryScope="other",historyRecordings=true};
            Expect(!await reader.Enabled(default),"different owner");
            site.flag=new {enabled=true,diaryPage=true,diaryScope=Owner,historyRecordings=true};
            Expect(await reader.Enabled(default),"verified owner");
            await reader.List("","2018-01-01","2018-12-31",false,0,default);
            var page=await reader.List("a&b","2018-01-01","2018-12-31",true,25,default);
            Expect(page.Next==50 && page.Items[0] is {Play:Play,Hint:"某年春季",Duration:1234,DetailId:null,SaveName:"合成异常原件.MP3"} &&
                page.Items.Skip(1).All(row=>row.Play==null) && site.parts==0,"metadata only");
            page=await reader.List("","","",false,0,default);
            Expect(page.Version==1 && page.Items[0] is {DetailId:Detail,Title:"保留的手改名",OriginalTitle:"原题",SaveName:"下载原名 2018-03-04.mp3"}
                && page.Items.Skip(1).All(row=>row.DetailId==null) && !JsonSerializer.Serialize(page).Contains("transcript")
                && !JsonSerializer.Serialize(page).Contains("ai_summary") && site.details==0 && site.parts==0,"no body in index");
            const string day="2026-12-31";
            Expect(DownloadPolicy.AudioName(new string('甲',100)+day,day,".mp3")==new string('甲',88)+" "+day+".mp3",
                "keep dated suffix after trimming lengthy titles");
            Expect(DownloadPolicy.AudioName(day+new string('甲',100),day,".mp3")==day+new string('甲',90)+".mp3",
                "do not repeat an existing date");
            var detail=await reader.ReadDetail(Detail,default);
            Expect(site.details==1 && detail.Summary=="摘要\n第二段" && detail.Transcript.Length==120002 &&
                detail.Transcript.EndsWith("\n尾") && site.parts==0,"single complete detail");
            site.wrongId=true;
            try{await reader.ReadDetail(Detail,default);throw new Exception("accepted another recording");}
            catch(InvalidDataException){}
            site.wrongId=false;
            foreach(var status in new[]{HttpStatusCode.NotFound,HttpStatusCode.ServiceUnavailable}){
                site.detailError=status;
                try{await reader.ReadDetail(Detail,default);throw new Exception("accepted unreadable detail");}
                catch(HttpRequestException ex) when(ex.StatusCode==status){}
            }
            Expect(site.details==4 && rejections==2,"unexpected retry or rejection");
            var chunk=await reader.Audio(Play,"bytes=333-450",default);
            Expect(chunk.Start==333 && chunk.End==450 && chunk.Bytes.SequenceEqual(site.audio[333..451]),"seek");
            string dest=Path.Combine(dir,"original.mp3");
            File.WriteAllText(dest,"previous file");
            await reader.Save(Play,dest,default);
            Expect(site.parts==3 && File.ReadAllBytes(dest).SequenceEqual(site.audio),"multipart overwrite");
            File.WriteAllText(dest,"already here");
            site.damaged=true;
            try{await reader.Save(Play,dest,default);throw new Exception("accepted changed length");}
            catch(InvalidDataException){}
            Expect(File.ReadAllText(dest)=="already here" && !Directory.EnumerateFiles(dir,"*.part").Any(),"partial overwrote original");
            site.denyAudio=true;
            try{await reader.Audio(Play,"bytes=0-",default);throw new Exception("read after access revoked");}
            catch(InvalidDataException){}
            Expect(rejections==3,"audio denial treated as an optional probe");
            site.denyAudio=false;
            site.login=new string('8',64);
            try{await reader.Audio(Play,"bytes=0-",default);throw new Exception("read after account changed");}
            catch(InvalidDataException){}
            Expect(site.parts==5 && rejections==4,"audio request sent after owner change");
            try{await reader.ReadDetail(Detail,default);throw new Exception("detail after account changed");}
            catch(HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.Forbidden){}
            Expect(site.details==4 && rejections==5,"sent detail under different owner");
            site.login=Owner;
            site.detailError=HttpStatusCode.Forbidden;
            try{await reader.ReadDetail(Detail,default);throw new Exception("detail after revocation");}
            catch(HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.Forbidden){}
            Expect(site.details==5 && rejections==6,"revoked detail access was retried or ignored");
            // 历史库是一份原件，按 Range 取回。第 11 个响应中断不能拿前 10 个冒充原件。
            site.damaged=false;
            site.parts=0;
            site.audio=new byte[14*512*1024-123];
            new Random(43).NextBytes(site.audio);
            site.disconnectAt=11;
            try{await reader.Save(Play,dest,default);throw new Exception("Partial download accepted");}
            catch(HttpRequestException){}
            Expect(site.parts==11 && File.ReadAllText(dest)=="already here" && !Directory.EnumerateFiles(dir,"*.part").Any(),"disconnect lost old file");
            site.disconnectAt=site.parts=0;
            await reader.Save(Play,dest,default);
            Expect(site.parts==14 && File.ReadAllBytes(dest).SequenceEqual(site.audio),"retry skipped ranges");
            File.Delete(dest);
        }finally{SiteLogin.Cookies=old;SiteLogin.RecordingRejected=rejected;}
    }
}
