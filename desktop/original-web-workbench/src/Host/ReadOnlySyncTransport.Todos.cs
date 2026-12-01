#if DESKTOP_PRODUCTION
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Haoduoyu.OriginalUi;

internal sealed record WebsiteTodoWindow(string Scope, JsonElement Window, bool CanWrite, long? Revision, string? RequestedDate, bool CanWriteText = false);
internal sealed record DesktopTodoOperation(string Id, string OperationId, string Method, string Path, JsonElement Body);
internal sealed record DesktopTextVersion(string Text,long Version);
internal sealed record DesktopWriteResult(string Outcome,DesktopTextVersion? Current=null);
internal sealed record DesktopTodoPlan(DesktopTodoOperation[] Operations, int Pending, int Conflicts, int Changed, string[] PendingDates, int TextPending = 0);

internal sealed partial class ReadOnlySyncTransport
{
    private const string TodoScopeGuard = "desktop-todo-expected-scope-v1";
    private const string TodoTextGuard = "desktop-todo-text-v1";
    private static bool AllowsTodoText(JsonElement value) => ReadText(value, "todo_text_write_guard") == TodoTextGuard;
    private WebsiteTodoWindow? previousTodoWindow;
    private WebsiteTodoWindow? previousDay;
    private DateOnly recentFetchedDay;
    internal void RememberVerifiedTodoWindow(WebsiteTodoWindow current)
    {
        if (current.RequestedDate is null)
        {
            recentFetchedDay = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
            previousTodoWindow = current;
        }
        else previousDay = current;
    }

    private static long? WorkbenchRevision(JsonElement index) =>
        index.TryGetProperty("workbench_revision", out var field) && field.ValueKind == JsonValueKind.Number &&
        field.TryGetInt64(out var revision) && revision is >= 0 and <= 9007199254740991L ? revision : null;

