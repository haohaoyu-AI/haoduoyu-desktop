#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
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
        await capture.InitializeAsync(new MediaCaptureInitializationSettings{StreamingCaptureMode=StreamingCaptureMode.Audio});
        var folder=await StorageFolder.GetFolderFromPathAsync(directory);
        var file=await folder.CreateFileAsync(RecordingFiles.Audio,CreationCollisionOption.FailIfExists);
        var profile=MediaEncodingProfile.CreateMp3(AudioEncodingQuality.Medium);
        profile.Audio.ChannelCount=1;profile.Audio.SampleRate=44100;profile.Audio.Bitrate=64000;
        capture.Failed+=Failed;
        await capture.StartRecordToStorageFileAsync(profile,file);
    }
    private void Failed(MediaCapture sender,MediaCaptureFailedEventArgs args)=>interrupted();
    public async Task Stop()=>await capture.StopRecordAsync();
    public void Dispose(){capture.Failed-=Failed;capture.Dispose();}
}
#endif
