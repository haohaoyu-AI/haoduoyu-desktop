using System.IO;
using System.Text;
using System.Text.Json;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed record TodoImportPreview(string PreviewId, int NewCount, int DuplicateCount, int ConflictCount,
    string SourceOwnerId, string SourceNamespace);
internal sealed record TodoImportBackup(string Json, string Sha256);
internal sealed record TodoImportResult(int Inserted, int ExactDuplicates, string? ReceiptId);
internal sealed record TodoRestorePreview(string Format, string Name, string Sha256, int Entities, int Outbox, int Conflicts, int Meta);
internal sealed record TodoRestoreResult(string Status, string WorkspaceId, string Sha256, int Entities, int Outbox, int Conflicts, int Meta);
internal sealed record TodoRestoreApplied(string Status, string Sha256, int Entities, int Outbox, int Conflicts, int Meta);
internal sealed class TodoImportException(string code) : InvalidOperationException(code)
{
    internal string Code { get; } = code;
}

/// <summary>Native caller only. The controller runs in a separate world of the pinned local document.</summary>
internal sealed class TodoImportBridge(CoreWebView2 core, Func<bool> currentDocument, bool allowRestore = false,
    bool allowSticky = false, bool allowWebsiteReview = false)
{
    private const string ResourceName = "DesktopImportAddon";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private int? contextId;
    private string? contextLoader;
    private readonly SemaphoreSlim serial = new(1);
    private bool stateUnknown;
    // The job whose receipt was lost, and the document it ran in. Once the page controller says that
    // job is no longer running, the bridge is usable again: no restart is needed after a timeout.
    private string? unknownJob;
    private string? unknownLoader;

    internal static bool IsAvailable =>
        typeof(TodoImportBridge).Assembly.GetManifestResourceInfo(ResourceName) is not null;

    internal Task<TodoImportPreview> PreviewAsync(string sourceJson, string sourceOwnerId, string sourceNamespace) =>
        InvokeAsync<TodoImportPreview>("preview", new { sourceJson, sourceOwnerId, sourceNamespace }, mayWrite: false);

    internal Task<TodoImportBackup> CreateBackupAsync(string previewId) =>
        InvokeAsync<TodoImportBackup>("backup", new { previewId }, mayWrite: false);

    internal Task<TodoImportBackup> ExportBackupAsync() =>
        InvokeAsync<TodoImportBackup>("backupExport", new { }, mayWrite: false);

#if DESKTOP_READ_ONLY_SYNC_CANDIDATE || DESKTOP_PRODUCTION
    internal Task<WebsiteReviewReceipt> CacheWebsiteReviewAsync(WebsiteReviewSnapshot snapshot)
    {
        if (!allowWebsiteReview || allowRestore) throw new TodoImportException("REVIEW_PRIMARY_ONLY");
        return InvokeAsync<WebsiteReviewReceipt>("cacheWebsiteReview", new { snapshot }, mayWrite: true);
    }
#endif
#if DESKTOP_PRODUCTION
    internal sealed record BootstrapState(bool Needed);
    internal Task<BootstrapState> WebsiteBootstrapStateAsync()
    {
        if (!allowWebsiteReview || allowRestore) throw new TodoImportException("REVIEW_PRIMARY_ONLY");
        return InvokeAsync<BootstrapState>("desktopWebsiteBootstrapState", new { }, mayWrite: false);
    }

    internal Task<DesktopTodoPlan> PrepareDesktopTodoSyncAsync(WebsiteTodoWindow source)
    {
        if (!allowWebsiteReview || allowRestore) throw new TodoImportException("REVIEW_PRIMARY_ONLY");
        return InvokeAsync<DesktopTodoPlan>("prepareDesktopTodoSync",
            new { scope = source.Scope, window = source.Window, canWrite = source.CanWrite,
                canWriteText = source.CanWriteText, requestedDate = source.RequestedDate }, mayWrite: true);
    }

    internal Task<JsonElement> FinishDesktopTodoSyncAsync(string scope, string operationId, string outcome, DesktopTextVersion? current=null)
    {
        if (!allowWebsiteReview || allowRestore) throw new TodoImportException("REVIEW_PRIMARY_ONLY");
        return InvokeAsync<JsonElement>("finishDesktopTodoSync", new { scope, operationId, outcome, current }, mayWrite: true);
    }

    internal Task<WebsiteWorkbenchReceipt> ImportWebsiteWorkbenchAsync(string scope, JsonElement[] windows, List<JsonElement> aiReports)
    {
        if (!allowWebsiteReview || allowRestore) throw new TodoImportException("REVIEW_PRIMARY_ONLY");
        return InvokeAsync<WebsiteWorkbenchReceipt>("importWebsiteWorkbench", new { scope, windows, aiReports }, mayWrite: true);
    }
#endif

    internal Task<JsonElement> CallStickyTodoAsync(string path, string method, JsonElement? body)
    {
        if (!allowSticky) throw new TodoImportException("IMPORT_BAD_REQUEST");
        return InvokeAsync<JsonElement>("stickyTodo", new { path, method, body }, mayWrite: method != "GET", reportNotSent: method != "GET");
    }

    internal async Task<string?> TryReadStickyDayTokenAsync(string date)
    {
        if (!allowSticky || serial.CurrentCount == 0 || !currentDocument()) return null;
        var value = await InvokeAsync<JsonElement>("stickyDayToken", new { date }, mayWrite: false);
        var token = value.GetString();
        return token is { Length: 64 } && token.All(char.IsAsciiHexDigitLower) ? token : null;
    }

    internal Task<TodoImportResult> CommitAsync(string previewId, string backupSha256) =>
        InvokeAsync<TodoImportResult>("commit", new { previewId, backupSha256 }, mayWrite: true);

    internal Task<TodoRestorePreview> PreviewRestoreAsync(string backupJson) =>
        InvokeAsync<TodoRestorePreview>("restorePreview", new { backupJson }, mayWrite: false);

    internal Task<TodoRestoreApplied> RestoreAsync(string backupJson, string backupSha256, bool verifyOnly)
    {
        if (!allowRestore) throw new TodoImportException("RESTORE_DISABLED");
        return InvokeAsync<TodoRestoreApplied>("restoreApply", new { backupJson, backupSha256, verifyOnly }, mayWrite: !verifyOnly);
    }

    internal async Task CancelAsync()
    {
        if (contextId is not null && !stateUnknown && currentDocument())
            await InvokeAsync<JsonElement>("cancel", new { }, mayWrite: false);
    }

    private void RequireCurrentDocument()
    {
        if (!currentDocument() || !RequestPolicy.IsDocumentNavigation(core.Source))
            throw new TodoImportException("IMPORT_DOCUMENT_CHANGED");
    }

    private async Task<JsonElement> CallAsync(string method, object args, CancellationToken cancellation)
    {
        RequireCurrentDocument();
        var result = await core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(args, Json))
            .WaitAsync(cancellation);
        RequireCurrentDocument();
        using var parsed = JsonDocument.Parse(result);
        return parsed.RootElement.Clone();
    }

    private async Task<JsonElement> EvaluateAsync(string expression, int world, CancellationToken cancellation)
    {
        var result = await CallAsync("Runtime.evaluate", new {
            expression, contextId = world, returnByValue = true, silent = true
        }, cancellation);
        if (result.TryGetProperty("exceptionDetails", out _))
            throw new TodoImportException("IMPORT_CONTROLLER_ERROR");
        return result.GetProperty("result").TryGetProperty("value", out var value) ? value : default;
    }

    private async Task<int> GetWorldAsync(CancellationToken cancellation)
    {
        // A reload of the same pinned document (the same IndexedDB workspace) destroys every
        // isolated world. Rebind to the new document instead of evaluating in a stale context.
        var tree = await CallAsync("Page.getFrameTree", new { }, cancellation);
        var frame = tree.GetProperty("frameTree").GetProperty("frame");
        if (!RequestPolicy.IsDocumentNavigation(frame.GetProperty("url").GetString()) ||
            frame.TryGetProperty("parentId", out _))
            throw new TodoImportException("IMPORT_DOCUMENT_CHANGED");
        var frameId = frame.GetProperty("id").GetString();
        var loader = frame.TryGetProperty("loaderId", out var loaderValue) ? loaderValue.GetString() : frameId;
        if (contextId is int cached && loader == contextLoader) return cached;
        contextId = null;
        var result = await CallAsync("Page.createIsolatedWorld", new {
            frameId, worldName = "haoduoyu-native-todo-import"
        }, cancellation);
        var world = result.GetProperty("executionContextId").GetInt32();
        using var resource = typeof(TodoImportBridge).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new TodoImportException("IMPORT_UNAVAILABLE");
        if (resource.Length is <= 0 or > 512 * 1024) throw new TodoImportException("IMPORT_UNAVAILABLE");
        using var reader = new StreamReader(resource, new UTF8Encoding(false, true), false);
        var script = await reader.ReadToEndAsync(cancellation);
        if (allowRestore)
            await EvaluateAsync("void Object.defineProperty(globalThis,'__haoduoyuNativeRecoveryTarget',{value:true});", world, cancellation);
        if (allowSticky)
            await EvaluateAsync("void Object.defineProperty(globalThis,'__haoduoyuNativeSticky',{value:true});", world, cancellation);
        if (allowWebsiteReview && !allowRestore)
            await EvaluateAsync("void Object.defineProperty(globalThis,'__haoduoyuWebsiteReviewCandidate',{value:true});", world, cancellation);
#if DESKTOP_PRODUCTION
        if (allowWebsiteReview && !allowRestore)
            await EvaluateAsync("void Object.defineProperty(globalThis,'__haoduoyuDesktopTodoSync',{value:true});", world, cancellation);
#endif
        await EvaluateAsync(script, world, cancellation);
        contextId = world;
        contextLoader = loader;
        return world;
    }

    /// <summary>After a lost receipt: ask the page controller about that job once more. It is safe to
    /// continue once the job has finished, failed or is gone (the document reloaded); while it is still
    /// running, nothing else may be dispatched.</summary>
    private async Task<bool> RecoverAsync(CancellationToken cancellation)
    {
        if (unknownJob is not { } job) return false;
        int world;
        JsonElement reply;
        try
        {
            world = await GetWorldAsync(cancellation);
            if (contextLoader != unknownLoader) { ClearUnknown(); return true; }
            reply = await EvaluateAsync($"globalThis.haoduoyuDesktopImport.poll({job})", world, cancellation);
        }
        catch (Exception error) when (error is not OperationCanceledException && error is not TodoImportException { Code: "IMPORT_DOCUMENT_CHANGED" })
        {
            return false;
        }
        if (reply.ValueKind != JsonValueKind.Object || !reply.TryGetProperty("state", out var state) ||
            state.GetString() is not ("ok" or "error")) return false;
        ClearUnknown();
        return true;
    }

    private void ClearUnknown()
    {
        stateUnknown = false;
        unknownJob = null;
        unknownLoader = null;
    }

    // reportNotSent: a failure before the page controller accepted the request (page reloading,
    // isolated world unavailable, document changed) is IMPORT_NOT_SENT, because nothing was written.
    private async Task<T> InvokeAsync<T>(string operation, object args, bool mayWrite, bool reportNotSent = false)
    {
        if (!await serial.WaitAsync(TimeSpan.FromSeconds(25))) throw new TodoImportException("IMPORT_BUSY");
        var requested = false;
        var answered = false;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            RequireCurrentDocument();
            if (stateUnknown && !await RecoverAsync(deadline.Token)) throw new TodoImportException("IMPORT_STATE_UNKNOWN");
            var world = await GetWorldAsync(deadline.Token);
            var id = JsonSerializer.Serialize(Guid.NewGuid().ToString("N"));
            var start = $"globalThis.haoduoyuDesktopImport.start({JsonSerializer.Serialize(operation)},{id},{JsonSerializer.Serialize(args, Json)})";
            // Remember this job before it can be accepted, so a lost receipt names the job to ask about.
            unknownJob = id;
            unknownLoader = contextLoader;
            JsonElement reply;
            while (true)
            {
                // A timed-out read may still occupy the page controller. Only retry
                // start after an explicit refusal: it has not accepted this request.
                if (deadline.IsCancellationRequested) throw new TodoImportException("IMPORT_BUSY");
                RequireCurrentDocument();
                requested = true;
                reply = await EvaluateAsync(start, world, deadline.Token);
                if (reply.GetProperty("state").GetString() != "error" ||
                    reply.GetProperty("code").GetString() != "IMPORT_BUSY") break;
                requested = false;
                try { await Task.Delay(100, deadline.Token); }
                catch (OperationCanceledException) { throw new TodoImportException("IMPORT_BUSY"); }
            }
            while (true)
            {
                switch (reply.GetProperty("state").GetString())
                {
                    case "ok":
                        var value = reply.GetProperty("value").Deserialize<T>(Json)
                            ?? throw new TodoImportException("IMPORT_CONTROLLER_ERROR");
                        requested = false;
                        return value;
                    case "error":
                        var code = reply.GetProperty("code").GetString() ?? "IMPORT_INTERNAL";
                        if (code == "IMPORT_NO_JOB") throw new TodoImportException("IMPORT_STATE_UNKNOWN");
                        requested = false;
                        answered = true;
                        throw new TodoImportException(code);
                    case "pending":
                        await Task.Delay(50, deadline.Token);
                        reply = await EvaluateAsync($"globalThis.haoduoyuDesktopImport.poll({id})", world, deadline.Token);
                        break;
                    default:
                        throw new TodoImportException("IMPORT_CONTROLLER_ERROR");
                }
            }
        }
        catch when (requested)
        {
            if (!mayWrite) throw new TodoImportException("IMPORT_READ_UNAVAILABLE");
            stateUnknown = true;
            throw new TodoImportException("IMPORT_STATE_UNKNOWN");
        }
        catch (Exception error) when (reportNotSent && !answered &&
            error is not TodoImportException { Code: "IMPORT_STATE_UNKNOWN" or "IMPORT_BUSY" })
        {
            throw new TodoImportException("IMPORT_NOT_SENT");
        }
        finally { serial.Release(); }
    }
}
