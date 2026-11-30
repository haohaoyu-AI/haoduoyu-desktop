using System.Net;
using System.Text;
using Haoduoyu.OriginalUi;

internal static class VoiceTransportTests
{
    internal static async Task<int> RunAsync()
    {
        var count = 0;
        void Check(bool result, string message)
        {
            if (!result) throw new Exception("FAIL: " + message);
            Console.WriteLine("PASS " + message);
            count++;
        }
        const string audio = "dGhpcyBpcyBhIHN5bnRoZXRpYyBmaXh0dXJl";
        using var handler = new VoiceHandler(async (request, token) =>
        {
            Check(request.Method == HttpMethod.Post &&
                request.RequestUri?.AbsoluteUri == "https://haoduoyu.xyz/api/v1/speech/transcribe",
                "voice uses only the published endpoint");
            Check(request.Headers.GetValues("Origin").Single() == "https://haoduoyu.xyz" &&
                request.Headers.GetValues("X-Public-Business").Single() == "1" &&
                !request.Headers.Contains("Cookie") && request.Headers.Authorization is null,
                "voice uses public identity without credentials");
            Check(request.Content?.Headers.ContentType?.MediaType == "audio/webm" &&
                await request.Content.ReadAsStringAsync(token) == "this is a synthetic fixture",
                "voice sends only the selected clip");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"data\":{\"text\":\"合成测试\"}}", Encoding.UTF8, "application/json")
            };
        });
        using var transport = new DesktopVoiceTranscription(handler);
        Check(await transport.TranscribeAsync("image/png", audio, default) == (415, null) &&
            await transport.TranscribeAsync("audio/webm", "?", default) == (400, null) &&
            await transport.TranscribeAsync("audio/webm", new string('A', DesktopVoiceTranscription.MaxEncodedAudioLength + 1), default) == (413, null) &&
            handler.Sent == 0, "invalid or oversized clips never make a request");
        Check(await transport.TranscribeAsync("audio/webm;codecs=opus", audio, default) == (200, "合成测试"),
            "voice returns recognized text without any data mutation route");
        Check(await transport.TranscribeAsync("audio/webm", audio, new CancellationToken(true)) == (499, null) &&
            handler.Sent == 1, "cancelled recording cannot begin an upload");
        using var redirect = new DesktopVoiceTranscription(new VoiceHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://example.invalid/") } })));
        Check(await redirect.TranscribeAsync("audio/webm", audio, default) == (302, null),
            "non-success result carries no recognized text");
        using var malformed = new DesktopVoiceTranscription(new VoiceHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]", Encoding.UTF8, "application/json") })));
        Check(await malformed.TranscribeAsync("audio/webm", audio, default) == (502, null),
            "unexpected transcription shape is rejected");
        using var cancel = new CancellationTokenSource();
        using var interrupted = new DesktopVoiceTranscription(new VoiceHandler(async (_, token) =>
        {
            cancel.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("This transfer should have been cancelled.");
        }));
        Check(await interrupted.TranscribeAsync("audio/webm", audio, cancel.Token) == (499, null),
            "cancelled transfer cannot return recognized text");
        return count;
    }

    private sealed class VoiceHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        internal int Sent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent++;
            return handle(request, cancellationToken);
        }
    }
}
