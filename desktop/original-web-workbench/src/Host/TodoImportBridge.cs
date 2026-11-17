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
internal sealed class TodoImportBridge(CoreWebView2 core, Func<bool> currentDocument, bool allowRestore = false, bool allowSticky = false)
{
    private const string ResourceName = "DesktopImportAddon";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private int? contextId;
    private bool busy;
    private bool stateUnknown;

    internal static bool IsAvailable =>
        typeof(TodoImportBridge).Assembly.GetManifestResourceInfo(ResourceName) is not null;

    internal Task<TodoImportPreview> PreviewAsync(string sourceJson, string sourceOwnerId, string sourceNamespace) =>
        InvokeAsync<TodoImportPreview>("preview", new { sourceJson, sourceOwnerId, sourceNamespace });

    internal Task<TodoImportBackup> CreateBackupAsync(string previewId) =>
        InvokeAsync<TodoImportBackup>("backup", new { previewId });

    internal Task<TodoImportBackup> ExportBackupAsync() =>
        InvokeAsync<TodoImportBackup>("backupExport", new { });

    internal Task<JsonElement> CallStickyTodoAsync(string path, string method, JsonElement? body)
    {
        if (!allowSticky) throw new TodoImportException("IMPORT_BAD_REQUEST");
        return InvokeAsync<JsonElement>("stickyTodo", new { path, method, body });
    }

    internal async Task<string?> TryReadStickyDayTokenAsync(string date)
    {
        if (!allowSticky || busy || stateUnknown || !currentDocument()) return null;
        var value = await InvokeAsync<JsonElement>("stickyDayToken", new { date }, readProbe: true);
        var token = value.GetString();
        return token is { Length: 64 } && token.All(char.IsAsciiHexDigitLower) ? token : null;
    }

    internal Task<TodoImportResult> CommitAsync(string previewId, string backupSha256) =>
        InvokeAsync<TodoImportResult>("commit", new { previewId, backupSha256 });

    internal Task<TodoRestorePreview> PreviewRestoreAsync(string backupJson) =>
        InvokeAsync<TodoRestorePreview>("restorePreview", new { backupJson });

    internal Task<TodoRestoreApplied> RestoreAsync(string backupJson, string backupSha256, bool verifyOnly)
    {
        if (!allowRestore) throw new TodoImportException("RESTORE_DISABLED");
        return InvokeAsync<TodoRestoreApplied>("restoreApply", new { backupJson, backupSha256, verifyOnly });
    }

    internal async Task CancelAsync()
    {
        if (contextId is not null && !stateUnknown && currentDocument())
            await InvokeAsync<JsonElement>("cancel", new { });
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
        if (contextId is int world) return world;
        var tree = await CallAsync("Page.getFrameTree", new { }, cancellation);
        var frame = tree.GetProperty("frameTree").GetProperty("frame");
        if (!RequestPolicy.IsDocumentNavigation(frame.GetProperty("url").GetString()) ||
            frame.TryGetProperty("parentId", out _))
            throw new TodoImportException("IMPORT_DOCUMENT_CHANGED");
        var frameId = frame.GetProperty("id").GetString();
        var result = await CallAsync("Page.createIsolatedWorld", new {
            frameId, worldName = "haoduoyu-native-todo-import"
        }, cancellation);
        world = result.GetProperty("executionContextId").GetInt32();
        using var resource = typeof(TodoImportBridge).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new TodoImportException("IMPORT_UNAVAILABLE");
        if (resource.Length is <= 0 or > 512 * 1024) throw new TodoImportException("IMPORT_UNAVAILABLE");
        using var reader = new StreamReader(resource, new UTF8Encoding(false, true), false);
        var script = await reader.ReadToEndAsync(cancellation);
        if (allowRestore)
            await EvaluateAsync("void Object.defineProperty(globalThis,'__haoduoyuNativeRecoveryTarget',{value:true});", world, cancellation);
        if (allowSticky)
            await EvaluateAsync("void Object.defineProperty(globalThis,'__haoduoyuNativeSticky',{value:true});", world, cancellation);
        await EvaluateAsync(script, world, cancellation);
        contextId = world;
        return world;
    }

    private async Task<T> InvokeAsync<T>(string operation, object args, bool readProbe = false)
    {
        if (busy || stateUnknown) throw new TodoImportException("IMPORT_STATE_UNKNOWN");
        busy = true;
        var requested = false;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            var world = await GetWorldAsync(deadline.Token);
            var id = JsonSerializer.Serialize(Guid.NewGuid().ToString("N"));
            var start = $"globalThis.haoduoyuDesktopImport.start({JsonSerializer.Serialize(operation)},{id},{JsonSerializer.Serialize(args, Json)})";
            requested = true;
            var reply = await EvaluateAsync(start, world, deadline.Token);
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
            if (readProbe) throw new TodoImportException("IMPORT_DAY_TOKEN_UNAVAILABLE");
            stateUnknown = true;
            throw new TodoImportException("IMPORT_STATE_UNKNOWN");
        }
        finally { busy = false; }
    }
}
