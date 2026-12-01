using System.Text.Json;
using Haoduoyu.OriginalUi;

// Windows dictation is replaced by a scripted engine; CI runners have no microphone.
internal static class LocalSpeechCoordinatorTests
{
    private sealed class ScriptedEngine : ILocalSpeechEngine
    {
        internal LocalSpeechUnavailable? StartResult;
        internal Exception? StartError;
        internal bool Stopped, Cancelled, Disposed;
        public event Action<string>? Hypothesis;
        public event Action<string>? Result;
        public event Action<LocalSpeechEnd>? Completed;
        public Task<LocalSpeechUnavailable?> StartAsync() =>
            StartError is not null ? Task.FromException<LocalSpeechUnavailable?>(StartError) : Task.FromResult(StartResult);
        public Task StopAsync() { Stopped = true; return Task.CompletedTask; }
        public Task CancelAsync() { Cancelled = true; return Task.CompletedTask; }
        public void Dispose() => Disposed = true;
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
        var coordinator = new LocalSpeechCoordinator(() => factory(), json => posted.Add(Describe(json)), action => action());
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
        coordinator.Cancel(first);
        engine.Hear("取消后");
        engine.End(LocalSpeechEnd.Stopped);
        Check(engine.Cancelled && engine.Disposed && posted.Count == count && coordinator.ActiveId is null,
            "cancel releases the engine without further messages");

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
