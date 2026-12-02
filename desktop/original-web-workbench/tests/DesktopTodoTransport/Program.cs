using System.Net;
using System.Text;
using System.Text.Json;
using Haoduoyu.OriginalUi;

internal static class Program
{
    private const string Id = "00000000-0000-4000-8000-000000000002";
    private const string Day = "2026-11-18";
    private static void Require(bool value) { if (!value) throw new InvalidOperationException("Contract check failed"); }
    private static DesktopTodoOperation Op(string method, string path, object body) =>
        new(Id, "opaque-operation-1", method, path, JsonSerializer.SerializeToElement(body));
    private sealed class Worker : HttpMessageHandler
    {
        internal bool Guard = true;
        internal bool TextGuard;
        internal bool FullTextGuard=true;
        internal bool FullScopeGuard=true;
        internal string? FullScopeOverride;
        internal readonly List<string> Writes = [];
        internal int AiReportReads;
        internal bool AdvanceRevisionOnReport;
        internal bool SwitchScopeOnReport;
        internal int FullReads;
        internal int Revision = 3;
        internal string Scope = new('a', 64);
        internal HttpStatusCode WriteStatus = HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.RequestUri!.GetLeftPart(UriPartial.Authority) == "https://haoduoyu.xyz");
            Require(request.Headers.GetValues("Origin").Single() == "https://haoduoyu.xyz");
            var path = request.RequestUri.PathAndQuery;
            object result;
            if (request.Method != HttpMethod.Get)
            {
                Require(request.Headers.GetValues("X-Public-Business").Single() == "1" &&
                    request.Headers.GetValues("X-Expected-Workspace-Scope").Single() == Scope);
                Require(path.StartsWith("/api/v1/desktop-sync/v1/todos",StringComparison.Ordinal));
                Require(request.Content!.Headers.ContentType!.MediaType == "application/json");
                var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token)).RootElement;
                Require(body.TryGetProperty("version", out _) || body.GetProperty("id").GetString() == Id);
                Writes.Add(request.Method + " " + path);
                if(path.EndsWith("/text",StringComparison.Ordinal)){
                    Require(body.EnumerateObject().Count()==2 && body.GetProperty("text").GetString()=="合成改字" && body.GetProperty("version").GetInt64()==5);
                    if(WriteStatus==HttpStatusCode.Conflict)return new HttpResponseMessage(WriteStatus) {Content=new StringContent(
                        JsonSerializer.Serialize(new {error=new {code="VERSION_CONFLICT",current=new {text="网站保留的原文",version=6}}}),Encoding.UTF8,"application/json")};
                }
                result = new { id = Id };
            }
            else
            {
                if (path.Contains("window=", StringComparison.Ordinal)) FullReads++;
                if (path == "/api/v1/ai-reports?offset=0")
                {
                    AiReportReads++;
                    if (AdvanceRevisionOnReport) Revision++;
                    if (SwitchScopeOnReport) Scope = new string('d',64);
                }
                result = path switch
                {
                "/api/v1/auth/me" => new { id = "public-business", username = "synthetic", publicBusiness = true },
                "/api/v1/workbench-snapshot/scope" => new { scope_id = Scope, scope_only = true,
                    complete = true, projection = "current", generated_at = "2026-11-18T00:00:00Z",
                    workbench_revision = Revision, write_scope_guard = Guard ? "desktop-todo-expected-scope-v1" : null,
                    todo_text_write_guard = TextGuard ? "desktop-todo-text-v1" : null },
                "/api/v1/workbench-snapshot?window=recent&version=2" or
                "/api/v1/workbench-snapshot?window=date&date=2026-01-01&version=2" => new { index = new { scope_id = FullScopeOverride ?? Scope,
                    complete = true, workbench_revision = Revision, write_scope_guard = Guard && FullScopeGuard ? "desktop-todo-expected-scope-v1" : null,
                    todo_text_write_guard = TextGuard && FullTextGuard ? "desktop-todo-text-v1" : null } },
                "/api/v1/ai-reports?offset=0" => new { has_more = false, items = new[] {
                    new { id = Id, author = "synthetic", content = "synthetic weekly digest",
                        created_at = "2026-11-18T00:00:00Z", content_hash = new string('f',64) } } },
                _ when path.StartsWith("/api/v1/review/",StringComparison.Ordinal) =>
                    new { items = Array.Empty<object>(), has_more = false, read_revision = Revision },
                _ => throw new InvalidOperationException("Unexpected route")
                };
            }
            return new HttpResponseMessage(request.Method == HttpMethod.Get ? HttpStatusCode.OK : WriteStatus)
                { Content = new StringContent(JsonSerializer.Serialize(new { data = result }), Encoding.UTF8, "application/json") };
        }
    }
    private static async Task Main()
    {
        await NoteSuggestionTransportTests.RunAsync();
        await LocalSpeechCoordinatorTests.RunAsync();
        await WorkspaceContract.RunAsync();
        await NetworkRecoveryTests.RunAsync();
        using var worker = new Worker();
        using var transport = new ReadOnlySyncTransport(worker);
        var token = CancellationToken.None;
        var source = await transport.ReadTodoWindowAsync(token);
        transport.RememberVerifiedTodoWindow(source);
        _ = await transport.ReadTodoWindowAsync(token);
        Require(worker.FullReads == 1);
        worker.Revision++;
        source = await transport.ReadTodoWindowAsync(token);
        Require(worker.FullReads == 2);
        transport.RememberVerifiedTodoWindow(source);
        var historical = await transport.ReadTodoWindowAsync(token,"2026-01-01");
        transport.RememberVerifiedTodoWindow(historical);
        Require(historical.RequestedDate == "2026-01-01" && worker.FullReads == 3);
        _ = await transport.ReadTodoWindowAsync(token);
        _ = await transport.ReadTodoWindowAsync(token,"2026-01-01");
        Require(worker.FullReads == 3);
        try { await transport.ReadTodoWindowAsync(token,"2026-01-01&other=1"); throw new InvalidOperationException("Bad date"); }
        catch (WebsiteReadException e) when (e.Message == "DESKTOP_SYNC_ROUTE_DENIED") { }
        var resource = "/todos/" + Id;
        var create = Op("POST", "/todos",new { id = Id, date = Day, text = "合成待办" });
        var ops = new[] { create, Op("PATCH",resource,new {completed=true,version=1}),
            Op("PATCH",resource + "/note",new {note="合成备注",version=2}),
            Op("DELETE",resource,new {date=Day,version=3}), Op("POST",resource + "/restore",new {date=Day,version=4}) };
        foreach (var operation in ops) Require((await transport.WriteTodoAsync(source,operation,token)).Outcome == "accepted");
        Require(worker.Writes.Count == ops.Length);
        var edit = Op("PATCH",resource + "/text",new {text="合成改字",version=5});
        Require(!source.CanWriteText && (await transport.WriteTodoAsync(source,edit,token)).Outcome == "retry");
        Require(worker.Writes.Count == ops.Length);
        worker.TextGuard = true;
        source = await transport.ReadTodoWindowAsync(token);
        Require(source.CanWriteText && (await transport.WriteTodoAsync(source,edit,token)).Outcome == "accepted");
        Require(worker.Writes[^1] == "PATCH /api/v1/desktop-sync/v1" + resource + "/text");
        worker.FullTextGuard=false;
        Require((await transport.WriteTodoAsync(source,edit,token)).Outcome=="retry" && worker.Writes.Count==ops.Length+1);
        worker.FullTextGuard=true;worker.FullScopeGuard=false;
        Require((await transport.WriteTodoAsync(source,edit,token)).Outcome=="retry" && worker.Writes.Count==ops.Length+1);
        worker.FullScopeGuard=true;
        worker.FullScopeOverride=new string('e',64);
        try { await transport.WriteTodoAsync(source,edit,token); throw new InvalidOperationException("Mismatched window"); }
        catch (WebsiteReadException e) when (e.Status==412 && e.Message=="OFFLINE_SCOPE_CHANGED") { }
        Require(worker.Writes.Count==ops.Length+1);
        worker.FullScopeOverride=null;
        worker.WriteStatus=HttpStatusCode.Conflict;
        var conflict=await transport.WriteTodoAsync(source,edit,token);
        Require(conflict.Outcome=="conflict" && conflict.Current==new DesktopTextVersion("网站保留的原文",6));
        worker.WriteStatus=HttpStatusCode.PreconditionFailed;
        try { await transport.WriteTodoAsync(source,edit,token); throw new InvalidOperationException("Expected queue pause"); }
        catch (WebsiteReadException e) when (e.Status==412 && e.Message=="OFFLINE_SCOPE_CHANGED") { }
        worker.WriteStatus=HttpStatusCode.OK;
        worker.TextGuard = false;
        Require((await transport.WriteTodoAsync(source,edit,token)).Outcome == "retry" && worker.Writes.Count == ops.Length + 3);
        foreach (var (http,outcome) in new[] { (409,"conflict"),(410,"conflict"),(404,"retry"),(500,"unknown") })
        {
            worker.WriteStatus = (HttpStatusCode)http;
            Require((await transport.WriteTodoAsync(source,create,token)).Outcome == outcome);
        }
        var sent = worker.Writes.Count;
        foreach (var operation in new[] { create with { Path = "/todos?other=true" }, create with { Method = "PUT" },
                Op("PATCH",resource,new {completed=true,version=0}),
                Op("PATCH",resource,new {completed=true,version=1,extra=true}) })
        {
            try { await transport.WriteTodoAsync(source,operation,token); throw new InvalidOperationException("Unsafe route"); }
            catch (WebsiteReadException error) when (error.Message == "DESKTOP_SYNC_ROUTE_DENIED") { }
        }
        worker.Guard = false;
        var oldWorker = await transport.ReadTodoWindowAsync(token);
        try { await transport.WriteTodoAsync(oldWorker, create,token); throw new InvalidOperationException("Missing guard"); }
        catch (WebsiteReadException e) when (e.Message == "DESKTOP_SYNC_ROUTE_DENIED") { }
        worker.Scope = new string('b',64);
        try { await transport.WriteTodoAsync(source,create,token); throw new InvalidOperationException("Changed scope"); }
        catch (WebsiteReadException e) when (e.Message == "OFFLINE_SCOPE_CHANGED") { }
        Require(worker.Writes.Count == sent);
        Console.WriteLine("PASS synthetic scoped create, toggle, note, edit text, delete and restore, status classification, rollback and changed workspace");

        worker.Guard = true;
        source = await transport.ReadTodoWindowAsync(token);
        var mirror = await transport.ReadWebsiteMirrorAsync(source, token);
        Require(mirror.Review.SourceScope == worker.Scope && mirror.Review.Collections.Count == 9 &&
            mirror.AiReports.Count == 1 && worker.AiReportReads == 2);
        worker.AdvanceRevisionOnReport = true;
        try { await transport.ReadWebsiteMirrorAsync(source, token); throw new InvalidOperationException("Changed revision"); }
        catch (WebsiteReadException e) when (e.Status == 409) { }
        worker.AdvanceRevisionOnReport = false;
        source = await transport.ReadTodoWindowAsync(token);
        worker.SwitchScopeOnReport = true;
        try { await transport.ReadWebsiteMirrorAsync(source, token); throw new InvalidOperationException("Changed scope"); }
        catch (WebsiteReadException e) when (e.Message == "OFFLINE_SCOPE_CHANGED") { }
        Require(worker.AiReportReads == 6 && worker.Writes.Count == sent);
        Console.WriteLine("PASS synthetic review and AI report mirror, with revision and scope drift rejected before import");
    }
}
