using System.Text.Json;
using Haoduoyu.OriginalUi;

// Windows dictation is replaced by a scripted engine; CI runners have no microphone.
internal static class LocalSpeechCoordinatorTests
{
    private sealed class ScriptedEngine : ILocalSpeechEngine
    {
        internal LocalSpeechUnavailable? StartResult;
        internal Exception? StartError;
        // A pending gate models a slow step such as device enumeration.
        internal TaskCompletionSource? Gate;
        internal bool Listening, Stopped, Cancelled, Disposed, StoppedWhileStarting;
        internal int DisposeCount;
        private bool starting;
        public event Action<string>? Hypothesis;
        public event Action<string>? Result;
        public event Action<LocalSpeechEnd>? Completed;
        public async Task<LocalSpeechUnavailable?> StartAsync(CancellationToken cancellation)
        {
            starting = true;
            try
            {
                if (Gate is not null) await Gate.Task;
                if (StartError is not null) throw StartError;
                // Like WinRT, the last step can finish after cancellation; the owner must then cancel it.
                if (StartResult is null) Listening = true;
                return StartResult;
            }
            finally { starting = false; }
        }
        public Task StopAsync() { StoppedWhileStarting |= starting; Stopped = true; return Task.CompletedTask; }
        public Task CancelAsync() { if (Listening) Cancelled = true; Listening = false; return Task.CompletedTask; }
        public void Dispose() { Disposed = true; DisposeCount++; Listening = false; }
        internal void Hear(string text) => Hypothesis?.Invoke(text);
        internal void Commit(string text) => Result?.Invoke(text);
        internal void End(LocalSpeechEnd reason) => Completed?.Invoke(reason);
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException("Local speech contract failed: " + message);
        Console.WriteLine("PASS " + message);
    }

    private static string Describe(string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        var text = root.GetProperty("text").ValueKind == JsonValueKind.String ? root.GetProperty("text").GetString() : null;
        var reason = root.GetProperty("reason").ValueKind == JsonValueKind.String ? root.GetProperty("reason").GetString() : null;
        return root.GetProperty("type").GetString() + ":" + root.GetProperty("event").GetString() + ":" + (text ?? reason ?? "");
    }

