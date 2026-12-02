#if DESKTOP_READ_ONLY_SYNC_CANDIDATE || DESKTOP_PRODUCTION
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Haoduoyu.OriginalUi;

internal sealed record WebsiteReviewSnapshot(string Account, string SourceScope, string Revision,
    Dictionary<string, List<JsonElement>> Collections);
internal sealed record WebsiteReviewReceipt(int Rows, string Revision);

internal sealed partial class ReadOnlySyncTransport
{
    private const string ReviewAccount = "V字";
    private static readonly string[] ReviewResources = ["articles", "snapshots", "reports", "playbooks",
        "benchmark-accounts", "benchmark-articles", "notes", "account-health", "prompts/current"];
    // These are the site's aliases for the account and the rules it inherits.
    private static readonly string[] PlaybookAccounts = [ReviewAccount, "vzi", "整体", "global", "头条", "toutiao"];

#if DESKTOP_PRODUCTION
    internal async Task<(WebsiteReviewSnapshot Review, List<JsonElement> AiReports)> ReadWebsiteMirrorAsync(
        WebsiteTodoWindow verifiedRecent, CancellationToken cancellation)
    {
        if (verifiedRecent.RequestedDate is not null || verifiedRecent.Revision is not long revision)
            throw new WebsiteReadException("REVIEW_CHANGED", 409);
        var review = await DownloadReviewAsync(cancellation);
        if (review.SourceScope != verifiedRecent.Scope) throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED");
        if (review.Revision != revision.ToString(CultureInfo.InvariantCulture))
            throw new WebsiteReadException("REVIEW_CHANGED", 409);
        var reports = await DownloadAiReportsAsync(cancellation);
        var after = await ReadVerifiedScopeAsync(cancellation);
        if (ReadText(after, "scope_id") != verifiedRecent.Scope)
            throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED");
        if (WorkbenchRevision(after) != revision) throw new WebsiteReadException("REVIEW_CHANGED", 409);
        return (review, reports);
    }
#endif

    internal async Task<WebsiteReviewSnapshot> DownloadReviewAsync(CancellationToken token)
    {
        var scope = await ReadReviewScopeAsync(token);
        try { return await ReadReviewRevisionAsync(scope, token); }
        catch (WebsiteReadException e) when (e.Status == 409)
        {
            // Discard every page before retrying a changed website revision.
            return await ReadReviewRevisionAsync(scope, token);
        }
    }

    private async Task<WebsiteReviewSnapshot> ReadReviewRevisionAsync(string scope, CancellationToken token)
    {
        var collections = new Dictionary<string, List<JsonElement>>();
        long? revision = null;
        long totalBytes = 0;
        var totalRows = 0;
        foreach (var resource in ReviewResources)
        {
            var rows = new List<JsonElement>();
            collections.Add(resource, rows);
            foreach (var account in resource == "playbooks" ? PlaybookAccounts : [ReviewAccount])
            {
                for (int offset = 0; ; offset += 100)
                {
                    var path = $"/review/{resource}?account={Uri.EscapeDataString(account)}&offset={offset.ToString(CultureInfo.InvariantCulture)}";
                    if (revision.HasValue) path += "&read_revision=" + revision.Value.ToString(CultureInfo.InvariantCulture);
                    var page = await GetDataAsync(path, token);
                    if (!page.TryGetProperty("read_revision", out var raw) || raw.ValueKind != JsonValueKind.Number ||
                        !raw.TryGetInt64(out var version) || version < 0 || version > 9007199254740991 ||
                        !page.TryGetProperty("has_more", out var more) || more.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                        !page.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array ||
                        items.GetArrayLength() > 100 || more.GetBoolean() && items.GetArrayLength() != 100)
                        throw new WebsiteReadException("REVIEW_INVALID");
                    if (revision.HasValue && version != revision) throw new WebsiteReadException("REVIEW_CHANGED", 409);
                    revision = version;
                    totalRows += items.GetArrayLength();
                    totalBytes += Encoding.UTF8.GetByteCount(items.GetRawText());
                    if (totalRows > 20000 || totalBytes > 16 * 1024 * 1024) throw new WebsiteReadException("REVIEW_TOO_LARGE");
                    foreach (var item in items.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object ||
                            resource is not ("snapshots" or "prompts/current") && ReadText(item, "account") != account)
                            throw new WebsiteReadException("REVIEW_INVALID");
                        rows.Add(item);
                    }
                    if (!more.GetBoolean()) break;
                }
            }
        }
        if (scope != await ReadReviewScopeAsync(token)) throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED");
        return new WebsiteReviewSnapshot(ReviewAccount, scope, revision!.Value.ToString(CultureInfo.InvariantCulture), collections);
    }

    private async Task<string> ReadReviewScopeAsync(CancellationToken token) =>
        ReadText(await ReadVerifiedScopeAsync(token), "scope_id")!;

    private async Task<JsonElement> ReadVerifiedScopeAsync(CancellationToken token)
    {
        var identity = await GetDataAsync("/auth/me", token);
        if (ReadText(identity, "id") != "public-business" || string.IsNullOrWhiteSpace(ReadText(identity, "username")) ||
            !identity.TryGetProperty("publicBusiness", out var business) || business.ValueKind != JsonValueKind.True ||
            identity.TryGetProperty("localOnly", out var local) && local.ValueKind == JsonValueKind.True)
            throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED");
        var data = await GetDataAsync("/workbench-snapshot/scope", token);
        var scopeId = ReadText(data, "scope_id");
        if (!data.TryGetProperty("scope_only", out var scopeOnly) || scopeOnly.ValueKind != JsonValueKind.True ||
            !data.TryGetProperty("complete", out var complete) || complete.ValueKind != JsonValueKind.True ||
            ReadText(data, "projection") != "current" || scopeId is not { Length: 64 } || !scopeId.All(char.IsAsciiHexDigitLower) ||
            !DateTimeOffset.TryParse(ReadText(data, "generated_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            data.TryGetProperty("entities", out _) || data.TryGetProperty("dates", out _))
            throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED");
        return data;
    }

    private static string? ReadText(JsonElement value, string key) =>
        value.TryGetProperty(key, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
}
#endif
