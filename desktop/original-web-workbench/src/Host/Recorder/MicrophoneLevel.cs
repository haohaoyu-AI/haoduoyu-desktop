#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Runtime.InteropServices;

namespace Haoduoyu.OriginalUi.Recorder;

/// <summary>
/// 录音时的输入音量。只读 Windows 默认录音设备自带的峰值表（IAudioMeterInformation），
/// 不另开麦克风，也不碰正在写的录音文件。读不到就没有音量条，录音照常。
/// </summary>
internal sealed class MicrophoneLevel : IDisposable
{
    private readonly CancellationTokenSource stop=new();
    private double latest=-1;
    internal double? Value
    {
        get{
            double value=Volatile.Read(ref latest);
            return value<0?null:value;
        }
    }
    // 在后台线程读：Windows 音频服务卡住时，界面和录音都不受影响。
    internal void Start()=>_=Task.Run(Poll);
    public void Dispose()=>stop.Cancel();

    private async Task Poll()
    {
        var held=new List<object>();
        try{
            var created=new MMDeviceEnumerator();
            held.Add(created);
            Marshal.ThrowExceptionForHR(((IMMDeviceEnumerator)created).GetDefaultAudioEndpoint(1,0,out var device)); // eCapture, eConsole
            held.Add(device);
            var iid=typeof(IAudioMeterInformation).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid,23,IntPtr.Zero,out var activated)); // CLSCTX_ALL
            held.Add(activated);
            var meter=(IAudioMeterInformation)activated;
            while(!stop.IsCancellationRequested){
                if(meter.GetPeakValue(out float peak)!=0)break;
                Volatile.Write(ref latest,Math.Clamp((double)peak,0,1));
                await Task.Delay(100,stop.Token);
            }
        }
        catch(Exception){/* 没有音量条，录音不受影响。 */}
        finally{
            Volatile.Write(ref latest,-1);
            foreach(var item in held)Marshal.ReleaseComObject(item);
        }
    }

    [ComImport,Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }

    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow,int stateMask,out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow,int role,out IMMDevice device);
    }

    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid,int context,IntPtr parameters,[MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport,Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }
}
#endif
