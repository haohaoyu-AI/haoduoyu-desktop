using System.IO;

namespace Haoduoyu.OriginalUi.Recorder;

internal enum RecordingStartReason { MicrophonePrivacy, NoMicrophone, MicrophoneBusy, MediaComponents, Storage, Unknown }

/// <summary>录音没开始，而且已经知道是哪一类原因（比如录音文件没能建在本机）。InnerException 是 Windows 原本报的错。</summary>
internal sealed class RecordingStartException(RecordingStartReason reason,Exception inner) : Exception(inner.Message,inner)
{
    internal RecordingStartReason Reason { get; }=reason;
}

/// <summary>
/// 录音没开始的原因。挂件顶栏只放得下七个字，所以分成一句短的（Short）和写全原因、下一步的说明（Detail）。
/// Settings 是说明窗口上按钮要打开的 Windows 设置页，Code 是 Windows 原本报的错误码，排查时对照。
/// </summary>
internal sealed record RecordingStartProblem(RecordingStartReason Reason,string Short,string Detail,string? Settings,string? SettingsLabel,string Code)
{
    internal const int AccessDenied=unchecked((int)0x80070005);
    internal const int DiskFull=unchecked((int)0x80070070), HandleDiskFull=unchecked((int)0x80070027);
    // 没有能用的录音设备：没有采集设备、找不到设备、设备被拔掉或停用、建不了音频端点、Windows 音频服务没开。
    internal const int NoCaptureDevices=unchecked((int)0xC00DABE0), NotFound=unchecked((int)0xC00D36D5), ElementNotFound=unchecked((int)0x80070490),
        DeviceInvalidated=unchecked((int)0x88890004), EndpointCreateFailed=unchecked((int)0x8889000F), AudioServiceStopped=unchecked((int)0x88890010);
    // 麦克风被别的程序独占，或者硬件开不了流。
    internal const int DeviceInUse=unchecked((int)0x8889000A), HardwareBusy=unchecked((int)0xC00D3704);
    // 缺 Windows 媒体组件（N 版没装媒体功能包）：类没注册、模块找不到、找不到编码器。
    internal const int ClassNotRegistered=unchecked((int)0x80040154), ModuleNotFound=unchecked((int)0x8007007E), CodecNotFound=unchecked((int)0xC00D5212);

    /// <summary>
    /// opening：出错时是不是已经在打开麦克风。在那之前只是在本机建这一条的文件夹和记录，读写出错算存不进本机。
    /// </summary>
    internal static RecordingStartProblem From(Exception error,bool opening)
    {
        var reason=error switch{
            RecordingStartException known=>known.Reason,
            IOException or UnauthorizedAccessException when !opening=>RecordingStartReason.Storage,
            _=>Classify(error),
        };
        // 错误码取最里层：外面包的多半是通用异常，最里层才是 Windows 原本报的。
        return Describe(reason,$"0x{error.GetBaseException().HResult:X8}");
    }

    /// <summary>打开麦克风时 Windows 报的错归到哪一类。</summary>
    internal static RecordingStartReason Classify(Exception error)
    {
        var root=error.GetBaseException();
        bool Any(params int[] codes)=>codes.Contains(error.HResult) || codes.Contains(root.HResult);
        if(error is UnauthorizedAccessException || root is UnauthorizedAccessException || Any(AccessDenied))return RecordingStartReason.MicrophonePrivacy;
        if(Any(DiskFull,HandleDiskFull))return RecordingStartReason.Storage;
        if(Any(NoCaptureDevices,NotFound,ElementNotFound,DeviceInvalidated,EndpointCreateFailed,AudioServiceStopped))return RecordingStartReason.NoMicrophone;
        if(Any(DeviceInUse,HardwareBusy))return RecordingStartReason.MicrophoneBusy;
        if(root is TypeLoadException or DllNotFoundException || Any(ClassNotRegistered,ModuleNotFound,CodecNotFound))return RecordingStartReason.MediaComponents;
        return RecordingStartReason.Unknown;
    }

    internal static RecordingStartProblem Describe(RecordingStartReason reason,string code)=>reason switch
    {
        RecordingStartReason.MicrophonePrivacy=>new(reason,"没有麦克风权限",
            "Windows 没让桌面应用用麦克风，所以录音没开始。请点「打开麦克风设置」，把「麦克风访问权限」和下面的「让桌面应用访问你的麦克风」都打开，再点一次录音。两个都开着还不行，看看安全软件有没有拦住麦克风。",
            "ms-settings:privacy-microphone","打开麦克风设置",code),
        RecordingStartReason.NoMicrophone=>new(reason,"没找到麦克风",
            "这台电脑上没找到能用的麦克风，所以录音没开始。台式机要插上麦克风或带麦克风的耳机；插好后点「打开声音设置」，在「输入」里选中它，对着说话看音量条会不会动，再点一次录音。麦克风插着、音量条也会动的话，再看看隐私设置里「让桌面应用访问你的麦克风」开没开。",
            "ms-settings:sound","打开声音设置",code),
        RecordingStartReason.MicrophoneBusy=>new(reason,"麦克风被占用",
            "麦克风正被别的程序独占，所以录音没开始。请先关掉正在用麦克风的会议、录屏或游戏软件，再点一次录音。点「看看谁在用麦克风」能看到最近用过麦克风的程序。",
            "ms-settings:privacy-microphone","看看谁在用麦克风",code),
        RecordingStartReason.MediaComponents=>new(reason,"缺少媒体组件",
            "这台电脑缺少 Windows 自带的录音和编码组件，所以录音没开始。装的如果是 Windows「N」版，请点「打开可选功能」，添加「媒体功能包」，装好后重启电脑再录。",
            "ms-settings:optionalfeatures","打开可选功能",code),
        RecordingStartReason.Storage=>new(reason,"录音存不进本机",
            "录音文件没能存进这台电脑，所以录音没开始。请点「打开存储设置」看看 C 盘还有没有空间；装了安全软件的话，允许「好多鱼工作台」写入它自己的文件夹，再点一次录音。",
            "ms-settings:storagesense","打开存储设置",code),
        _=>new(RecordingStartReason.Unknown,"录音没开始",
            "录音没开始，Windows 没说清楚原因。请先确认麦克风插好：点「打开声音设置」，在「输入」里对着说话看音量条会不会动，再点一次录音。还不行的话，把这个窗口截图发出来，错误码能看出卡在哪一步。",
            "ms-settings:sound","打开声音设置",code),
    };
}
