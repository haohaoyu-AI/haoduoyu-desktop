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
    /// <summary>The window is hidden (tray) or closing: no microphone may be opened.</summary>
    Hidden,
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
    /// <summary>
    /// Returns null once listening has started, or the reason the engine cannot listen. After
    /// <paramref name="cancellation"/> is signalled it must not take further steps toward opening the
    /// microphone; if it was already listening, its owner calls <see cref="CancelAsync"/> next.
    /// </summary>
    Task<LocalSpeechUnavailable?> StartAsync(CancellationToken cancellation);
    /// <summary>Only called after <see cref="StartAsync"/> has finished.</summary>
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
        LocalSpeechUnavailable.Hidden => "hidden",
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
/// <c>haoduoyu:speech</c> web messages. Each session owns its engine: stop and cancel wait for a start
/// that is still opening the microphone, and exactly one path disposes the engine.
/// All members run on the UI thread; engine events are marshalled there by <c>dispatch</c>.
/// <c>canListen</c> reports whether the window may capture audio (visible, not closing); it is checked
/// before a session is created and again once its engine has started.
/// </summary>
internal sealed class LocalSpeechCoordinator(Func<ILocalSpeechEngine> createEngine, Action<string> post, Action<Action> dispatch,
    Func<bool>? canListen = null)
{
    private sealed class Session(string id, ILocalSpeechEngine engine)
    {
        internal readonly string Id = id;
        internal readonly ILocalSpeechEngine Engine = engine;
        internal readonly CancellationTokenSource Cancellation = new();
        internal Task<LocalSpeechUnavailable?> Starting = Task.FromResult<LocalSpeechUnavailable?>(null);
        private bool disposed;

        internal void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Engine.Dispose();
        }
    }

    private Session? active;

    internal string? ActiveId => active?.Id;

    /// <summary>The release of the most recently cancelled session (exposed for tests).</summary>
    internal Task LastCancellation { get; private set; } = Task.CompletedTask;

    internal async Task StartAsync(string id)
    {
        if (active is not null)
        {
            Send(id, "unavailable", reason: LocalSpeechErrors.Name(LocalSpeechUnavailable.Busy));
            return;
        }
        // A start request can arrive after the window was hidden or began closing.
        if (canListen?.Invoke() == false)
        {
            Send(id, "unavailable", reason: LocalSpeechErrors.Name(LocalSpeechUnavailable.Hidden));
            return;
        }
        ILocalSpeechEngine engine;
        try { engine = createEngine(); }
        catch (Exception error)
        {
            Send(id, "unavailable", reason: LocalSpeechErrors.Name(LocalSpeechErrors.Classify(error)));
            return;
        }
        var session = new Session(id, engine);
        active = session;
        engine.Hypothesis += text => dispatch(() => { if (active == session) Send(id, "hypothesis", text); });
        engine.Result += text => dispatch(() => { if (active == session) Send(id, "result", text); });
        engine.Completed += reason => dispatch(() =>
        {
            if (active != session) return;
            active = null;
            session.Dispose();
            Send(id, "end", reason: LocalSpeechErrors.Name(reason));
        });
        session.Starting = StartEngineAsync(session);
        var unavailable = await session.Starting;
        // Cancelled while starting: ReleaseCancelledAsync owns the engine now.
        if (active != session) return;
        if (unavailable is { } reason)
        {
            active = null;
            session.Dispose();
            Send(id, "unavailable", reason: LocalSpeechErrors.Name(reason));
            return;
        }
        // Hidden or closing while the microphone was opening: close it again right away.
        if (canListen?.Invoke() == false)
        {
            _ = Cancel(id);
            Send(id, "unavailable", reason: LocalSpeechErrors.Name(LocalSpeechUnavailable.Hidden));
            return;
        }
        Send(id, "ready");
    }

    private static async Task<LocalSpeechUnavailable?> StartEngineAsync(Session session)
    {
        try { return await session.Engine.StartAsync(session.Cancellation.Token); }
        catch (OperationCanceledException) when (session.Cancellation.IsCancellationRequested) { return null; }
        catch (Exception error) { return LocalSpeechErrors.Classify(error); }
    }

    internal async Task StopAsync(string id)
    {
        if (active is not { } session || session.Id != id) return;
        // Never report a stop for an engine that is still opening the microphone.
        await session.Starting;
        if (active != session) return;
        try { await session.Engine.StopAsync(); }
        catch (Exception)
        {
            if (active != session) return;
            active = null;
            session.Dispose();
            Send(id, "end", reason: LocalSpeechErrors.Name(LocalSpeechEnd.Error));
        }
    }

    /// <summary>
    /// Drops the session without sending further events (the renderer already gave up on it, or the
    /// window is hiding or closing). The microphone is released even if the engine is still starting.
    /// </summary>
    internal Task Cancel(string? id = null)
    {
        if (active is not { } session || (id is not null && session.Id != id)) return Task.CompletedTask;
        active = null;
        session.Cancellation.Cancel();
        return LastCancellation = ReleaseCancelledAsync(session);
    }

    private static async Task ReleaseCancelledAsync(Session session)
    {
        try
        {
            await session.Starting;
            await session.Engine.CancelAsync();
        }
        catch (Exception) { /* The session is already abandoned. */ }
        finally { session.Dispose(); }
    }

    private void Send(string id, string kind, string? text = null, string? reason = null) =>
        post(JsonSerializer.Serialize(new { type = "haoduoyu:speech", id, @event = kind, text, reason }));
}
#endif
