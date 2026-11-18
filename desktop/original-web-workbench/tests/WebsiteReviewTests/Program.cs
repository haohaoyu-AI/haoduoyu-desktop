using System.Net;
using System.Net.Http.Json;
using Haoduoyu.OriginalUi;

foreach (string mode in new[] {"complete", "changed-once", "always-changing", "wrong-account", "scope-change", "truncated", "http-failure"})
{
    var fixture = new ReviewWebsite(mode);
    using var transport = new ReadOnlySyncTransport(fixture);
    try
    {
        var snapshot = await transport.DownloadReviewAsync(CancellationToken.None);
        if (mode is not ("complete" or "changed-once") || snapshot.Account != "V字" || snapshot.Collections.Count != 9 ||
            snapshot.Collections["articles"].Count != 101 || snapshot.Revision != (mode == "complete" ? "7" : "8") ||
            fixture.FirstPages != (mode == "complete" ? 1 : 2) || fixture.Scopes != 2 ||
            !fixture.Playbooks.SetEquals(["V字", "整体", "头条", "vzi", "global", "toutiao"]))
            throw new Exception("Unexpected downloaded snapshot for " + mode);
    }
    catch (WebsiteReadException e)
    {
        var expected = mode switch {
            "always-changing" or "http-failure" => "DESKTOP_SYNC_HTTP",
            "scope-change" => "OFFLINE_SCOPE_CHANGED",
            "wrong-account" or "truncated" => "REVIEW_INVALID",
            _ => null
        };
        if (e.Message != expected || mode == "always-changing" && fixture.FirstPages != 2) throw;
    }
    Console.WriteLine("PASS " + mode);
}

internal sealed class ReviewWebsite(string mode) : HttpMessageHandler
{
    internal int FirstPages;
    internal int Scopes;
    internal HashSet<string> Playbooks { get; } = new();
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri!;
        if (request.Method != HttpMethod.Get || uri.GetLeftPart(UriPartial.Authority) != "https://haoduoyu.xyz" || request.Content != null)
            throw new Exception("Unexpected transport");
        var path = uri.AbsolutePath;
        if (path == "/api/v1/auth/me") return Json(new {id = "public-business", username = "合成用户", publicBusiness = true});
        if (path == "/api/v1/workbench-snapshot/scope")
        {
            ++Scopes;
            return Json(new {scope_only = true, complete = true, projection = "current", scope_id = new string(
                mode == "scope-change" && Scopes > 1 ? 'b' : 'a', 64), generated_at = "2026-11-18T12:00:00Z"});
        }
        if (!path.StartsWith("/api/v1/review/")) throw new Exception("Unexpected test path");
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var account = query["account"]!;
        if (path.EndsWith("/playbooks")) Playbooks.Add(account);
        else if (account != "V字") throw new Exception("Foreign collection requested");
        var articles = path.EndsWith("/articles");
        int offset = int.Parse(query["offset"]!);
        if (articles && offset == 0)
        {
            FirstPages++;
            if (query["read_revision"] != null) throw new Exception("Retry started from stale revision");
        }
        else if (query["read_revision"] == null) throw new Exception("Unpinned dependent page");
        if (articles && offset == 100 && (mode == "always-changing" || mode == "changed-once" && FirstPages == 1))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict));
        if (path.EndsWith("/notes") && mode == "http-failure") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var length = !articles ? 0 : offset == 0 && mode != "truncated" ? 100 : 1;
        var items = Enumerable.Range(offset, length).Select(i => new {id = "synthetic-" + i, account = mode == "wrong-account" ? "其它" : account});
        return Json(new {items, has_more = articles && offset == 0, read_revision = FirstPages > 1 ? 8 : 7});
    }

    private static Task<HttpResponseMessage> Json(object data) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content = JsonContent.Create(new {data})});
}
