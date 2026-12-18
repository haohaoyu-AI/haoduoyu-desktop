using System.Net;
using System.Text;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Recorder;

/// <summary>
/// 网站打开登录以后：电脑端自己发的网站请求碰到 401 LOGIN_REQUIRED，借窗口里的登录再发一次，之后都带上；
/// 网站还公开时什么也不带；网站退回公开模式时自动不再带；窗口里没登录时照常交回 401，录音留在本机隔一阵再试。
/// </summary>
internal static class SiteLoginTests
{
    private static void Expect(bool ok,string what){if(!ok)throw new Exception("Site login: "+what);}

    private sealed class Site : HttpMessageHandler
    {
        internal bool LoginOn=true;
        internal readonly string Session="matrix_session="+new string('a',64);
        internal readonly List<(string Url,string? Cookie,string Body)> Seen=new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            var uri=request.RequestUri!;
            string? cookie=request.Headers.TryGetValues("Cookie",out var values)?string.Join("; ",values):null;
            string body=request.Content is null?"":await request.Content.ReadAsStringAsync(cancellationToken);
            Seen.Add((uri.AbsoluteUri,cookie,body));
            if(uri.Host!="haoduoyu.xyz")return Json(HttpStatusCode.OK,"{\"ok\":true}");
            if(LoginOn && cookie!=Session)return Json(HttpStatusCode.Unauthorized,"{\"error\":{\"code\":\"LOGIN_REQUIRED\",\"message\":\"请先登录\"}}");
            // 公开模式下带着登录的写入算主人本人，要页面上的安全码。
            if(!LoginOn && cookie!=null && request.Method!=HttpMethod.Get)
                return Json(HttpStatusCode.Forbidden,"{\"error\":{\"code\":\"CSRF\",\"message\":\"安全校验已失效，请刷新后重试\"}}");
            return Json(HttpStatusCode.OK,"{\"data\":{\"ok\":true}}");
        }
        private static HttpResponseMessage Json(HttpStatusCode status,string body)=>
            new(status){Content=new StringContent(body,Encoding.UTF8,"application/json")};
    }

    private sealed class OwnerSite : HttpMessageHandler
    {
        internal string? Owner=new string('1',64);
        internal readonly TaskCompletionSource Submitted=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Reply=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly List<HttpMethod> Delivered=new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
        {
            Expect(request.Headers.GetValues("Cookie").Single()=="matrix_session="+new string('a',64),"unbound request");
            if(request.RequestUri!.AbsolutePath.EndsWith("/auth/me")){
                var me=new {id="public-business",login=Owner!=null,recordingScope=Owner};
                return new(HttpStatusCode.OK){Content=new StringContent(System.Text.Json.JsonSerializer.Serialize(new {data=me}))};
            }
            Expect(Owner!=null && request.Headers.GetValues("X-Recording-Owner").Single()==Owner,"missing owner guard");
            Delivered.Add(request.Method);
            if(request.Method==HttpMethod.Post){
                Submitted.SetResult();
                await Reply.Task; // the remote endpoint ignores cancellation
            }
            return new(HttpStatusCode.OK){Content=new StringContent("""{"data":{"version":1,"enabled":true}}""")};
        }
    }

    private static async Task OwnerGuard()
    {
        var site=new OwnerSite();
        using var http=new HttpClient(new SiteLoginHandler(site));
        var who=new RecordingIdentity(site.Owner!,"shared");
        SiteLogin.Cookies=()=>Task.FromResult<string?>("matrix_session="+new string('a',64));
        string dir=Directory.CreateTempSubdirectory("recording-owner-").FullName;
        try{
            var reporter=new RecordingReporter(dir,http){Identity=who};
            var job=new RecordingJob{RecordingScope=who.Owner,Mode="diary",Phase="done",Seconds=3};
            File.WriteAllText(Path.Combine(dir,RecordingFiles.Transcript),"合成旧原文");
            job.Save(dir);
            using var stopped=new CancellationTokenSource();
            var posting=reporter.Publish(job,dir,stopped.Token);
            await site.Submitted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Interlocked.Increment(ref SiteLogin.RecordingEpoch);
            reporter.Identity=new RecordingIdentity(new string('2',64),"shared");
            site.Owner=reporter.Identity!.Owner;
            stopped.Cancel();
            site.Reply.SetResult();
            try{await posting;throw new Exception("Late receipt accepted");}catch(OperationCanceledException){}
            Expect(job.Library=="" && RecordingJob.Read(Path.Combine(dir,"job.json"))!.Library=="","late reply saved");

            // A real delete receipt must survive a switch and must never borrow B's login.
            reporter.Identity=who;
            job.Library="done";reporter.Remember(job);
            reporter.Identity=new RecordingIdentity(new string('2',64),"shared");
            string legacy=Path.Combine(reporter.Deletions,"legacy.json");
            File.WriteAllText(legacy,"""{"scope":"shared","id":"11111111-0000-4000-8000-000000000001"}""");
            int before=site.Delivered.Count;
            await reporter.FlushDeletions(default);
            reporter.Identity=who;
            await reporter.FlushDeletions(default); // page still says A but cookie belongs to B
            site.Owner=null;
            using(var note=RecordingWebsite.Request(HttpMethod.Put,"note-entries/"+job.Id,who.Owner))
            using(var response=await http.SendAsync(note))Expect(response.StatusCode==HttpStatusCode.Forbidden,"anonymous note delivered");
            Expect(site.Delivered.Count==before && Directory.GetFiles(reporter.Deletions).Length==2,"cross-account deletion");
            site.Owner=who.Owner;
            await reporter.FlushDeletions(default);
            Expect(site.Delivered.Last()==HttpMethod.Delete && Directory.GetFiles(reporter.Deletions).Single()==legacy,"owner delete or legacy retention");
        }finally{Directory.Delete(dir,true);}
    }

    internal static async Task Run()
    {
        var site=new Site();
        using var http=new HttpClient(new SiteLoginHandler(site));
        int reads=0;
        string? windowCookie=site.Session;
        Func<Task<string?>> window=()=>{reads++;return Task.FromResult<string?>(windowCookie);};
        SiteLogin.Required=false;
        SiteLogin.Cookies=window;
        try
        {
            // 网站还公开：什么也不带，一次就过，也不去读窗口的登录。
            site.LoginOn=false;
            using(var response=await http.PostAsync("https://haoduoyu.xyz/api/v1/recordings",new StringContent("{\"id\":1}")))
                Expect(response.StatusCode==HttpStatusCode.OK && site.Seen.Count==1 && site.Seen[0].Cookie==null && reads==0 && !SiteLogin.Required,
                    "public site gets the request exactly as before");

            // 网站打开登录：先被拒，借窗口的登录再发一次，录音段原样再发。
            site.LoginOn=true;site.Seen.Clear();
            using(var response=await http.PostAsync("https://haoduoyu.xyz/api/v1/recording/process",new ByteArrayContent(Encoding.UTF8.GetBytes("segment-bytes"))))
                Expect(response.StatusCode==HttpStatusCode.OK && site.Seen.Count==2 && site.Seen[0].Cookie==null &&
                    site.Seen[1].Cookie==site.Session && site.Seen[1].Body=="segment-bytes" && SiteLogin.Required,"retried once with the window login");

            // 之后一开始就带上，不再先被拒一回。
            site.Seen.Clear();
            using(var response=await http.GetAsync("https://haoduoyu.xyz/api/v1/recordings/enabled"))
                Expect(response.StatusCode==HttpStatusCode.OK && site.Seen.Count==1 && site.Seen[0].Cookie==site.Session,"later requests carry the login");

            // 窗口里没登录：照常交回 401，内容还读得出来。
            windowCookie=null;site.Seen.Clear();
            using(var response=await http.GetAsync("https://haoduoyu.xyz/api/v1/recordings/enabled"))
            {
                Expect(response.StatusCode==HttpStatusCode.Unauthorized && site.Seen.Count==1 && site.Seen[0].Cookie==null,"no login answers 401");
                Expect((await response.Content.ReadAsStringAsync()).Contains("LOGIN_REQUIRED"),"401 body stays readable");
            }

            // 读窗口登录出错、一直等不到：都当没登录，请求不会卡住。
            SiteLoginHandler.CookieWait=TimeSpan.FromMilliseconds(200);
            SiteLogin.Cookies=()=>throw new InvalidOperationException("window closed");
            using(var response=await http.GetAsync("https://haoduoyu.xyz/api/v1/recordings/enabled"))
                Expect(response.StatusCode==HttpStatusCode.Unauthorized,"broken cookie source counts as signed out");
            int waits=0;
            SiteLogin.Cookies=()=>{waits++;return new TaskCompletionSource<string?>().Task;};
            using(var response=await http.GetAsync("https://haoduoyu.xyz/api/v1/recordings/enabled"))
                Expect(waits==1 && response.StatusCode==HttpStatusCode.Unauthorized,"stuck cookie source counts as signed out");

            // 录音整理遇到 401：原音留在本机，算暂时的问题，队列隔一阵自动再试（不是「请检查设置」那种停住不动）。
            try
            {
                using var request=RecordingWebsite.Request(HttpMethod.Post,"recording/process");
                request.Content=new ByteArrayContent(new byte[]{1,2,3});
                using var answer=await RecordingWebsite.Send(http,request,default);
                Expect(false,"401 must not pass");
            }
            catch(RecordingIssue issue){Expect(issue.Transient && issue.Message.Contains("登录"),"401 keeps the audio and retries: "+issue.Message);}

            // 网站退回公开模式：带着登录的写入被 403 CSRF 拒，不带再发一次，之后也不再带。
            windowCookie=site.Session;SiteLogin.Cookies=window;SiteLogin.Required=true;site.LoginOn=false;site.Seen.Clear();
            using(var response=await http.PostAsync("https://haoduoyu.xyz/api/v1/recordings",new StringContent("{\"id\":2}")))
                Expect(response.StatusCode==HttpStatusCode.OK && site.Seen.Count==2 && site.Seen[0].Cookie==site.Session &&
                    site.Seen[1].Cookie==null && site.Seen[1].Body=="{\"id\":2}" && !SiteLogin.Required,"public again drops the login");

            // 别的网址（谷歌云端硬盘、仿冒的域名、不是 https）原样放过，永远不带网站登录。
            SiteLogin.Required=true;site.Seen.Clear();
            foreach(var url in new[]{"https://www.googleapis.com/drive/v3/files","https://haoduoyu.xyz.example.com/api/v1/recordings","http://haoduoyu.xyz/api/v1/recordings","https://haoduoyu.xyz/other"})
                using(var response=await http.GetAsync(url)){}
            Expect(site.Seen.Count==4 && site.Seen.All(s=>s.Cookie==null),"only the website API gets the login");

            // 只取网站登录那一个 cookie；值里有分号、换行、空格就当没登录。
            Expect(SiteLogin.Header(new[]{("other","x"),("matrix_session","abc123")})=="matrix_session=abc123","picks the login cookie");
            Expect(SiteLogin.Header(new[]{("matrix_session","a;b")})==null && SiteLogin.Header(new[]{("matrix_session","a\r\nb")})==null &&
                SiteLogin.Header(new[]{("matrix_session","a b")})==null && SiteLogin.Header(new[]{("matrix_session","")})==null &&
                SiteLogin.Header(new[]{("other","x")})==null,"rejects odd cookie values");
            await OwnerGuard();
            Console.WriteLine("Site login: native website requests borrow the window login only after LOGIN_REQUIRED, and drop it when the site is public again.");
        }
        finally{SiteLogin.Cookies=null;SiteLogin.Required=false;SiteLoginHandler.CookieWait=TimeSpan.FromSeconds(5);}
    }
}
