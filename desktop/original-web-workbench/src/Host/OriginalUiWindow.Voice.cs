#if DESKTOP_PRODUCTION
using System.Text.Json;
using System.Windows;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private bool VoiceEnabled => websiteSyncTransport is not null && SupportsNativeData && !SyntheticTrial.Enabled &&
        recoveryWorkspace is null && !recoveryStaging;
    private static readonly string VoiceDocumentHeaders = RequestPolicy.SecurityHeaders.Replace(
        "microphone=()", "microphone=(self)", StringComparison.Ordinal);
    private string? activeVoiceId;
    private CancellationTokenSource? activeVoiceCancellation;

    private bool CanRequestVoicePermission(CoreWebView2 core, CoreWebView2PermissionRequestedEventArgs args) =>
        VoiceEnabled && !failed && !flushingClose && RequestPolicy.IsVoiceDocument(core.Source) &&
        args.PermissionKind == CoreWebView2PermissionKind.Microphone && args.IsUserInitiated &&
        Uri.TryCreate(args.Uri, UriKind.Absolute, out var origin) &&
        origin.GetLeftPart(UriPartial.Authority) == RequestPolicy.Origin;

    private async Task ConnectDesktopVoiceAsync(CoreWebView2 core)
    {
        core.Settings.IsWebMessageEnabled = true;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            $"if(self===top && location.origin==={JsonSerializer.Serialize(RequestPolicy.Origin)}) " +
            "{Object.defineProperty(globalThis,'__haoduoyuDesktopVoice',{value:true});" +
            "Object.defineProperty(globalThis,'__haoduoyuDesktopLocalSpeech',{value:true});}");
        core.WebMessageReceived += OnDesktopVoiceMessage;
        core.SourceChanged += (_, _) => StopDesktopVoice(core);
        ConnectLocalSpeech(core);
    }

    private void StopDesktopVoice(CoreWebView2? core = null)
    {
        activeVoiceCancellation?.Cancel();
        _ = localSpeech?.Cancel();
        if (core is null || failed) return;
        try
        {
            if (RequestPolicy.IsDocumentNavigation(core.Source))
                core.PostWebMessageAsJson("""{"type":"haoduoyu:voice-stop"}""");
        }
        catch (InvalidOperationException) { /* A disposed WebView has already stopped capture. */ }
    }

    private async void OnDesktopVoiceMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (sender is not CoreWebView2 core || !VoiceEnabled || failed || flushingClose ||
            !RequestPolicy.IsVoiceDocument(core.Source) || args.Source != core.Source) return;
        var source = args.Source;
        var raw = args.WebMessageAsJson;
        if (raw.Length > DesktopVoiceTranscription.MaxEncodedAudioLength + 256 || !raw.StartsWith("[", StringComparison.Ordinal))
            return;
        try
        {
            using var message = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 2 });
            var envelope = message.RootElement;
            if (envelope.ValueKind != JsonValueKind.Array || envelope.GetArrayLength() < 2 ||
                envelope[0].ValueKind != JsonValueKind.String || envelope[1].ValueKind != JsonValueKind.String ||
                envelope[1].GetString() is not { } id || !Guid.TryParseExact(id, "D", out _)) return;

            var kind = envelope[0].GetString();
            if (kind == "haoduoyu:voice-cancel" && envelope.GetArrayLength() == 2)
            {
                if (id == activeVoiceId) activeVoiceCancellation?.Cancel();
                return;
            }
            if (kind != "haoduoyu:voice-send" || envelope.GetArrayLength() != 4 ||
                envelope[2].ValueKind != JsonValueKind.String || envelope[3].ValueKind != JsonValueKind.String) return;

            var mime = envelope[2].GetString();
            var audio = envelope[3].GetString()!;
            if (DesktopVoiceTranscription.AudioType(mime) is null || audio.Length == 0)
            {
                SendDesktopVoiceResult(core, id, 415);
                return;
            }
            if (audio.Length > DesktopVoiceTranscription.MaxEncodedAudioLength)
            {
                SendDesktopVoiceResult(core, id, 413);
                return;
            }
            if (activeVoiceCancellation is not null)
            {
                SendDesktopVoiceResult(core, id, 409);
                return;
            }

            using var cancellation = new CancellationTokenSource();
            activeVoiceCancellation = cancellation;
            activeVoiceId = id;
            var epoch = importDocumentEpoch;
            try
            {
                var consent = MessageBox.Show(this,
                    "把这段录音发送到好多鱼网站（haoduoyu.xyz），由 Google Speech-to-Text 转成文字？确认后，识别结果会填入当前输入框。",
                    "发送录音并转文字", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                if (cancellation.IsCancellationRequested || failed || flushingClose ||
                    epoch != importDocumentEpoch || source != core.Source) return;
                if (consent != MessageBoxResult.OK)
                {
                    SendDesktopVoiceResult(core, id, 499);
                    return;
                }

                using var transport = new DesktopVoiceTranscription();
                var (status, text) = await transport.TranscribeAsync(mime, audio, cancellation.Token);
                if (!cancellation.IsCancellationRequested && !failed && !flushingClose &&
                    epoch == importDocumentEpoch && source == core.Source)
                    SendDesktopVoiceResult(core, id, status, text);
            }
            finally
            {
                activeVoiceCancellation = null;
                activeVoiceId = null;
            }
        }
        catch (JsonException) { }
        catch (InvalidOperationException) when (failed || flushingClose || !IsLoaded) { }
    }

    private static void SendDesktopVoiceResult(CoreWebView2 core, string id, int status, string? text = null) =>
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "haoduoyu:voice-result", id, status, text }));
}
#endif