    internal static async Task RunAsync()
    {
        var engines = new List<ScriptedEngine>();
        var posted = new List<string>();
        ScriptedEngine Next() { var engine = new ScriptedEngine(); engines.Add(engine); return engine; }
        Func<ScriptedEngine> factory = Next;
        var visible = true;
        var coordinator = new LocalSpeechCoordinator(() => factory(), json => posted.Add(Describe(json)), action => action(), () => visible);
        var first = Guid.NewGuid().ToString("D");
        var second = Guid.NewGuid().ToString("D");

        await coordinator.StartAsync(first);
        var engine = engines[^1];
        Check(posted[^1] == "haoduoyu:speech:ready:", "a started session reports ready");
        engine.Hear("今天");
        engine.Hear("今天下午");
        engine.Commit("今天下午开会。");
        Check(posted.Skip(1).SequenceEqual(["haoduoyu:speech:hypothesis:今天", "haoduoyu:speech:hypothesis:今天下午",
            "haoduoyu:speech:result:今天下午开会。"]), "hypotheses stream before the finalized phrase");

        await coordinator.StartAsync(second);
        Check(posted[^1] == "haoduoyu:speech:unavailable:busy" && engines.Count == 1, "only one session listens at a time");

        await coordinator.StopAsync(second);
        Check(!engine.Stopped, "another session id cannot stop the active one");
        await coordinator.StopAsync(first);
        engine.End(LocalSpeechEnd.Stopped);
        Check(engine.Stopped && engine.Disposed && posted[^1] == "haoduoyu:speech:end:stopped" && coordinator.ActiveId is null,
            "stop waits for the engine to complete, then releases it");
        var count = posted.Count;
        engine.Hear("迟到");
        Check(posted.Count == count, "events from a finished engine are dropped");

        await coordinator.StartAsync(second);
        engine = engines[^1];
        engine.End(LocalSpeechEnd.Silence);
        Check(posted[^1] == "haoduoyu:speech:end:silence", "a silence timeout is reported");

        await coordinator.StartAsync(first);
        engine = engines[^1];
        count = posted.Count;
        await coordinator.Cancel(first);
        engine.Hear("取消后");
        engine.End(LocalSpeechEnd.Stopped);
        Check(engine.Cancelled && engine.Disposed && posted.Count == count && coordinator.ActiveId is null,
            "cancel releases the engine without further messages");

        // Cancel (page change, tray hide, close or the page's start timeout) while the engine is still starting.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory = () => { var scripted = Next(); scripted.Gate = gate; return scripted; };
        count = posted.Count;
        var starting = coordinator.StartAsync(first);
        engine = engines[^1];
        var released = coordinator.Cancel();
        Check(!engine.Disposed && coordinator.ActiveId is null, "a starting engine is not disposed under its own start");
        gate.SetResult();
        await starting;
        await released;
        Check(!engine.Listening && engine.Cancelled && engine.DisposeCount == 1 && posted.Count == count,
            "a microphone opened after cancel is closed again, once, with no ready message");
        await coordinator.StartAsync(second);
        Check(posted[^1] == "haoduoyu:speech:ready:" && coordinator.ActiveId == second, "a new session can start after a cancelled start");
        await coordinator.Cancel();

        // Stop while the engine is still starting waits instead of reporting a false completion.
        gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory = () => { var scripted = Next(); scripted.Gate = gate; return scripted; };
        count = posted.Count;
        starting = coordinator.StartAsync(first);
        engine = engines[^1];
        var stopping = coordinator.StopAsync(first);
        Check(!engine.Stopped && posted.Count == count, "stop does not run before the start finishes");
        gate.SetResult();
        await starting;
        await stopping;
        Check(engine.Stopped && !engine.StoppedWhileStarting && posted[^1] == "haoduoyu:speech:ready:", "stop runs after the engine is listening");
        engine.End(LocalSpeechEnd.Stopped);
        Check(posted[^1] == "haoduoyu:speech:end:stopped" && engine.DisposeCount == 1, "the stopped session is released once");
        factory = Next;

        // A start request that arrives after the window was hidden (tray) or began closing.
        visible = false;
        count = engines.Count;
        await coordinator.StartAsync(first);
        Check(posted[^1] == "haoduoyu:speech:unavailable:hidden" && engines.Count == count && coordinator.ActiveId is null,
            "a hidden window refuses a late start without creating an engine");
        visible = true;

        // The window hides while the engine is still opening the microphone.
        gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory = () => { var scripted = Next(); scripted.Gate = gate; return scripted; };
        count = posted.Count;
        starting = coordinator.StartAsync(first);
        engine = engines[^1];
        visible = false;
        gate.SetResult();
        await starting;
        await coordinator.LastCancellation;
        Check(!engine.Listening && engine.Cancelled && engine.DisposeCount == 1 && coordinator.ActiveId is null &&
            posted[^1] == "haoduoyu:speech:unavailable:hidden" && !posted.Skip(count).Contains("haoduoyu:speech:ready:"),
            "a window hidden during start closes the microphone again and never reports ready");
        visible = true;
        factory = Next;

        factory = () => { var scripted = Next(); scripted.StartResult = LocalSpeechUnavailable.LanguagePack; return scripted; };
        await coordinator.StartAsync(first);
        Check(posted[^1] == "haoduoyu:speech:unavailable:language-pack" && engines[^1].Disposed && coordinator.ActiveId is null,
            "a missing zh-CN dictation language is reported for fallback");

        factory = () => { var scripted = Next(); scripted.StartError = new UnauthorizedAccessException(); return scripted; };
        await coordinator.StartAsync(first);
        Check(posted[^1] == "haoduoyu:speech:unavailable:microphone-privacy", "a denied microphone is reported");

        factory = () => { var scripted = Next(); scripted.StartError = new System.Runtime.InteropServices.COMException("privacy", LocalSpeechErrors.SpeechPrivacyNotAccepted); return scripted; };
        await coordinator.StartAsync(first);
        Check(posted[^1] == "haoduoyu:speech:unavailable:speech-privacy", "online speech privacy off is reported");

        factory = () => throw new System.Runtime.InteropServices.COMException("no recognizer", LocalSpeechErrors.NoCaptureDevice);
        await coordinator.StartAsync(first);
        Check(posted[^1] == "haoduoyu:speech:unavailable:microphone" && coordinator.ActiveId is null, "a missing microphone is reported");

        Check(LocalSpeechErrors.SettingsUri("speech") == "ms-settings:speech" &&
            LocalSpeechErrors.SettingsUri("speech-privacy") == "ms-settings:privacy-speech" &&
            LocalSpeechErrors.SettingsUri("microphone-privacy") == "ms-settings:privacy-microphone" &&
            LocalSpeechErrors.SettingsUri("ms-settings:windowsupdate") is null && LocalSpeechErrors.SettingsUri("https://example.com") is null,
            "only fixed settings pages can be opened");
    }
}
