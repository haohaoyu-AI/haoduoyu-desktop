#if DESKTOP_PRODUCTION
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Haoduoyu.OriginalUi;

internal sealed partial class ReadOnlySyncTransport
{
    internal const int MaxNoteSuggestionMessage = 64 * 1024;
    private const int MaxNoteSuggestionBody = 16 * 1024;
    private const int MaxNoteSuggestionResponse = 32 * 1024;
    private static readonly JsonSerializerOptions SuggestionJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static bool ValidSuggestionLabels(JsonElement labels) =>
        labels.ValueKind == JsonValueKind.Array && labels.GetArrayLength() <= 40 &&
        labels.EnumerateArray().All(label => label.ValueKind == JsonValueKind.String &&
            label.GetString() is { Length: > 0 and <= 40 } name && name.EnumerateRunes().Count() <= 32 &&
            !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl));

    private static bool ValidNoteSuggestion(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object ||
            !data.EnumerateObject().Select(entry => entry.Name).Order(StringComparer.Ordinal)
                .SequenceEqual(["current", "labels", "text"]) ||
            data.GetProperty("text").ValueKind != JsonValueKind.String ||
            data.GetProperty("text").GetString() is not { Length: <= 4000 } text ||
            text.Trim().EnumerateRunes().Count() < 4 ||
            text.Any(character => char.IsControl(character) && character is not ('\t' or '\r' or '\n')))
            return false;
        return ValidSuggestionLabels(data.GetProperty("labels")) && ValidSuggestionLabels(data.GetProperty("current"));
    }

    internal async Task<JsonElement?> SuggestNoteAsync(JsonElement input, CancellationToken token)
    {
        try
        {
            if (!ValidNoteSuggestion(input)) return null;
            var json = JsonSerializer.Serialize(input, SuggestionJson);
            if (Encoding.UTF8.GetByteCount(json) > MaxNoteSuggestionBody) return null;
            using var request = new HttpRequestMessage(HttpMethod.Post, Origin + "/api/v1/note-suggest");
            request.Headers.Add("Accept", "application/json");
            request.Headers.Add("Origin", Origin);
            request.Headers.Add("X-Public-Business", "1");
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(25));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "application/json" ||
                response.Content.Headers.ContentLength > MaxNoteSuggestionResponse) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var read = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer, deadline.Token)) != 0)
            {
                if (read.Length + count > MaxNoteSuggestionResponse) return null;
                read.Write(buffer, 0, count);
            }
            using var parsed = JsonDocument.Parse(read.GetBuffer().AsMemory(0, (int)read.Length), new JsonDocumentOptions { MaxDepth = 8 });
            if (parsed.RootElement.ValueKind != JsonValueKind.Object ||
                !parsed.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("needs_model", out var used) || used.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
            return data.Clone();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (HttpRequestException) { return null; }
        catch (IOException) { return null; }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }
}
#endif
