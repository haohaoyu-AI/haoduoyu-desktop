using System.Text.Json;
using Haoduoyu.OriginalUi.Policy;

namespace Microsoft.Web.WebView2.Core;

internal sealed record BridgeCall(string Method, string JobId, string? Operation);

// Only the native dispatch is under test. Every start and poll crosses its real
// JSON protocol boundary. No WebView process, profile, disk database or page is opened.
internal sealed class CoreWebView2(Func<BridgeCall, Task<object>> respond)
{
    public string Source => RequestPolicy.StartUrl;
    // A reload keeps the URL but replaces the loader and destroys every isolated world.
    public string LoaderId { get; set; } = "loader-1";
    public int WorldsCreated { get; private set; }
    private int liveWorld = -1;

    public void Reload() { LoaderId += "+"; liveWorld = -1; }

    public async Task<string> CallDevToolsProtocolMethodAsync(string method, string payload)
    {
        if (method == "Page.getFrameTree")
            return JsonSerializer.Serialize(new {frameTree = new {frame = new {id = "test-frame", loaderId = LoaderId, url = Source}}});
        if (method == "Page.createIsolatedWorld")
        {
            liveWorld = 17 + WorldsCreated++;
            return JsonSerializer.Serialize(new {executionContextId = liveWorld});
        }
        if (method != "Runtime.evaluate") throw new InvalidOperationException(method);

        using var input = JsonDocument.Parse(payload);
        if (input.RootElement.GetProperty("contextId").GetInt32() != liveWorld)
            throw new ArgumentException("Cannot find context with specified id");
        var expression = input.RootElement.GetProperty("expression").GetString()!;
        const string prefix = "globalThis.haoduoyuDesktopImport.";
        if (!expression.StartsWith(prefix, StringComparison.Ordinal))
        {
            if (!expression.StartsWith("void Object.defineProperty", StringComparison.Ordinal)
                && !expression.Contains("export function createDesktopImportController", StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected world initialization");
            return """{"result":{"type":"undefined"}}""";
        }
        var open = expression.IndexOf('(', prefix.Length);
        var verb = expression[prefix.Length..open];
        using var args = JsonDocument.Parse("[" + expression[(open + 1)..^1] + "]");
        var argv = args.RootElement;
        var call = verb switch {
            "start" => new BridgeCall(verb, argv[1].GetString()!, argv[0].GetString()),
            "poll" => new BridgeCall(verb, argv[0].GetString()!, null),
            _ => throw new InvalidDataException(verb),
        };
        return JsonSerializer.Serialize(new {result = new {value = await respond(call)}});
    }
}
