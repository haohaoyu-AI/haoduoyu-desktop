#if DESKTOP_PRODUCTION
using Windows.Devices.Enumeration;
using Windows.Media.SpeechRecognition;

namespace Haoduoyu.OriginalUi;

/// <summary>
/// Windows dictation (WinRT <see cref="SpeechRecognizer"/>, zh-CN topic grammar). Windows sends the
/// audio to Microsoft's online speech service while 联机语音识别 is on; nothing goes to haoduoyu.xyz.
/// </summary>
internal sealed class WindowsSpeechEngine : ILocalSpeechEngine
{
    internal static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(5);
    private SpeechRecognizer? recognizer;
    private bool listening;

    public event Action<string>? Hypothesis;
    public event Action<string>? Result;
    public event Action<LocalSpeechEnd>? Completed;

    internal static Windows.Globalization.Language? ChineseDictationLanguage() =>
        SpeechRecognizer.SupportedTopicLanguages.FirstOrDefault(language =>
            language.LanguageTag.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) ||
            language.LanguageTag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase));

    public async Task<LocalSpeechUnavailable?> StartAsync(CancellationToken cancellation)
    {
        var language = ChineseDictationLanguage();
        if (language is null) return LocalSpeechUnavailable.LanguagePack;
        var microphones = await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture);
        // Each await may outlast a stop, a hidden window or a page change: re-check before going further.
        if (cancellation.IsCancellationRequested) return null;
        if (!microphones.Any(device => device.IsEnabled)) return LocalSpeechUnavailable.Microphone;

        recognizer = new SpeechRecognizer(language);
        recognizer.Constraints.Add(new SpeechRecognitionTopicConstraint(SpeechRecognitionScenario.Dictation, "dictation"));
        var compiled = await recognizer.CompileConstraintsAsync();
        if (cancellation.IsCancellationRequested) return null;
        if (compiled.Status != SpeechRecognitionResultStatus.Success) return Unavailable(compiled.Status);

        recognizer.Timeouts.InitialSilenceTimeout = SilenceTimeout;
        recognizer.Timeouts.EndSilenceTimeout = TimeSpan.FromMilliseconds(800);
        recognizer.ContinuousRecognitionSession.AutoStopSilenceTimeout = SilenceTimeout;
        recognizer.HypothesisGenerated += (_, args) => Hypothesis?.Invoke(args.Hypothesis.Text);
        recognizer.ContinuousRecognitionSession.ResultGenerated += (_, args) =>
        {
            if (args.Result.Status == SpeechRecognitionResultStatus.Success &&
                args.Result.Confidence != SpeechRecognitionConfidence.Rejected && !string.IsNullOrEmpty(args.Result.Text))
                Result?.Invoke(args.Result.Text);
        };
        recognizer.ContinuousRecognitionSession.Completed += (_, args) =>
        {
            listening = false;
            Completed?.Invoke(End(args.Status));
        };
        await recognizer.ContinuousRecognitionSession.StartAsync(SpeechContinuousRecognitionMode.Default);
        // If cancellation arrived during this last await, the owner sees listening and cancels the session.
        listening = true;
        return null;
    }

    internal static LocalSpeechUnavailable Unavailable(SpeechRecognitionResultStatus status) => status switch
    {
        SpeechRecognitionResultStatus.TopicLanguageNotSupported or SpeechRecognitionResultStatus.GrammarLanguageMismatch
            => LocalSpeechUnavailable.LanguagePack,
        SpeechRecognitionResultStatus.NetworkFailure => LocalSpeechUnavailable.Network,
        SpeechRecognitionResultStatus.MicrophoneUnavailable => LocalSpeechUnavailable.Microphone,
        _ => LocalSpeechUnavailable.Error
    };

    internal static LocalSpeechEnd End(SpeechRecognitionResultStatus status) => status switch
    {
        SpeechRecognitionResultStatus.Success or SpeechRecognitionResultStatus.UserCanceled => LocalSpeechEnd.Stopped,
        SpeechRecognitionResultStatus.TimeoutExceeded => LocalSpeechEnd.Silence,
        SpeechRecognitionResultStatus.NetworkFailure => LocalSpeechEnd.Network,
        SpeechRecognitionResultStatus.MicrophoneUnavailable => LocalSpeechEnd.Microphone,
        _ => LocalSpeechEnd.Error
    };

    public async Task StopAsync()
    {
        // Called only after StartAsync finished. StopAsync waits for the last phrase; ResultGenerated and Completed follow.
        if (recognizer is not null && listening) await recognizer.ContinuousRecognitionSession.StopAsync();
        else Completed?.Invoke(LocalSpeechEnd.Stopped);
    }

    public async Task CancelAsync()
    {
        if (recognizer is not null && listening) await recognizer.ContinuousRecognitionSession.CancelAsync();
    }

    public void Dispose()
    {
        listening = false;
        recognizer?.Dispose();
        recognizer = null;
    }
}
#endif
