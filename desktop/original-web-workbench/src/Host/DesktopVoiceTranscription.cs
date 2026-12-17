#if DESKTOP_PRODUCTION || DESKTOP_VOICE_TEST
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Haoduoyu.OriginalUi;

internal sealed class DesktopVoiceTranscription(HttpMessageHandler? handler = null) : IDisposable
{
    internal const int MaxAudioBytes = 5 * 1024 * 1024;
    internal const int MaxEncodedAudioLength = (MaxAudioBytes + 2) / 3 * 4;
    private const int MaxResponseBytes = 16 * 1024;
    private const string Origin = "https://haoduoyu.xyz";
    private const string Endpoint = Origin + "/api/v1/speech/transcribe";

    // 网站打开登录以后借窗口里的登录（SiteLoginHandler）。
    private readonly HttpClient client = new(new SiteLoginHandler(handler ?? new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseDefaultCredentials = false
    })) { Timeout = TimeSpan.FromSeconds(45) };

    internal static string? AudioType(string? mime)
    {
        var type = mime?.Split(';', 2)[0].Trim().ToLowerInvariant();
        return type is "audio/webm" or "audio/mp4" or "audio/ogg" ? type : null;
    }

    internal async Task<(int Status, string? Text)> TranscribeAsync(string? mime, string audio, CancellationToken token)
    {
        if (token.IsCancellationRequested) return (499, null);
        var type = AudioType(mime);
        if (type is null) return (415, null);
        if (audio.Length > MaxEncodedAudioLength) return (413, null);
        byte[] bytes;
        try { bytes = Convert.FromBase64String(audio); }
        catch (FormatException) { return (400, null); }
        if (bytes.Length == 0) return (400, null);
        if (bytes.Length > MaxAudioBytes) return (413, null);

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new ByteArrayContent(bytes)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("Origin", Origin);
        request.Headers.Add("X-Public-Business", "1");

        // ResponseHeadersRead needs a deadline for reading the response body, too.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(client.Timeout);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var status = (int)response.StatusCode;
            if (status != 200) return (status, null);
            if (response.Content.Headers.ContentType?.MediaType != "application/json" ||
                response.Content.Headers.ContentLength > MaxResponseBytes) return (502, null);

            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var buffer = new byte[MaxResponseBytes + 1];
            var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, deadline.Token);
            if (count > MaxResponseBytes) return (502, null);
            using var result = JsonDocument.Parse(buffer.AsMemory(0, count), new JsonDocumentOptions { MaxDepth = 8 });
            if (result.RootElement.ValueKind == JsonValueKind.Object &&
                result.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                return (200, text.GetString());
            return (502, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return (499, null); }
        catch (OperationCanceledException) { return (504, null); }
        catch (HttpRequestException) { return (502, null); }
        catch (IOException) { return (502, null); }
        catch (JsonException) { return (502, null); }
    }

    public void Dispose() => client.Dispose();
}
#endif
