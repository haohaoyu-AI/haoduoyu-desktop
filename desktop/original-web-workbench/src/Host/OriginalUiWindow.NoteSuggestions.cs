#if DESKTOP_PRODUCTION
using System.Text.Json;
using System.Web;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private bool NoteSuggestionsEnabled => websiteSyncTransport is not null && SupportsNativeData &&
        !SyntheticTrial.Enabled && recoveryWorkspace is null && !recoveryStaging;
    private CancellationTokenSource? noteSuggestionCancellation;
    private string? noteSuggestionId;

    private async Task ConnectNoteSuggestionsAsync(CoreWebView2 core)
    {
        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            $"if(self===top && location.origin==={JsonSerializer.Serialize(RequestPolicy.Origin)}) " +
            "Object.defineProperty(globalThis,'__haoduoyuDesktopNoteSuggestions',{value:true});");
        core.WebMessageReceived += OnNoteSuggestionMessage;
        core.SourceChanged += (_, _) => noteSuggestionCancellation?.Cancel();
        Closed += (_, _) => noteSuggestionCancellation?.Cancel();
    }

    private static bool IsNoteSuggestionDocument(string? source) =>
        RequestPolicy.IsDocumentNavigation(source) &&
        HttpUtility.ParseQueryString(new Uri(source!).Query)["page"] is "notes" or "ideas";

    private async void OnNoteSuggestionMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (sender is not CoreWebView2 core || !NoteSuggestionsEnabled || failed || flushingClose ||
            args.Source != core.Source || !IsNoteSuggestionDocument(args.Source)) return;
        var source = args.Source;
        var raw = args.WebMessageAsJson;
        if (raw.Length > ReadOnlySyncTransport.MaxNoteSuggestionMessage || !raw.StartsWith('[')) return;
        try
        {
            using var message = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 5 });
            var envelope = message.RootElement;
            if (envelope.ValueKind != JsonValueKind.Array || envelope.GetArrayLength() is < 2 or > 3 ||
                envelope[0].ValueKind != JsonValueKind.String || envelope[1].ValueKind != JsonValueKind.String ||
                envelope[1].GetString() is not { } id || !Guid.TryParseExact(id, "D", out _)) return;
            var kind = envelope[0].GetString();
            if (kind == "haoduoyu:note-suggestion-cancel" && envelope.GetArrayLength() == 2)
            {
                if (id == noteSuggestionId) noteSuggestionCancellation?.Cancel();
                return;
            }
            if (kind != "haoduoyu:note-suggestion-send" || envelope.GetArrayLength() != 3) return;
            if (noteSuggestionCancellation is not null)
            {
                PostNoteSuggestion(core, id, null);
                return;
            }

            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(websiteSyncLifetime.Token);
            noteSuggestionCancellation = cancellation;
            noteSuggestionId = id;
            var epoch = importDocumentEpoch;
            try
            {
                var suggestion = await websiteSyncTransport!.SuggestNoteAsync(envelope[2], cancellation.Token);
                if (!cancellation.IsCancellationRequested && !failed && !flushingClose &&
                    epoch == importDocumentEpoch && source == core.Source)
                    PostNoteSuggestion(core, id, suggestion);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            finally
            {
                noteSuggestionCancellation = null;
                noteSuggestionId = null;
            }
        }
        catch (JsonException) { }
        catch (InvalidOperationException) { }
    }

    private static void PostNoteSuggestion(CoreWebView2 core, string id, JsonElement? data) =>
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "haoduoyu:note-suggestion-result", id, data }));
}
#endif
