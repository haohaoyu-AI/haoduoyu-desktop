using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Haoduoyu.OriginalUi;

internal static class TodoRestoreFiles
{
    internal const string Format = "haoduoyu-desktop-logical-backup-v1";
    internal const string DatabaseName = "haoduoyu-standalone-local-v1";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal sealed class OpenedBackup(FileStream stream, string path, string json, string sha256) : IAsyncDisposable
    {
        internal string Path { get; } = path;
        internal string Json { get; } = json;
        internal string Sha256 { get; } = sha256;
        public ValueTask DisposeAsync() => stream.DisposeAsync();
    }

    // The returned lease keeps the backup locked against writes and deletion while it is used.
    internal static async Task<OpenedBackup> OpenAsync(string path, string? expectedSha256 = null)
    {
        var file = TodoImportFiles.OpenBackupRead(path, out var fullPath);
        try
        {
            var bytes = new byte[(int)file.Length];
            try
            {
                await file.ReadExactlyAsync(bytes).ConfigureAwait(false);
                if (file.ReadByte() != -1) throw Invalid();
                TodoImportFiles.RecheckOpenFile(fullPath, file);
                var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
                if (expectedSha256 is not null && !StringComparer.Ordinal.Equals(actual, expectedSha256))
                    throw Invalid();
                var json = Utf8.GetString(bytes);
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 40 });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("payload", out var payload)
                    || payload.ValueKind != JsonValueKind.Object || !HasValue(payload, "format", Format)
                    || !HasValue(payload, "name", DatabaseName)) throw Invalid();
                return new OpenedBackup(file, fullPath, json, actual);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch
        {
            await file.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static bool HasValue(JsonElement element, string property, string expected) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
        && StringComparer.Ordinal.Equals(value.GetString(), expected);

    private static InvalidDataException Invalid() => new("Invalid or changed desktop backup file.");
}
