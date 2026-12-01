using System;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

// Only used by the isolated Actions runner. Enumerate native modes before asking Windows
// for a temporary change. Never persist display settings in the runner's registry.
internal static class RunnerDisplay
{
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct DeviceMode {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Device;
        public ushort Spec, Driver, Size, Extra;
        public uint Fields;
        public int PositionX, PositionY;
        public uint Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Form;
        public ushort LogPixels;
        public uint BitsPerPel, Width, Height, DisplayFlags, Frequency, IcmMethod, IcmIntent,
                    MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string device, int index, ref DeviceMode mode);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string device, ref DeviceMode mode, IntPtr hwnd, uint flags, IntPtr args);
    private static DeviceMode NewMode() => new() { Size=(ushort)Marshal.SizeOf<DeviceMode>() };

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll",SetLastError=true)]
    private static extern bool SystemParametersInfo(uint action,uint parameter,ref Rect value,uint update);

    internal static Action ConstrainWorkArea(int width,int height) {
        var previous=new Rect();
        if (!SystemParametersInfo(0x30,0,ref previous,0)) throw new System.ComponentModel.Win32Exception();
        var area=new Rect { Left=previous.Left,Top=previous.Top,Right=previous.Left+width,Bottom=previous.Top+height };
        if(area.Right>previous.Right || area.Bottom>previous.Bottom) throw new InvalidOperationException("Requested work area exceeds display");
        Set(area);
        return ()=>Set(previous);
        static void Set(Rect area) {
            if (!SystemParametersInfo(0x2f,0,ref area,2)) throw new System.ComponentModel.Win32Exception();
        }
    }

    internal static async Task SetScale(int percent) {
        var exe = Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!, "dpi-tool", "SetDpi.exe");
        var options = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true };
        options.ArgumentList.Add(percent.ToString(CultureInfo.InvariantCulture));
        using var process = Process.Start(options) ?? throw new InvalidOperationException("Unable to request Windows display scale");
        var result = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        if (process.ExitCode != 0) throw new InvalidOperationException(result);
        Console.WriteLine($"Windows display scale {percent}%: {result.Trim()}");
    }

    internal static Action? TrySize(string device, int width, int height) {
        var original = NewMode();
        if (!EnumDisplaySettings(device,-1,ref original)) return null;
        if (original.Width == width && original.Height == height) return () => {};
        for (int i=0; ;i++) {
            var mode = NewMode();
            if (!EnumDisplaySettings(device,i,ref mode)) return null;
            if (mode.Width != width || mode.Height != height || mode.BitsPerPel != original.BitsPerPel) continue;
            if (ChangeDisplaySettingsEx(device,ref mode,IntPtr.Zero,0,IntPtr.Zero) != 0) continue;
            return () => {
                if (ChangeDisplaySettingsEx(device,ref original,IntPtr.Zero,0,IntPtr.Zero) != 0)
                    throw new InvalidOperationException("Could not restore the runner display mode.");
            };
        }
    }
}
