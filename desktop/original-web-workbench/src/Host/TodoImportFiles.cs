using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed record TodoImportSource(string Json, string OwnerId, string Namespace);

/// <summary>Native JSON input and verified, create-only backup output.</summary>
internal static class TodoImportFiles
{
    internal const int MaxSourceBytes = 1024 * 1024;
    internal const int MaxBackupBytes = 16 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex OwnerPattern = new(@"\A[a-f0-9]{8}-[a-f0-9]{4}-[1-8][a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}\z", RegexOptions.CultureInvariant);
    private static readonly Regex NamespacePattern = new(@"\A[A-Za-z0-9][A-Za-z0-9._:/-]{0,159}\z", RegexOptions.CultureInvariant);

    internal static async Task<TodoImportSource> ReadSourceAsync(string path)
    {
        var fullPath = LocalJsonPath(path, writable: false);
        await using var input = OpenLocalRead(fullPath, MaxSourceBytes);
        var bytes = new byte[(int)input.Length];
        try
        {
            await input.ReadExactlyAsync(bytes).ConfigureAwait(false);
            if (input.ReadByte() != -1) throw Invalid();
            RecheckOpenFile(fullPath, input);
            var json = Utf8.GetString(bytes);
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            RejectDuplicateProperties(root);
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format)
                || format.ValueKind != JsonValueKind.String || format.GetString() != "haoduoyu-business-todos-v1")
                throw Invalid();
            if (!root.TryGetProperty("owner_id", out var ownerValue) || ownerValue.ValueKind != JsonValueKind.String
                || ownerValue.GetString() is not { Length: 36 } owner || !OwnerPattern.IsMatch(owner)
                || !root.TryGetProperty("namespace", out var namespaceValue) || namespaceValue.ValueKind != JsonValueKind.String
                || namespaceValue.GetString() is not { Length: > 0 and <= 160 } name || !NamespacePattern.IsMatch(name))
                throw Invalid();
            return new TodoImportSource(json, owner, name);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static Task SaveNewBackupAsync(string path, string sourcePath, TodoImportBackup backup) =>
        SaveNewBackupCoreAsync(path, sourcePath, backup);

    internal static Task SaveNewBackupAsync(string path, TodoImportBackup backup) =>
        SaveNewBackupCoreAsync(path, null, backup);

    internal static string ValidateNewBackupPath(string path)
    {
        var fullPath = LocalJsonPath(path, writable: true);
        var parent = Path.GetDirectoryName(fullPath) ?? throw Invalid();
        if (!Directory.Exists(parent) || Path.Exists(fullPath)) throw Invalid();
        return fullPath;
    }

    private static async Task SaveNewBackupCoreAsync(string path, string? sourcePath, TodoImportBackup backup)
    {
        var fullPath = LocalJsonPath(path, writable: true);
        if (sourcePath is not null && StringComparer.OrdinalIgnoreCase.Equals(fullPath, LocalJsonPath(sourcePath, writable: false)))
            throw Invalid();
        var parent = Path.GetDirectoryName(fullPath) ?? throw Invalid();
        if (!Directory.Exists(parent)) throw Invalid();
        if (Utf8.GetByteCount(backup.Json) is < 2 or > MaxBackupBytes) throw Invalid();
        var bytes = Utf8.GetBytes(backup.Json);
        var staged = Path.Combine(parent, ".haoduoyu-import-" + Guid.NewGuid().ToString("N") + ".tmp");
        var stagedCreated = false;
        try
        {
            if (!HashMatches(Convert.ToHexStringLower(SHA256.HashData(bytes)), backup.Sha256)) throw Invalid();
            FileSystemTrust.RejectLinksInExistingPath(staged);
            await using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                stagedCreated = true;
                RecheckOpenFile(staged, output);
                await output.WriteAsync(bytes).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
                output.Position = 0;
                await CheckBackupHashAsync(output, backup.Sha256).ConfigureAwait(false);
                RecheckOpenFile(staged, output);
            }
            FileSystemTrust.RejectLinksInExistingPath(staged);
            FileSystemTrust.RejectLinksInExistingPath(fullPath);
            File.Move(staged, fullPath, overwrite: false);
            stagedCreated = false;
            await using var verified = await OpenVerifiedBackupAsync(fullPath, backup.Sha256).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            if (stagedCreated) TryDeleteStaged(staged);
        }
    }

    // Hold this handle during commit. FileShare.Read excludes writers and deletion on Windows.
    internal static async Task<FileStream> OpenVerifiedBackupAsync(string path, string expectedSha256)
    {
        var fullPath = LocalJsonPath(path, writable: true);
        var input = OpenLocalRead(fullPath, MaxBackupBytes);
        try
        {
            await CheckBackupHashAsync(input, expectedSha256).ConfigureAwait(false);
            RecheckOpenFile(fullPath, input);
            return input;
        }
        catch
        {
            await input.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static FileStream OpenBackupRead(string path, out string fullPath)
    {
        fullPath = LocalJsonPath(path, writable: false);
        return OpenLocalRead(fullPath, MaxBackupBytes);
    }

    private static FileStream OpenLocalRead(string fullPath, int maxBytes)
    {
        FileSystemTrust.RejectLinksInExistingPath(fullPath);
        var input = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            RecheckOpenFile(fullPath, input);
            if (input.Length < 2 || input.Length > maxBytes) throw Invalid();
            return input;
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    internal static void RecheckOpenFile(string fullPath, FileStream file)
    {
        FileLinkCount.RequireSingleLink(file.SafeFileHandle);
        FileSystemTrust.RejectLinksInExistingPath(fullPath);
    }

    private static async Task CheckBackupHashAsync(FileStream input, string expectedSha256)
    {
        var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(input).ConfigureAwait(false));
        if (!HashMatches(actual, expectedSha256)) throw Invalid();
    }

    private static bool HashMatches(string actual, string expected) =>
        expected.Length == 64 && StringComparer.OrdinalIgnoreCase.Equals(actual, expected);

    private static string LocalJsonPath(string path, bool writable)
    {
        // Reject remote, device and stream names before probing the filesystem.
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
            || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
            || path.Contains("://", StringComparison.Ordinal)) throw Invalid();
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath);
        if (root is null || root.Length != 3 || !char.IsAsciiLetter(root[0]) || root[1] != ':'
            || fullPath.AsSpan(root.Length).Contains(':')
            || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetExtension(fullPath), ".json")) throw Invalid();
        foreach (var segment in fullPath[root.Length..].Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }))
        {
            if (segment.Length == 0 || segment.EndsWith(' ') || segment.EndsWith('.') || IsDeviceName(segment))
                throw Invalid();
        }
        SyntheticTrial.RequireFile(fullPath);
        var driveType = new DriveInfo(root).DriveType;
        if (driveType is not (DriveType.Fixed or DriveType.Removable) && (writable || driveType != DriveType.CDRom))
            throw Invalid();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var product = Path.Combine(local, "Haoduoyu");
        var relative = Path.GetRelativePath(product, fullPath);
        if (relative == "." || (!Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))) throw Invalid();
        FileSystemTrust.RejectLinksInExistingPath(fullPath);
        return fullPath;
    }

    private static bool IsDeviceName(string segment)
    {
        var name = segment.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal)
                || name.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(name[3]));
    }

    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw Invalid();
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) RejectDuplicateProperties(item);
    }

    private static void TryDeleteStaged(string path)
    {
        try { FileSystemTrust.RejectLinksInExistingPath(path); File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    private static InvalidDataException Invalid() => new("Unsafe or invalid todo import file.");
}
