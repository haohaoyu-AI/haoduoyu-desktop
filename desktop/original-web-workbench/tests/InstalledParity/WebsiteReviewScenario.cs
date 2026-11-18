using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using Haoduoyu.OriginalUi;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class WebsiteReviewScenario
{
    private const string Title = "合成复盘：安装版离线验收";
    private const string PartialTitle = "合成复盘：未完成的刷新";
    private const string ArticleId = "a1000000-0000-4000-8000-000000000001";
    private static readonly string[] Resources = ["articles", "snapshots", "reports", "playbooks", "benchmark-accounts",
        "benchmark-articles", "notes", "account-health", "prompts/current"];
    private static readonly string[] PlaybookAccounts = ["V字", "vzi", "整体", "global", "头条", "toutiao"];
    private static readonly ConcurrentQueue<string> Requests = new();
    private static bool failSnapshot;

    internal static void InstallTransport(OriginalUiWindow daily) =>
        daily.WebsiteTransportFactory = () => new ReadOnlySyncTransport(new FixtureHandler());

    private sealed class FixtureHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            Requests.Enqueue(uri.PathAndQuery);
            if (request.Method != HttpMethod.Get || request.Content is not null ||
                uri.GetLeftPart(UriPartial.Authority) != "https://haoduoyu.xyz")
                throw new InvalidOperationException("Expected a read-only request to the website origin.");
            const string api = "/api/v1/";
            if (!uri.AbsolutePath.StartsWith(api, StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected API prefix.");
            var route = uri.AbsolutePath[api.Length..];
            var timestamp = DateTimeOffset.UtcNow.ToString("O");
            object data;
            if (route == "auth/me")
                data = new { id = "public-business", username = "synthetic", publicBusiness = true };
            else if (route == "workbench-snapshot/scope")
                data = new { scope_only = true, complete = true, projection = "current", scope_id = new string('a', 64), generated_at = timestamp };
            else
            {
                const string review = "review/";
                if (!route.StartsWith(review, StringComparison.Ordinal) || !Resources.Contains(route[review.Length..]))
                    throw new InvalidOperationException("Unexpected review collection.");
                var resource = route[review.Length..];
                var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
                var account = query["account"];
                bool validAccount = resource == "playbooks" ? PlaybookAccounts.Contains(account) : account == "V字";
                var revision = failSnapshot ? 43 : 42;
                if (!validAccount || query["offset"] != "0" ||
                    (resource == "articles" ? query["read_revision"] is not null : query["read_revision"] != revision.ToString()))
                    throw new InvalidOperationException("Unexpected account, page or revision on the synthetic site.");
                if (failSnapshot && resource == "snapshots")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                object[] items = resource switch
                {
                    "articles" => [new { id = ArticleId, account, title = failSnapshot ? PartialTitle : Title, platform = "头条", published_at = timestamp }],
                    "snapshots" => [new { id = "b1000000-0000-4000-8000-000000000001", article_id = ArticleId,
                        snapshot_date = timestamp[..10], reads = 128, impressions = 1024 }],
                    _ => []
                };
                data = new { items, has_more = false, read_revision = revision };
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(JsonSerializer.Serialize(new { data }), Encoding.UTF8, "application/json")
            });
        }
    }

    internal static async Task DownloadAndCheck(OriginalUiWindow daily)
    {
        Check(Requests.IsEmpty, "startup, local navigation and opening the idle website window made no website requests");
        await Download(daily, "done");
        var received = Requests.ToArray().Select(path => new Uri("https://haoduoyu.xyz" + path)).ToArray();
        Check(received.Count(uri => uri.AbsolutePath == "/api/v1/workbench-snapshot/scope") == 2,
            "checked the website scope before and after downloading");
        foreach (var resource in Resources)
        {
            var accounts = received.Where(uri => uri.AbsolutePath == "/api/v1/review/" + resource)
                .Select(uri => System.Web.HttpUtility.ParseQueryString(uri.Query)["account"]).ToArray();
            var expected = resource == "playbooks" ? PlaybookAccounts : ["V字"];
            Check(accounts.Length == expected.Length && accounts.ToHashSet().SetEquals(expected), "downloaded " + resource);
        }
        await ShowCachedArticle(daily);
        failSnapshot = true;
        await Download(daily, "error");
        Check(Requests.Last().StartsWith("/api/v1/review/snapshots?", StringComparison.Ordinal),
            "interrupted a refresh after the changed article arrived and before the snapshot completed");
        await ShowCachedArticle(daily);
        Check(true, "a partial failed refresh kept the previously downloaded article");
    }

    internal static async Task CheckCaptionFromFixture(OriginalUiWindow daily, string evidence)
    {
        const string database = "haoduoyu-website-review-readonly-v1";
        var core = daily.Core;
        await Wait(core, "location.origin === 'https://haoduoyu.original-ui.invalid' && !!document.querySelector('[data-nav=review]')");
        var probe = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new {
            expression = $"indexedDB.databases().then(dbs => dbs.some(d => d.name === '{database}'))",
            awaitPromise = true, returnByValue = true
        }));
        using var result = JsonDocument.Parse(probe);
        if (result.RootElement.TryGetProperty("exceptionDetails", out var error))
            throw new InvalidOperationException("Synthetic review cache probe failed: " + error.GetRawText());
        if (!result.RootElement.GetProperty("result").GetProperty("value").GetBoolean())
        {
            var timestamp = DateTimeOffset.UtcNow.ToString("O");
            var rows = Resources.ToDictionary(key => key, _ => new List<JsonElement>());
            rows["articles"].Add(JsonSerializer.SerializeToElement(new { id = ArticleId, account = "V字",
                title = Title, platform = "头条", published_at = timestamp }));
            rows["snapshots"].Add(JsonSerializer.SerializeToElement(new { id = "b1000000-0000-4000-8000-000000000001",
                article_id = ArticleId, snapshot_date = timestamp[..10], reads = 128, impressions = 1024 }));
            var address = core.Source;
            var bridge = new TodoImportBridge(core, () => core.Source == address, allowSticky: true, allowWebsiteReview: true);
            // Revision zero also prevents replacing any concurrently created cache via the normal write contract.
            var receipt = await bridge.CacheWebsiteReviewAsync(new WebsiteReviewSnapshot("V字", new string('a', 64), "0", rows));
            Check(receipt.Rows == 2 && receipt.Revision == "0", "seeded only the new independent review cache with an offline synthetic article");
        }
        await ShowCachedArticle(daily, evidence);
        Check(Requests.IsEmpty, "the synthetic article and caption test made no website requests");
    }

    internal static async Task CheckOffline(OriginalUiWindow daily)
    {
        Check(Requests.IsEmpty, "separate process started without contacting the website");
        await ShowCachedArticle(daily);
        Check(Requests.IsEmpty, "reopened the downloaded review and its article without a website request");
    }

    private static async Task Download(OriginalUiWindow daily, string expectedState)
    {
        var before = Requests.Count;
        var dialog = await NativeTodoBackupFlow.OpenMenuDialog<Window>(daily, "网站资料（只读下载）");
        try
        {
            var view = (WebView2CompositionControl)dialog.Content;
            await NativeTodoRestoreFlow.WaitUntil(() => view.CoreWebView2 is not null);
            var core = view.CoreWebView2;
            await Wait(core, "document.querySelector('#sync-status')?.innerText.includes('请选择下载或查看本机缓存')");
            Check(Requests.Count == before, "opening the read-only dialog made no website request");
            await Click(core, "#sync-review");
            await Wait(core, $"document.querySelector('#sync-status')?.dataset.state === '{expectedState}'");
            if (expectedState == "done")
                await Wait(core, "document.querySelector('#sync-status').innerText.includes('共 2 条')");
        }
        finally { dialog.Close(); }
    }

    private static async Task ShowCachedArticle(OriginalUiWindow daily, string? evidence = null)
    {
        var core = daily.Core;
        await Click(core, "[data-nav=review]");
        await Click(core, "#review-secondary-articles");
        var button = $"#review-article-library button[data-review-article='{ArticleId}']";
        var title = JsonSerializer.Serialize(Title);
        await Wait(core, $"document.querySelector({JsonSerializer.Serialize(button)})?.textContent.trim() === {title}");
        await Click(core, button);
        await Wait(core, $"document.querySelector('#review-detail-title')?.textContent.trim() === {title}");
        if (evidence is not null) await InstalledCaption.CheckDrawerAsync(daily, evidence);
        await Click(core, "[role=dialog] button[data-review-action=close-article]");
        await Wait(core, "!document.querySelector('#review-detail-title')");
    }

    private static async Task Click(CoreWebView2 core, string selector)
    {
        var control = $"document.querySelector({JsonSerializer.Serialize(selector)})";
        await Wait(core, $"Boolean({control} && !{control}.disabled)");
        await core.ExecuteScriptAsync(control + ".click()");
    }

    private static async Task Wait(CoreWebView2 core, string expression)
    {
        var end = DateTime.UtcNow.AddSeconds(35);
        do
        {
            if (await core.ExecuteScriptAsync(expression) == "true") return;
            await Task.Delay(100);
        } while (DateTime.UtcNow < end);
        var state = await core.ExecuteScriptAsync("document.querySelector('#sync-status')?.innerText || document.body.innerText.slice(0,700)");
        throw new TimeoutException($"Website review did not reach {expression}. Synthetic window content: {state}");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidDataException(label);
        Console.WriteLine("PASS " + label);
    }
}