    internal async Task<WebsiteTodoWindow> ReadTodoWindowAsync(CancellationToken token, string? requestedDate = null, bool forceRefresh = false)
    {
        if (requestedDate is not null && !DateOnly.TryParseExact(requestedDate,"yyyy-MM-dd",CultureInfo.InvariantCulture,
            DateTimeStyles.None,out _)) throw new WebsiteReadException("DESKTOP_SYNC_ROUTE_DENIED");
        var checkpoint = await ReadVerifiedScopeAsync(token);
        var scope = ReadText(checkpoint, "scope_id")!;
        var revision = WorkbenchRevision(checkpoint);
        var previous = requestedDate is not null ? previousDay :
            recentFetchedDay == DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)) ? previousTodoWindow : null;
        if (!forceRefresh && revision.HasValue && previous is { } cached && cached.RequestedDate == requestedDate &&
            cached.Scope == scope && cached.Revision == revision &&
            cached.CanWrite == (ReadText(checkpoint, "write_scope_guard") == TodoScopeGuard) &&
            cached.CanWriteText == AllowsTodoText(checkpoint))
            return cached;
        var path = requestedDate is null ? Snapshot + "recent" + Version : DatePrefix + requestedDate + Version;
        var window = await GetDataAsync(path, token);
        var after = await ReadVerifiedScopeAsync(token);
        if (!window.TryGetProperty("index", out var index) || index.ValueKind != JsonValueKind.Object ||
            ReadText(index, "scope_id") != scope || scope != ReadText(after, "scope_id"))
            throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED",412);
        // The JS verifier additionally authenticates every record against this window's manifest.
        var guard = ReadText(checkpoint, "write_scope_guard") == TodoScopeGuard &&
            ReadText(index, "write_scope_guard") == TodoScopeGuard && ReadText(after,"write_scope_guard") == TodoScopeGuard &&
            index.TryGetProperty("complete", out var complete) && complete.ValueKind == JsonValueKind.True &&
            (!index.TryGetProperty("scope_only", out var lightweight) || lightweight.ValueKind == JsonValueKind.False);
        var windowRevision = WorkbenchRevision(index);
        var textGuard = guard && AllowsTodoText(checkpoint) && AllowsTodoText(index) && AllowsTodoText(after);
        return new(scope, window, guard, windowRevision == WorkbenchRevision(after) ? windowRevision : null, requestedDate, textGuard);
    }

    internal async Task<DesktopWriteResult> WriteTodoAsync(WebsiteTodoWindow window, DesktopTodoOperation item, CancellationToken token)
    {
        if (!window.CanWrite || !Guid.TryParseExact(item.Id, "D", out var id) || id.ToString("D") != item.Id ||
            item.Body.ValueKind != JsonValueKind.Object)
            throw new WebsiteReadException("DESKTOP_SYNC_ROUTE_DENIED");
        var fields = item.Body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        var create = item.Method == "POST" && item.Path == "/todos" &&
            fields.SequenceEqual(["date", "id", "text"]) && ReadText(item.Body, "id") == item.Id &&
            DateOnly.TryParseExact(ReadText(item.Body,"date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
            ReadText(item.Body, "text") is { Length: > 0 and <= 4096 };
        var resource = "/todos/" + item.Id;
        var versioned = item.Body.TryGetProperty("version", out var rawVersion) && rawVersion.ValueKind == JsonValueKind.Number &&
            rawVersion.TryGetInt64(out var revision) && revision is > 0 and < 9007199254740991L;
        var toggle = item.Method == "PATCH" && item.Path == resource &&
            fields.SequenceEqual(["completed", "version"]) &&
            item.Body.GetProperty("completed").ValueKind is JsonValueKind.True or JsonValueKind.False;
        var note = item.Method == "PATCH" && item.Path == resource + "/note" &&
            fields.SequenceEqual(["note", "version"]) && ReadText(item.Body, "note") is { } text && text.EnumerateRunes().Count() <= 4000;
        var editText = item.Method == "PATCH" && item.Path == resource + "/text" &&
            fields.SequenceEqual(["text", "version"]) && ReadText(item.Body, "text") is { Length: > 0 and <= 500 } replacement &&
            !string.IsNullOrWhiteSpace(replacement) && !replacement.Contains('\0');
        var removeOrRestore = (item.Method == "DELETE" && item.Path == resource ||
            item.Method == "POST" && item.Path == resource + "/restore") && fields.SequenceEqual(["date", "version"]) &&
            DateOnly.TryParseExact(ReadText(item.Body,"date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        if (!create && !(versioned && (toggle || note || removeOrRestore || editText))) throw new WebsiteReadException("DESKTOP_SYNC_ROUTE_DENIED");
        if (editText)
        {
            if (!window.CanWriteText) return new("retry");
            // A rollout can change capabilities without changing a single business row.
            // Recheck the full window and both surrounding scope proofs before a text write.
            var proof = await ReadTodoWindowAsync(token, window.RequestedDate, forceRefresh:true);
            if (proof.Scope != window.Scope) throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED",412);
            if (!proof.CanWriteText) return new("retry");
        }
        else
        {
            var latest = await ReadVerifiedScopeAsync(token);
            if (window.Scope != ReadText(latest,"scope_id")) throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED",412);
            if (ReadText(latest,"write_scope_guard") != TodoScopeGuard) return new("retry");
        }
        using var request = new HttpRequestMessage(new HttpMethod(item.Method),
            Origin + "/api/v1/desktop-sync/v1" + item.Path);
        request.Headers.Add("Accept","application/json");
        request.Headers.Add("Origin",Origin);
        request.Headers.Add("X-Public-Business","1");
        request.Headers.Add("X-Expected-Workspace-Scope",window.Scope);
        request.Content = new StringContent(item.Body.GetRawText(), Encoding.UTF8,"application/json");
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            // Confirm every acknowledged write against a later, independently verified snapshot.
            if (response.IsSuccessStatusCode)
                return new(response.Content.Headers.ContentType?.MediaType == "application/json" ? "accepted" : "unknown");
            var status = (int)response.StatusCode;
            if (status==409 && editText) return new("conflict",await ReadConflictTextAsync(response,token));
            if (status is 409 or 410) return new("conflict");
            if (status == 429)
            {
                var hint = response.Headers.RetryAfter;
                var delay = hint?.Delta ?? (hint?.Date is {} date ? date - DateTimeOffset.UtcNow : TimeSpan.FromMinutes(1));
                throw new WebsiteReadException("SNAPSHOT_RATE_LIMIT", status, Math.Max(0, (long)delay.TotalMilliseconds));
            }
            if (status == 412) throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED", status);
            if (status is 401 or 403 or 404 or 426) return new("retry");
            return new(status is >= 400 and < 500 ? "conflict" : "unknown");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new("unknown"); }
        catch (HttpRequestException) { return new("unknown"); }
        catch (IOException) { return new("unknown"); }
    }
    private static async Task<DesktopTextVersion?> ReadConflictTextAsync(HttpResponseMessage response, CancellationToken token)
    {
        if(response.Content.Headers.ContentType?.MediaType!="application/json")return null;
        try
        {
            await response.Content.LoadIntoBufferAsync(16384);
            using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
            if(json.RootElement.ValueKind==JsonValueKind.Object && json.RootElement.TryGetProperty("error",out var error) &&
                error.ValueKind==JsonValueKind.Object && ReadText(error,"code")=="VERSION_CONFLICT" &&
                error.TryGetProperty("current",out var current) && current.ValueKind==JsonValueKind.Object &&
                ReadText(current,"text") is { Length: > 0 and <= 500 } text &&
                current.TryGetProperty("version",out var raw) && raw.ValueKind==JsonValueKind.Number &&
                raw.TryGetInt64(out var version) && version is > 0 and < 9007199254740991L)
                return new(text,version);
        }
        catch(Exception e) when(e is JsonException or HttpRequestException or IOException) { }
        return null;
    }
}
#endif
