using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Haoduoyu.OriginalUi.Recorder;

/// <summary>
/// 3.9.9 录音没开始的原因：Windows 报的错归到哪一类，挂件顶栏的短话放得下，说明里写着下一步和要点的按钮，错误码留得下来。
/// </summary>
internal static class StartProblemTests
{
    private static void Expect(bool ok,string what){if(!ok)throw new Exception(what);}

    private static RecordingStartProblem Check(Exception error,bool opening,RecordingStartReason reason,string code)
    {
        var problem=RecordingStartProblem.From(error,opening);
        Expect(problem.Reason==reason,$"{error.GetType().Name} 0x{error.HResult:X8} (opening={opening}) classified as {problem.Reason}, expected {reason}");
        Expect(problem.Code==code,$"{reason}: code {problem.Code}, expected {code}");
        return problem;
    }

    internal static void Run()
    {
        // 打开麦克风时 Windows 拒绝：隐私设置里没让桌面应用用麦克风。
        var privacy=Check(new UnauthorizedAccessException(),true,RecordingStartReason.MicrophonePrivacy,"0x80070005");
        // 三个开关任何一个关着，Windows 都拒绝桌面程序用麦克风（CI 上「让应用访问你的麦克风」关着时也是），说明里要写全。
        Expect(privacy.Settings=="ms-settings:privacy-microphone" && privacy.Detail.Contains("「麦克风访问权限」") &&
            privacy.Detail.Contains("「让应用访问你的麦克风」") && privacy.Detail.Contains("「让桌面应用访问你的麦克风」"),"Privacy guidance");
        Check(new Exception("outer",new UnauthorizedAccessException()),true,RecordingStartReason.MicrophonePrivacy,"0x80070005");

        // 没有能用的录音设备；外面包了一层也认得出来，错误码取里层 Windows 原本报的。
        var none=Check(new COMException("No capture devices are available.",unchecked((int)0xC00DABE0)),true,RecordingStartReason.NoMicrophone,"0xC00DABE0");
        Expect(none.Settings=="ms-settings:sound","No microphone should open sound settings");
        Check(new Exception("outer",new COMException("not found",unchecked((int)0xC00D36D5))),true,RecordingStartReason.NoMicrophone,"0xC00D36D5");
        Check(new COMException("device invalidated",unchecked((int)0x88890004)),true,RecordingStartReason.NoMicrophone,"0x88890004");
        // 打开失败后查到一个录音设备都没有：MicrophoneCapture 已经标好原因，错误码仍是 Windows 原本报的。
        Check(new RecordingStartException(RecordingStartReason.NoMicrophone,new COMException("unspecified",unchecked((int)0x80004005))),true,
            RecordingStartReason.NoMicrophone,"0x80004005");

        // 被别的程序独占。
        Check(new COMException("in use",unchecked((int)0x8889000A)),true,RecordingStartReason.MicrophoneBusy,"0x8889000A");

        // 缺媒体组件：建 MediaCapture 时类没注册，这一步在打开麦克风之前。
        Check(new COMException("class not registered",unchecked((int)0x80040154)),false,RecordingStartReason.MediaComponents,"0x80040154");
        Check(new TypeLoadException(),true,RecordingStartReason.MediaComponents,"0x80131522");

        // 存不进本机：建文件夹、写记录时出错，或建录音文件时被拒绝，都不算麦克风权限。
        Check(new UnauthorizedAccessException(),false,RecordingStartReason.Storage,"0x80070005");
        Check(new DirectoryNotFoundException(),false,RecordingStartReason.Storage,"0x80070003");
        Check(new RecordingStartException(RecordingStartReason.Storage,new UnauthorizedAccessException()),true,RecordingStartReason.Storage,"0x80070005");
        Check(new IOException("disk full",unchecked((int)0x80070070)),true,RecordingStartReason.Storage,"0x80070070");

        // 说不清的原因照样给下一步，错误码留着排查。
        Check(new InvalidOperationException(),true,RecordingStartReason.Unknown,"0x80131509");
        Check(new COMException("unspecified",unchecked((int)0x80004005)),true,RecordingStartReason.Unknown,"0x80004005");

        // 挂件顶栏最宽 110 像素、14 号字，放得下七个字；说明写清为什么没录上，并提到要点的按钮。
        foreach(var reason in Enum.GetValues<RecordingStartReason>())
        {
            var problem=RecordingStartProblem.Describe(reason,"0x80004005");
            Expect(problem.Reason==reason,$"{reason} described as {problem.Reason}");
            Expect(problem.Short.Length is >0 and <=7,$"{reason}: header text does not fit: {problem.Short}");
            Expect(problem.Detail.Contains("录音没开始"),$"{reason}: detail does not say the recording did not start");
            Expect(problem.Settings?.StartsWith("ms-settings:",StringComparison.Ordinal)==true && !string.IsNullOrWhiteSpace(problem.SettingsLabel),
                $"{reason}: no Windows settings page to open");
            Expect(problem.Detail.Contains("「"+problem.SettingsLabel+"」"),$"{reason}: detail does not mention its button {problem.SettingsLabel}");
        }
        foreach(var error in new Exception[]{new(),new UnauthorizedAccessException(),new COMException("x",unchecked((int)0xC00DABE0))})
            Expect(Regex.IsMatch(RecordingStartProblem.From(error,true).Code,"^0x[0-9A-F]{8}$"),"Error code format");
        Console.WriteLine("Recording start problems: privacy, no microphone, busy, media components, storage and unknown verified.");
    }
}
