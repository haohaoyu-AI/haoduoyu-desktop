#if DESKTOP_PRODUCTION
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Haoduoyu.OriginalUi;

internal sealed partial class ReadOnlySyncTransport
{
    internal async Task<List<JsonElement>> DownloadAiReportsAsync(CancellationToken token)
    {
        // This endpoint has offsets and per-row content hashes, but no pinned read revision.
        var reports = await ReadAiReportPagesAsync(token);
        var repeated = await ReadAiReportPagesAsync(token);
        if (reports.Count != repeated.Count || !reports.Zip(repeated).All(pair =>
                ReadText(pair.First, "id") == ReadText(pair.Second, "id") &&
                ReadText(pair.First, "content_hash") == ReadText(pair.Second, "content_hash")))
            throw new WebsiteReadException("AI_REPORTS_CHANGED", 409);
        return reports;
    }

    private async Task<List<JsonElement>> ReadAiReportPagesAsync(CancellationToken token)
    {
        var reports = new List<JsonElement>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        for (var offset = 0;; offset += 100)
        {
            var page = await GetDataAsync("/ai-reports?offset=" + offset.ToString(CultureInfo.InvariantCulture), token);
            if (page.ValueKind != JsonValueKind.Object || !page.TryGetProperty("items", out var items) ||
                items.ValueKind != JsonValueKind.Array || !page.TryGetProperty("has_more", out var more) ||
                more.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                items.GetArrayLength() > 100 || more.GetBoolean() && items.GetArrayLength() != 100)
                throw new WebsiteReadException("AI_REPORTS_INVALID");
            bytes += Encoding.UTF8.GetByteCount(items.GetRawText());
            if (reports.Count + items.GetArrayLength() > 20000 || bytes > 16 * 1024 * 1024)
                throw new WebsiteReadException("AI_REPORTS_TOO_LARGE");
            foreach (var row in items.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || ReadText(row, "id") is not { } id ||
                    !Guid.TryParseExact(id, "D", out _) || !ids.Add(id) ||
                    string.IsNullOrWhiteSpace(ReadText(row, "author")) || string.IsNullOrWhiteSpace(ReadText(row, "content")) ||
                    !DateTimeOffset.TryParse(ReadText(row, "created_at"), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out _) ||
                    ReadText(row, "content_hash") is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigitLower))
                    throw new WebsiteReadException("AI_REPORTS_INVALID");
                reports.Add(row);
            }
            if (!more.GetBoolean()) return reports;
        }
    }
}
#endif
