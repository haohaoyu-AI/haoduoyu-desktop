using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Haoduoyu.OriginalUi;

internal static class NoteSuggestionTransportTests
{
    private sealed class Stub : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        internal HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        internal string Response { get; set; } = """{"data":{"needs_model":true,"todos":[],"labels":["测试"]}}""";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Require(request.Method == HttpMethod.Post && request.RequestUri?.AbsoluteUri == "https://haoduoyu.xyz/api/v1/note-suggest");
            Require(request.Headers.GetValues("Origin").Single() == "https://haoduoyu.xyz" &&
                request.Headers.GetValues("X-Public-Business").Single() == "1");
            Require(request.Headers.Authorization is null && !request.Headers.Contains("Cookie"));
            Require(request.Content?.Headers.ContentType?.MediaType == "application/json");
            using var sent = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Require(sent.RootElement.GetProperty("text").GetString() == "纯合成的碎碎念" &&
                sent.RootElement.EnumerateObject().Count() == 3);
            return new HttpResponseMessage(Status) { Content = new StringContent(Response, Encoding.UTF8, "application/json") };
        }
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Native AI note suggestion contract failed");
    }

    internal static async Task RunAsync()
    {
        using var stub = new Stub();
        using var transport = new ReadOnlySyncTransport(stub);
        var token = CancellationToken.None;
        var labels = new string[] { string.Concat(Enumerable.Repeat("🐠", 20)) };
        var payload = JsonSerializer.SerializeToElement(new { text = "纯合成的碎碎念", labels, current = Array.Empty<string>() });
        var result = await transport.SuggestNoteAsync(payload, token);
        Require(result is { } accepted && accepted.GetProperty("needs_model").GetBoolean() && stub.Calls == 1);
        var oversizedText = JsonSerializer.SerializeToElement(new { text = new string('字', 4001), labels, current = labels });
        using var duplicate = JsonDocument.Parse("""{"text":"纯合成的碎碎念","text":"纯合成的碎碎念","labels":[],"current":[]}""");
        Require(await transport.SuggestNoteAsync(oversizedText, token) is null &&
            await transport.SuggestNoteAsync(duplicate.RootElement, token) is null && stub.Calls == 1);
        stub.Status = HttpStatusCode.Found;
        Require(await transport.SuggestNoteAsync(payload, token) is null && stub.Calls == 2);
        stub.Status = HttpStatusCode.OK;
        stub.Response = new string(' ', 32 * 1024 + 1);
        Require(await transport.SuggestNoteAsync(payload, token) is null && stub.Calls == 3);
        stub.Response = """{"data":{"todos":[]}}""";
        Require(await transport.SuggestNoteAsync(payload, token) is null && stub.Calls == 4);
        Console.WriteLine("PASS synthetic bounded consented note inference HTTP contract");
    }
}
