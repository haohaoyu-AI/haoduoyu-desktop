using System.Net;
using System.Text;
using System.Text.Json;
using Haoduoyu.OriginalUi;

/// <summary>
/// Disconnect → reconnect without restarting: the same transport object keeps working once the synthetic
/// website answers again, old connections are replaced after failures, and a score write that could not
/// reach the website reports NETWORK_UNAVAILABLE (so the page queues it) instead of a generic failure.
/// </summary>
internal static class NetworkRecoveryTests
{
    private static readonly string Scope = new('d', 64);
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

    private sealed class Flaky : HttpMessageHandler
    {
        internal bool Online;
        internal bool Gateway;
        internal bool ScoreRouteDown;
        internal int ScoreWrites;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.PathAndQuery;
            if (!Online)
            {
                if (Gateway) return new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("synthetic proxy") };
                throw new HttpRequestException("Synthetic network down");
            }
            object data;
            switch (path)
            {
                case "/api/v1/auth/me":
                    data = new { id = "public-business", username = "synthetic", publicBusiness = true };
                    break;
                case "/api/v1/workbench-snapshot/scope":
                    data = new { scope_id = Scope, scope_only = true, complete = true, projection = "current",
                        generated_at = "2026-12-02T00:00:00Z", workbench_revision = 7, write_scope_guard = "desktop-todo-expected-scope-v1" };
                    break;
                case "/api/v1/workbench-snapshot?window=recent&version=2":
                    data = new { index = new { scope_id = Scope, complete = true, workbench_revision = 7,
                        write_scope_guard = "desktop-todo-expected-scope-v1" } };
                    break;
                case "/api/v1/daily-scores/2026-12-02":
                    if (ScoreRouteDown) throw new HttpRequestException("Synthetic connection reset");
                    Require(request.Method == HttpMethod.Put && request.Headers.GetValues("X-Public-Business").Single() == "1",
                        "Score writes keep the public-business header");
                    using (var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)))
                        Require(body.RootElement.GetProperty("version").GetInt64() == 0 && body.RootElement.GetProperty("score").GetInt32() == 8 &&
                            body.RootElement.GetProperty("save_id").GetString() == "00000000-0000-4000-8000-000000000035",
                            "Score writes carry the version and save_id");
                    ScoreWrites++;
                    data = new { date = "2026-12-02", score = 8, version = 1, can_edit = true };
                    break;
                default:
                    throw new InvalidOperationException("Unexpected route " + path);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(new { data }), Encoding.UTF8, "application/json") };
        }
    }

    internal static async Task RunAsync()
    {
        var site = new Flaky();
        var handlers = 0;
        using var transport = ReadOnlySyncTransport.WithHandlers(() => { handlers++; return site; });
        var reports = new List<bool>();
        transport.Reachability = reached => reports.Add(reached);
        var token = CancellationToken.None;
        var score = JsonSerializer.SerializeToElement(new { score = 8, version = 0, save_id = "00000000-0000-4000-8000-000000000035" });

        // Offline: every read fails as NETWORK_UNAVAILABLE and is reported, never latched.
        foreach (var _ in Enumerable.Range(0, 3))
        {
            try { await transport.ReadTodoWindowAsync(token); throw new InvalidOperationException("Offline read succeeded"); }
            catch (WebsiteReadException e) when (e.Message == "NETWORK_UNAVAILABLE") { }
        }
        Require(reports.Count == 3 && reports.All(r => !r) && transport.LastNetworkFailure is not null, "Offline requests were not reported");
        Require(handlers >= 2 && transport.Generation >= 2, "Repeated failures must replace pooled connections and re-read the proxy");
        try { await transport.WorkspaceAsync(Scope, "PUT", "/daily-scores/2026-12-02", score, token); throw new InvalidOperationException("Offline score saved"); }
        catch (WebsiteReadException e) when (e.Message == "NETWORK_UNAVAILABLE") { }

        // A local proxy that cannot reach the website answers 502: that is offline too.
        site.Gateway = true;
        try { await transport.ReadTodoWindowAsync(token); throw new InvalidOperationException("Gateway read succeeded"); }
        catch (WebsiteReadException e) when (e.Status == 502) { }
        Require(!reports[^1], "A proxy's 502 must count as unreachable");

        // The connection returns: the same transport, without a restart, reads and writes again.
        site.Online = true; site.Gateway = false;
        var window = await transport.ReadTodoWindowAsync(token);
        Require(window.Scope == Scope && window.CanWrite && reports[^1] && transport.LastNetworkFailure is null, "Reconnected read failed");
        var saved = await transport.WorkspaceAsync(Scope, "PUT", "/daily-scores/2026-12-02", score, token);
        Require(saved.GetProperty("score").GetInt32() == 8 && site.ScoreWrites == 1, "Queued score was not accepted after reconnecting");

        // Scope checks pass but the write itself loses its connection: still NETWORK_UNAVAILABLE.
        site.ScoreRouteDown = true;
        try { await transport.WorkspaceAsync(Scope, "PUT", "/daily-scores/2026-12-02", score, token); throw new InvalidOperationException("Lost write succeeded"); }
        catch (WebsiteReadException e) when (e.Message == "NETWORK_UNAVAILABLE") { }
        site.ScoreRouteDown = false;

        var before = transport.Generation;
        transport.ResetConnections();
        Require(transport.Generation == before + 1, "Reset did not create a new connection pool");
        transport.UseProxy(new ProxyChoice(ProxyMode.Manual, " http://127.0.0.1:7890/ "));
        Require(transport.Proxy == new ProxyChoice(ProxyMode.Manual, "http://127.0.0.1:7890") && transport.Generation == before + 2,
            "A proxy change must apply to new connections at once");
        Console.WriteLine("PASS disconnect then reconnect without restart: reads, score writes, gateway errors and connection resets");

        Require(ProxyChoice.TryParseAddress("127.0.0.1:7890", out var plain) && plain.AbsoluteUri == "http://127.0.0.1:7890/", "host:port");
        Require(ProxyChoice.TryParseAddress("socks5://127.0.0.1:7891", out var socks) && socks.Scheme == "socks5", "socks5");
        foreach (var bad in new[] { "", "ftp://127.0.0.1:21", "http://user:pass@127.0.0.1:8080", "127.0.0.1:7890/path", "a b:1", "socks5://127.0.0.1" })
            Require(!ProxyChoice.TryParseAddress(bad, out _), "Accepted invalid proxy " + bad);
        Require(new ProxyChoice(ProxyMode.Manual, "nonsense value").Normalized() == ProxyChoice.Default &&
            new ProxyChoice(ProxyMode.None, "127.0.0.1:1").Normalized() == new ProxyChoice(ProxyMode.None), "Saved proxy normalisation");
        var site443 = new Uri("https://haoduoyu.xyz/api/v1/auth/me");
        Require(WindowsSystemProxy.PickStatic("127.0.0.1:7890", site443)?.AbsoluteUri == "http://127.0.0.1:7890/", "WinINet single proxy");
        Require(WindowsSystemProxy.PickStatic("http=10.0.0.1:80;https=10.0.0.2:8443", site443)?.Authority == "10.0.0.2:8443", "WinINet per-scheme proxy");
        Require(WindowsSystemProxy.PickStatic("socks=127.0.0.1:1080", site443)?.Scheme == "socks5", "WinINet SOCKS proxy");
        Require(WindowsSystemProxy.PickStatic("ftp=10.0.0.3:21", site443) is null, "Unrelated proxy entry used");
        Require(WindowsSystemProxy.Bypassed(site443, "localhost;*.xyz") && !WindowsSystemProxy.Bypassed(site443, "<local>;10.*") &&
            WindowsSystemProxy.Bypassed(new Uri("http://intranet/"), "<local>"), "WinINet bypass list");
        Require(string.Join(",", Enumerable.Range(1, 7).Select(n => RetrySchedule.After(n).TotalSeconds)) == "2,5,15,30,60,60,60",
            "Retry delays must be 2 s, 5 s, 15 s, 30 s, then every minute");
        Console.WriteLine("PASS proxy choices, Windows proxy text and bypass lists, retry schedule");
    }
}
