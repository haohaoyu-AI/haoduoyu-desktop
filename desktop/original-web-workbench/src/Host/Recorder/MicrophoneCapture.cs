#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;
using Windows.Storage;

namespace Haoduoyu.OriginalUi.Recorder;

internal interface IRecordingCapture : IDisposable
{
    Task Start(string directory);
    Task Stop();
    /// <summary>暂停和继续都写同一个文件，暂停的这段不写进去。</summary>
    Task Pause();
    Task Resume();
    /// <summary>此刻的输入音量峰值（0 到 1）。读不到时为 null，只是不显示音量条。</summary>
    double? Level { get; }
}

internal sealed class MicrophoneCapture(Action interrupted) : IRecordingCapture
{
    private readonly MediaCapture capture=new();
    private readonly MicrophoneLevel level=new();
    public async Task Start(string directory){
        try{await capture.InitializeAsync(new MediaCaptureInitializationSettings{StreamingCaptureMode=StreamingCaptureMode.Audio});}
        catch(Exception error) when(RecordingStartProblem.Classify(error)!=RecordingStartReason.MicrophonePrivacy){
            // Windows 先查麦克风隐私开关：有一个关着就报「拒绝访问」，不管有没有麦克风，按权限说。
            // 其他打不开的情况再查录音设备：一个能用的都没有，就说没找到麦克风。
            if(!await AnyMicrophone())throw new RecordingStartException(RecordingStartReason.NoMicrophone,error);
            throw;
        }
        StorageFile file;
        try{
            var folder=await StorageFolder.GetFolderFromPathAsync(directory);
            file=await folder.CreateFileAsync(RecordingFiles.Audio,CreationCollisionOption.FailIfExists);
        }
        catch(Exception error){throw new RecordingStartException(RecordingStartReason.Storage,error);}
        var profile=MediaEncodingProfile.CreateMp3(AudioEncodingQuality.Medium);
        profile.Audio.ChannelCount=1;profile.Audio.SampleRate=44100;profile.Audio.Bitrate=64000;
        capture.Failed+=Failed;
        capture.RecordLimitationExceeded+=LimitReached;
        await capture.StartRecordToStorageFileAsync(profile,file);
        level.Start();
    }
    /// <summary>查不出来时按有麦克风算，交给 Windows 原本的错误码去分类。</summary>
    private static async Task<bool> AnyMicrophone(){
        try{return (await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture)).Any(device=>device.IsEnabled);}
        catch(Exception){return true;}
    }
    private void Failed(MediaCapture sender,MediaCaptureFailedEventArgs args)=>interrupted();
    // Windows 一次录制最多三小时，暂停很久也可能碰到。到了要自己收尾，不然后面的声音写不进文件。
    private void LimitReached(MediaCapture sender)=>interrupted();
    public async Task Stop()=>await capture.StopRecordAsync();
    // 暂停时仍占着麦克风，继续录不会因为别的程序抢走设备而失败。
    public async Task Pause()=>await capture.PauseRecordAsync(MediaCapturePauseBehavior.RetainHardwareResources);
    public async Task Resume()=>await capture.ResumeRecordAsync();
    public double? Level=>level.Value;
    public void Dispose(){
        level.Dispose();
        capture.Failed-=Failed;capture.RecordLimitationExceeded-=LimitReached;capture.Dispose();
    }
}
#endif
