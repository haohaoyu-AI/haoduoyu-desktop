#if DESKTOP_PRODUCTION
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;
internal sealed partial class OriginalUiWindow
{
    private async void OnWorkspaceRequest(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (sender is not CoreWebView2 core || websiteSyncTransport is null || failed || flushingClose ||
            args.Source != core.Source || !RequestPolicy.IsDocumentNavigation(args.Source)) return;
        var raw = args.WebMessageAsJson;
        if (!raw.StartsWith('[') || raw.Length > 200000) return;
        string? id = null;
        var epoch = importDocumentEpoch;
        object result;
        try {
            using var message = JsonDocument.Parse(raw);
            var parts = message.RootElement;
            if (parts.GetArrayLength()!=6 || parts[0].GetString()!="workspace-edit") return;
            id = parts[1].GetString();
            if (!Guid.TryParseExact(id,"D",out _)) return;
            var data = await websiteSyncTransport.WorkspaceAsync(parts[2].GetString()!,parts[3].GetString()!,
                parts[4].GetString()!,parts[5],websiteSyncLifetime.Token);
            result = new {data};
        } catch (WebsiteReadException e) {result = new {status=e.Status,code=e.Message};}
        catch (Exception e) when (e is InvalidOperationException or JsonException or KeyNotFoundException or IOException or HttpRequestException or OperationCanceledException or ArgumentException)
        { result = new {code="WORKSPACE_UNAVAILABLE"}; }
        if (id is not null && !failed && !websiteSyncLifetime.IsCancellationRequested && epoch==importDocumentEpoch &&
            RequestPolicy.IsDocumentNavigation(core.Source)) core.PostWebMessageAsJson(JsonSerializer.Serialize(new {kind="workspace-result",id,result}));
    }
}
#endif
