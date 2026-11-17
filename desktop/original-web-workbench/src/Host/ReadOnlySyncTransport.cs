#if DESKTOP_READ_ONLY_SYNC_CANDIDATE
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Haoduoyu.OriginalUi;

internal sealed class ReadOnlySyncTransport(HttpMessageHandler? handler = null) : IDisposable
{
    private const string Origin = "https://haoduoyu.xyz";
    private const string Snapshot = "/workbench-snapshot?window=";
    private const string DatePrefix = Snapshot + "date&date=";
    private const string Version = "&version=2";
    private const int MaxBytes = 2 * 1024 * 1024;
    private readonly HttpClient client = new(handler ?? new HttpClientHandler {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
    }) { Timeout = TimeSpan.FromSeconds(25) };

    internal static bool Allows(string? path)
    {
        if (path is "/auth/me" or "/workbench-snapshot/scope" or Snapshot + "recent" + Version) return true;
        return path is not null && path.Length == DatePrefix.Length + 10 + Version.Length &&
            path.StartsWith(DatePrefix, StringComparison.Ordinal) && path.EndsWith(Version, StringComparison.Ordinal) &&
            DateOnly.TryParseExact(path.AsSpan(DatePrefix.Length, 10), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }

    internal async Task<object> ReadAsync(string path, CancellationToken token)
    {
        if (!Allows(path)) return Failure("DESKTOP_SYNC_ROUTE_DENIED", 400);
        using var request = new HttpRequestMessage(HttpMethod.Get, Origin + "/api/v1" + path);
        request.Headers.Add("Accept", "application/json");
        request.Headers.Add("Origin", Origin);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? (retry?.Date is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.Zero);
                return Failure(status switch {
                    426 => "SNAPSHOT_UPGRADE_REQUIRED", 429 => "SNAPSHOT_RATE_LIMIT", _ => "DESKTOP_SYNC_HTTP"
                }, status, Math.Max(0, (long)delay.TotalMilliseconds));
            }
            if (response.Content.Headers.ContentType?.MediaType != "application/json" ||
                response.Content.Headers.ContentLength > MaxBytes)
                return Failure("OFFLINE_SNAPSHOT_INVALID", status);
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var output = new MemoryStream();
            var buffer = new byte[16384];
            int count;
            while ((count = await stream.ReadAsync(buffer, token)) != 0)
            {
                if (output.Length + count > MaxBytes) return Failure("OFFLINE_SNAPSHOT_INVALID", status);
                output.Write(buffer, 0, count);
            }
            using var parsed = JsonDocument.Parse(output.GetBuffer().AsMemory(0, (int)output.Length));
            return parsed.RootElement.ValueKind == JsonValueKind.Object &&
                parsed.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                ? new { value = data.Clone() } : Failure("OFFLINE_SNAPSHOT_INVALID", status);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Failure("NETWORK_UNAVAILABLE"); }
        catch (HttpRequestException) { return Failure("NETWORK_UNAVAILABLE"); }
        catch (IOException) { return Failure("NETWORK_UNAVAILABLE"); }
        catch (JsonException) { return Failure("OFFLINE_SNAPSHOT_INVALID"); }
    }

    private static object Failure(string code, int? status = null, long retryAfterMs = 0) => new {
        error = new {code, status, retryAfterMs}
    };

    public void Dispose() => client.Dispose();
}
#endif
