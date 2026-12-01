#if DESKTOP_PRODUCTION || DESKTOP_VOICE_TEST
using System.Text.Json;

namespace Haoduoyu.OriginalUi;

/// <summary>Why the Windows recognizer cannot be used; each value maps to a Chinese prompt and a settings page in the renderer.</summary>
internal enum LocalSpeechUnavailable
{
    LanguagePack,
    Microphone,
    MicrophonePrivacy,
    SpeechPrivacy,
    Network,
    Busy,
    Error
}

/// <summary>How a running recognition session ended.</summary>
internal enum LocalSpeechEnd
{
    Stopped,
    Silence,
    Network,
    Microphone,
    Error
}

/// <summary>A continuous dictation engine. Events may fire on any thread.</summary>
internal interface ILocalSpeechEngine : IDisposable
{
    event Action<string>? Hypothesis;
    event Action<string>? Result;
    event Action<LocalSpeechEnd>? Completed;
    /// <summary>Returns null once listening has started, or the reason the engine cannot listen.</summary>
    Task<LocalSpeechUnavailable?> StartAsync();
    Task StopAsync();
    Task CancelAsync();
}

internal static class LocalSpeechErrors
{
    // SPERR_SPEECH_PRIVACY_POLICY_NOT_ACCEPTED: 设置 → 隐私和安全性 → 语音 → 联机语音识别 is off.
    internal const int SpeechPrivacyNotAccepted = unchecked((int)0x80045509);
    internal const int AccessDenied = unchecked((int)0x80070005);
    // Windows reports a missing or disabled capture endpoint with these codes.
    internal const int NoCaptureDevice = unchecked((int)0xC00D36D5);
    internal const int AudioEndpointNotFound = unchecked((int)0x88890004);
    internal const int ElementNotFound = unchecked((int)0x80070490);
    internal const int NetworkUnreachable = unchecked((int)0x80072EE7);

    internal static LocalSpeechUnavailable Classify(Exception error) => error switch
    {
        UnauthorizedAccessException => LocalSpeechUnavailable.MicrophonePrivacy,
        _ => Classify(error.HResult)
    };

    internal static LocalSpeechUnavailable Classify(int hresult) => hresult switch
    {
        SpeechPrivacyNotAccepted => LocalSpeechUnavailable.SpeechPrivacy,
        AccessDenied => LocalSpeechUnavailable.MicrophonePrivacy,
        NoCaptureDevice or AudioEndpointNotFound or ElementNotFound => LocalSpeechUnavailable.Microphone,
        NetworkUnreachable => LocalSpeechUnavailable.Network,
        _ => LocalSpeechUnavailable.Error
    };

    internal static string Name(LocalSpeechUnavailable reason) => reason switch
    {
        LocalSpeechUnavailable.LanguagePack => "language-pack",
        LocalSpeechUnavailable.Microphone => "microphone",
        LocalSpeechUnavailable.MicrophonePrivacy => "microphone-privacy",
        LocalSpeechUnavailable.SpeechPrivacy => "speech-privacy",
        LocalSpeechUnavailable.Network => "network",
        LocalSpeechUnavailable.Busy => "busy",
        _ => "error"
    };

    internal static string Name(LocalSpeechEnd reason) => reason switch
    {
        LocalSpeechEnd.Stopped => "stopped",
        LocalSpeechEnd.Silence => "silence",
        LocalSpeechEnd.Network => "network",
        LocalSpeechEnd.Microphone => "microphone",
        _ => "error"
    };

    /// <summary>The only system pages the renderer may ask the host to open.</summary>
    internal static string? SettingsUri(string? key) => key switch
    {
        "speech" => "ms-settings:speech",
        "speech-privacy" => "ms-settings:privacy-speech",
        "microphone-privacy" => "ms-settings:privacy-microphone",
        "sound" => "ms-settings:sound",
        _ => null
    };
}

/// <summary>
/// Runs at most one Windows dictation session for the renderer and turns engine events into
/// <c>haoduoyu:speech</c> web messages. Stale events from a replaced session are dropped.
/// </summary>
internal sealed class LocalSpeechCoordinator(Func<ILocalSpeechEngine> createEngine, Action<string> post, Action<Action> dispatch)
{
    private ILocalSpeechEngine? engine;
    private string? activeId;
    private int generation;

    internal string? ActiveId => activeId;

    internal async Task StartAsync(string id)
    {
        if (activeId is not null)
        {
            Send(id, "unavailable", reason: LocalSpeechErrors.Name(LocalSpeechUnavailable.Busy));
            return;
        }
        var current = ++generation;
        activeId = id;
        ILocalSpeechEngine created;
        try { created = createEngine(); }
        catch (Exception error)
        {
            Release(current);
            Send(id, "unavailable", reason: LocalSpeechErrors.Name(LocalSpeechErrors.Classify(error)));
            return;
        }
        engine = created;
        created.Hypothesis += text => dispatch(() => { if (current == generation) Send(id, "hypothesis", text); });
        created.Result += text => dispatch(() => { if (current == generation) Send(id, "result", text); });
        created.Completed += reason => dispatch(() =>
        {
            if (current != generation) return;
            Release(current);
            Send(id, "end", reason: LocalSpeechErrors.Name(reason));
        });
        LocalSpeechUnavailable? unavailable;
        try { unavailable = await created.StartAsync(); }
        catch (Exception error) { unavailable = LocalSpeechErrors.Classify(error); }
        if (current != generation) return;
        if (unavailable is { } reason)
        {
            Release(current);
            Send(id, "unavailable", reason: LocalSpeechErrors.Name(reason));
            return;
        }
        Send(id, "ready");
    }

    internal async Task StopAsync(string id)
    {
        if (id != activeId || engine is not { } running) return;
        var current = generation;
        try { await running.StopAsync(); }
        catch (Exception)
        {
            if (current != generation) return;
            Release(current);
            Send(id, "end", reason: LocalSpeechErrors.Name(LocalSpeechEnd.Error));
        }
    }

    /// <summary>Drops the session without sending further events (the renderer already gave up on it).</summary>
    internal void Cancel(string? id = null)
    {
        if (activeId is null || (id is not null && id != activeId)) return;
        var running = Release(generation, dispose: false);
        if (running is not null) _ = CancelQuietly(running);
    }

    private static async Task CancelQuietly(ILocalSpeechEngine running)
    {
        try { await running.CancelAsync(); }
        catch (Exception) { /* The session is already abandoned. */ }
        finally { running.Dispose(); }
    }

    private ILocalSpeechEngine? Release(int current, bool dispose = true)
    {
        if (current != generation) return null;
        var finished = engine;
        engine = null;
        activeId = null;
        generation++;
        if (dispose) finished?.Dispose();
        return finished;
    }

    private void Send(string id, string kind, string? text = null, string? reason = null) =>
        post(JsonSerializer.Serialize(new { type = "haoduoyu:speech", id, @event = kind, text, reason }));
}
#endif
