#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage;

namespace Haoduoyu.OriginalUi.Recorder;

internal interface IRecordingCapture : IDisposable
{
    Task Start(string directory);
    Task Stop();
}

internal sealed class MicrophoneCapture(Action interrupted) : IRecordingCapture
{
    private readonly MediaCapture capture=new();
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
        await capture.StartRecordToStorageFileAsync(profile,file);
    }
    /// <summary>查不出来时按有麦克风算，交给 Windows 原本的错误码去分类。</summary>
    private static async Task<bool> AnyMicrophone(){
        try{return (await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture)).Any(device=>device.IsEnabled);}
        catch(Exception){return true;}
    }
    private void Failed(MediaCapture sender,MediaCaptureFailedEventArgs args)=>interrupted();
    public async Task Stop()=>await capture.StopRecordAsync();
    public void Dispose(){capture.Failed-=Failed;capture.Dispose();}
}
#endif
