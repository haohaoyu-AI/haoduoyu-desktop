#if DESKTOP_PRODUCTION
using System.Diagnostics;
using System.Text.Json;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private LocalSpeechCoordinator? localSpeech;

    private void ConnectLocalSpeech(CoreWebView2 core)
    {
        localSpeech = new LocalSpeechCoordinator(
            () => new WindowsSpeechEngine(),
            json =>
            {
                if (failed || flushingClose || !RequestPolicy.IsVoiceDocument(core.Source)) return;
                try { core.PostWebMessageAsJson(json); }
                catch (InvalidOperationException) { /* The WebView closed while recognition was finishing. */ }
            },
            action => Dispatcher.InvokeAsync(action));
        core.WebMessageReceived += OnLocalSpeechMessage;
        core.SourceChanged += (_, _) => localSpeech?.Cancel();
        Closed += (_, _) => localSpeech?.Cancel();
    }

    private async void OnLocalSpeechMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (sender is not CoreWebView2 core || localSpeech is null || !VoiceEnabled || failed || flushingClose ||
            !RequestPolicy.IsVoiceDocument(core.Source) || args.Source != core.Source) return;
        var raw = args.WebMessageAsJson;
        if (raw.Length > 256 || !raw.StartsWith("[\"haoduoyu:speech-", StringComparison.Ordinal)) return;
        try
        {
            using var message = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 2 });
            var envelope = message.RootElement;
            if (envelope.ValueKind != JsonValueKind.Array || envelope.GetArrayLength() != 2 ||
                envelope[0].ValueKind != JsonValueKind.String || envelope[1].ValueKind != JsonValueKind.String) return;
            var kind = envelope[0].GetString();
            var value = envelope[1].GetString();
            if (kind == "haoduoyu:speech-settings")
            {
                // Only the fixed ms-settings: pages in LocalSpeechErrors.SettingsUri can be opened.
                if (LocalSpeechErrors.SettingsUri(value) is { } uri)
                    Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
                return;
            }
            if (value is null || !Guid.TryParseExact(value, "D", out _)) return;
            switch (kind)
            {
                case "haoduoyu:speech-start": await localSpeech.StartAsync(value); break;
                case "haoduoyu:speech-stop": await localSpeech.StopAsync(value); break;
                case "haoduoyu:speech-cancel": localSpeech.Cancel(value); break;
            }
        }
        catch (JsonException) { }
        catch (System.ComponentModel.Win32Exception) { /* No handler for ms-settings: on this system. */ }
        catch (InvalidOperationException) when (failed || flushingClose || !IsLoaded) { }
    }
}
#endif
