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
        internal readonly List<string> Writes = [];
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
                result = new { id = Id };
            }
            else
            {
                if (path.Contains("window=", StringComparison.Ordinal)) FullReads++;
                result = path switch
                {
                "/api/v1/auth/me" => new { id = "public-business", username = "synthetic", publicBusiness = true },
                "/api/v1/workbench-snapshot/scope" => new { scope_id = Scope, scope_only = true,
                    complete = true, projection = "current", generated_at = "2026-11-18T00:00:00Z",
                    workbench_revision = Revision, write_scope_guard = Guard ? "desktop-todo-expected-scope-v1" : null },
                "/api/v1/workbench-snapshot?window=recent&version=2" or
                "/api/v1/workbench-snapshot?window=date&date=2026-01-01&version=2" => new { index = new { scope_id = Scope,
                    complete = true, workbench_revision = Revision, write_scope_guard = Guard ? "desktop-todo-expected-scope-v1" : null } },
                _ => throw new InvalidOperationException("Unexpected route")
                };
            }
            return new HttpResponseMessage(request.Method == HttpMethod.Get ? HttpStatusCode.OK : WriteStatus)
                { Content = new StringContent(JsonSerializer.Serialize(new { data = result }), Encoding.UTF8, "application/json") };
        }
    }
    private static async Task Main()
    {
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
        foreach (var operation in ops) Require(await transport.WriteTodoAsync(source,operation,token) == "accepted");
        Require(worker.Writes.Count == ops.Length);
        foreach (var (http,outcome) in new[] { (409,"conflict"),(410,"conflict"),(412,"retry"),(404,"retry"),(500,"unknown") })
        {
            worker.WriteStatus = (HttpStatusCode)http;
            Require(await transport.WriteTodoAsync(source,create,token) == outcome);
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
        Console.WriteLine("PASS synthetic scoped create, toggle, note, delete and restore, status classification, rollback and changed workspace");
    }
}
