using System.IO;
using System.Text.Json;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed class RecoveryWorkspace
{
    internal const int IdLength = 20;
    private const string Format = "haoduoyu-recovery-workspace-v1";
    private const string IntentFile = "intent.json";
    private const string CompleteFile = "complete.json";
    private readonly string folder;
    internal string Id { get; }
    internal string Sha256 { get; }
    internal string Profile => Path.Combine(folder, "WebView2");
    internal bool Completed { get; private set; }

    private RecoveryWorkspace(string folder, string id, string sha256, bool completed)
    {
        this.folder = folder;
        Id = id;
        Sha256 = sha256;
        Completed = completed;
    }

    private static bool IsHex(string value, int length) =>
        value.Length == length && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static RecoveryWorkspace Begin(string root, string sha256)
    {
        if (!IsHex(sha256, 64)) throw new TodoImportException("RESTORE_WORKSPACE_INVALID");
        var id = sha256[..IdLength];
        var folder = WorkspaceFolder(root, id);
        var intent = Path.Combine(folder, IntentFile);
        if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
        FileSystemTrust.RejectLinksInExistingPath(folder);
        if (!File.Exists(intent))
        {
            // Never attach a newly selected backup to an unidentified nonempty folder.
            if (Directory.EnumerateFileSystemEntries(folder).Any(entry => !IsInterruptedIntent(entry)))
                throw new TodoImportException("RESTORE_WORKSPACE_INVALID");
            WriteNewMarker(intent, id, sha256);
        }
        var workspace = Read(root, id);
        if (workspace.Sha256 != sha256) throw new TodoImportException("RESTORE_WORKSPACE_INVALID");
        return workspace;
    }

    private static bool IsInterruptedIntent(string entry)
    {
        const string prefix = IntentFile + ".";
        var name = Path.GetFileName(entry);
        if (name.Length != prefix.Length + 32 + ".tmp".Length ||
            !name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(".tmp", StringComparison.Ordinal) ||
            !IsHex(name[prefix.Length..^4], 32) || !File.Exists(entry)) return false;
        FileSystemTrust.RejectLinksInExistingPath(entry);
        return true;
    }

    internal static string[] CompletedIds(string root)
    {
        FileSystemTrust.RejectLinksInExistingPath(root);
        if (!Directory.Exists(root)) return [];
        var ids = new List<string>();
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            var id = Path.GetFileName(folder);
            if (!IsHex(id, IdLength)) continue;
            try { if (Open(root, id).Completed) ids.Add(id); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or JsonException)
            { /* Incomplete or invalid folders are never offered as completed workspaces. */ }
        }
        return ids.Order(StringComparer.Ordinal).ToArray();
    }

    internal static RecoveryWorkspace Open(string root, string id)
    {
        var workspace = Read(root, id);
        if (!workspace.Completed)
            throw new TodoImportException("RESTORE_WORKSPACE_INCOMPLETE");
        return workspace;
    }

    private static RecoveryWorkspace Read(string root, string id)
    {
        var folder = WorkspaceFolder(root, id);
        var sha = ReadMarker(Path.Combine(folder, IntentFile), id);
        var complete = Path.Combine(folder, CompleteFile);
        FileSystemTrust.RejectLinksInExistingPath(complete);
        if (Directory.Exists(complete)) throw new TodoImportException("RESTORE_WORKSPACE_INVALID");
        var completed = File.Exists(complete);
        if (completed && ReadMarker(complete, id) != sha) throw new TodoImportException("RESTORE_WORKSPACE_INVALID");
        var profile = Path.Combine(folder, "WebView2");
        FileSystemTrust.RejectLinksInExistingPath(profile);
        if (completed && !Directory.Exists(profile)) throw new TodoImportException("RESTORE_WORKSPACE_INCOMPLETE");
        return new RecoveryWorkspace(folder, id, sha, completed);
    }

    internal void MarkComplete()
    {
        if (Completed) return;
        if (ReadMarker(Path.Combine(folder, IntentFile), Id) != Sha256)
            throw new TodoImportException("RESTORE_WORKSPACE_INVALID");
        WriteNewMarker(Path.Combine(folder, CompleteFile), Id, Sha256);
        Completed = true;
    }

    internal static void ValidateProfile(string profile)
    {
        FileSystemTrust.RejectLinksInExistingPath(profile);
        // A previously opened recovery profile must not redirect WebView2 into another workspace.
        var pending = new Stack<string>();
        pending.Push(profile);
        var count = 0;
        while (pending.TryPop(out var directory))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(entry);
                if (++count > 100000 || (attributes & FileAttributes.ReparsePoint) != 0)
                    throw new TodoImportException("RESTORE_WORKSPACE_INVALID");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                    continue;
                }
                using var file = File.OpenHandle(entry, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                FileLinkCount.RequireSingleLink(file);
            }
        }
    }

    private static string WorkspaceFolder(string root, string id)
    {
        if (!IsHex(id, IdLength)) throw new TodoImportException("RESTORE_WORKSPACE_INVALID");
        var folder = Path.Combine(Path.GetFullPath(root), id);
        FileSystemTrust.RejectLinksInExistingPath(folder);
        return folder;
    }

    private static string ReadMarker(string path, string id)
    {
        FileSystemTrust.RejectLinksInExistingPath(path);
        if (!File.Exists(path)) throw new TodoImportException("RESTORE_WORKSPACE_INCOMPLETE");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        FileLinkCount.RequireSingleLink(input.SafeFileHandle);
        if (input.Length is < 2 or > 1024) throw new TodoImportException("RESTORE_WORKSPACE_INVALID");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 3 });
        var marker = json.RootElement;
        var properties = marker.ValueKind == JsonValueKind.Object ? marker.EnumerateObject().Select(p => p.Name).ToArray() : [];
        if (properties.Length != 3 || properties.Distinct(StringComparer.Ordinal).Count() != 3 ||
            !marker.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != Format ||
            !marker.TryGetProperty("id", out var markerId) || markerId.ValueKind != JsonValueKind.String || markerId.GetString() != id ||
            !marker.TryGetProperty("sha256", out var digest) || digest.ValueKind != JsonValueKind.String ||
            digest.GetString() is not { } sha ||
            !IsHex(sha, 64) || !sha.StartsWith(id, StringComparison.Ordinal))
            throw new TodoImportException("RESTORE_WORKSPACE_INVALID");
        FileSystemTrust.RejectLinksInExistingPath(path);
        return sha;
    }

    private static void WriteNewMarker(string path, string id, string sha256)
    {
        FileSystemTrust.RejectLinksInExistingPath(path);
        var stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        // Leave an interrupted marker file for inspection. Never remove a workspace.
        using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 4096, FileOptions.WriteThrough))
        {
            output.Write(JsonSerializer.SerializeToUtf8Bytes(new { format = Format, id, sha256 }));
            output.Flush(flushToDisk: true);
        }
        FileSystemTrust.RejectLinksInExistingPath(stage);
        FileSystemTrust.RejectLinksInExistingPath(path);
        File.Move(stage, path, overwrite: false);
    }
}
