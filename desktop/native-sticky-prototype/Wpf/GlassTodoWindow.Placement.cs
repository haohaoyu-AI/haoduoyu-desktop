using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Haoduoyu.NativeSticky;

public enum WidgetCorner { Free, TopLeft, TopRight, BottomLeft, BottomRight }

public sealed partial class GlassTodoWindow
{
    public WidgetCorner Corner { get; private set; }
    public string? MonitorName { get; private set; }
    public bool DesktopLayerWanted {get;private set;}
    private System.Windows.Threading.DispatcherTimer? shellRetry;
    public void RestoreDesktopLayer()
    {
        if(SetDesktopLayer(true)) return;
        DesktopLayerWanted=true;
        shellRetry ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(2),
            System.Windows.Threading.DispatcherPriority.Background, (_,_)=>{
                if(!DesktopLayerWanted || SetDesktopLayer(true))shellRetry?.Stop();
            },Dispatcher);
        shellRetry.Start();
    }

    public bool DesktopLayer => desktopParent != 0;
    private nint desktopParent, originalStyle, foregroundHook;
    private WinEventCallback? foregroundChanged;
    private delegate void WinEventCallback(nint hook,uint ev,nint hwnd,int obj,int child,uint thread,uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first,uint last,nint module,WinEventCallback callback,uint process,uint thread,uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    private void WatchDesktopForeground()
    {
        if(foregroundHook!=0){UnhookWinEvent(foregroundHook);foregroundHook=0;}
        if(!DesktopLayer)return;
        foregroundChanged=(_,_,_,_,_,_,_)=>Dispatcher.InvokeAsync(()=>{
            if(DesktopLayer && source!=null)
                SetWindowPos(source.Handle,0,0,0,0,0,SwpNoSize|0x0002|SwpNoActivate);
        });
        foregroundHook=SetWinEventHook(3,3,0,foregroundChanged,0,0,0);
    }
    private bool movedByUser;
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct MonitorDetails
    {
        public int Size; public Rect32 Bounds, Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Device;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct DisplayDevice {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Description;
        public uint State;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Key;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string device,uint index,ref DisplayDevice display,uint flags);
    private static string MonitorIdentity(string device)
    {
        var display=new DisplayDevice { Size=Marshal.SizeOf<DisplayDevice>() };
        // EDD_GET_DEVICE_INTERFACE_NAME distinguishes monitors when Windows reassigns DISPLAY1/2.
        return EnumDisplayDevices(device,0,ref display,1) && !string.IsNullOrEmpty(display.Id) ? display.Id : device;
    }
    private delegate bool MonitorCallback(nint monitor,nint dc,nint rect,nint data);
    private delegate bool WindowCallback(nint hwnd,nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc,nint clip,MonitorCallback callback,nint data);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")] private static extern bool Details(nint monitor,ref MonitorDetails info);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback,nint data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern nint FindWindowEx(nint parent,nint after,string name,string? title);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(nint window,System.Text.StringBuilder name,int length);
    [DllImport("user32.dll",SetLastError=true)] private static extern nint SetParent(nint child,nint parent);
    [DllImport("user32.dll")] private static extern nint GetParent(nint hwnd);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X,Y; }
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint hwnd,ref NativePoint point);
    private static MonitorDetails ReadMonitor(nint monitor)
    {
        var info=new MonitorDetails { Size=Marshal.SizeOf<MonitorDetails>(), Device="" };
        Details(monitor,ref info);
        return info;
    }
    public bool AutoSnapped {get;private set;}
    public bool CornerLocked => Corner!=WidgetCorner.Free && !AutoSnapped;
    public void ChooseCorner(WidgetCorner corner,string? monitor=null) => PlaceCorner(corner,monitor,false);
    public void PlaceCorner(WidgetCorner corner,string? monitor,bool autoSnapped)
    {
        if(!Enum.IsDefined(corner) || source==null || !GetWindowRect(source.Handle,out var rect))return;
        Corner=corner;
        AutoSnapped=corner!=WidgetCorner.Free && autoSnapped;
        MonitorName=corner==WidgetCorner.Free ? null : monitor ?? MonitorIdentity(ReadMonitor(MonitorFromRect(ref rect,2)).Device);
        AlignCorner();
        PlacementChanged?.Invoke(this,EventArgs.Empty);
    }
    public void DisplayLayoutChanged()
    {
        if(Corner==WidgetCorner.Free)EnsureOnScreen(); else AlignCorner();
        if(DesktopLayer)ApplyBackdrop();
    }
    private void AlignCorner()
    {
        if(Corner==WidgetCorner.Free || source==null || !GetWindowRect(source.Handle,out var rect))return;
        MonitorDetails primary=default, selected=default;
        EnumDisplayMonitors(0,0,(monitor,_,_,_)=>{
            var info=ReadMonitor(monitor);
            if(info.Device==MonitorName || MonitorIdentity(info.Device)==MonitorName)selected=info;
            if((info.Flags&1)!=0)primary=info;
            return true;
        },0);
        var work=selected.Size!=0 ? selected.Work : primary.Work;
        if(work.Right<=work.Left)return;
        var gap=(int)Math.Round(12*Scale());
        var left=Corner is WidgetCorner.TopLeft or WidgetCorner.BottomLeft;
        var top=Corner is WidgetCorner.TopLeft or WidgetCorner.TopRight;
        MoveScreen(source.Handle,left?work.Left+gap:work.Right-gap-(rect.Right-rect.Left),
            top?work.Top+gap:work.Bottom-gap-(rect.Bottom-rect.Top),0,0,SwpNoSize|SwpNoActivate|SwpNoZOrder);
    }
    private void SnapAfterDrag()
    {
        if(CornerLocked || source==null || !GetWindowRect(source.Handle,out var rect))return;
        var work=ReadMonitor(MonitorFromRect(ref rect,2)).Work;
        var range=32*Scale();
        bool left=Math.Abs(rect.Left-work.Left)<=range,right=Math.Abs(rect.Right-work.Right)<=range;
        bool top=Math.Abs(rect.Top-work.Top)<=range,bottom=Math.Abs(rect.Bottom-work.Bottom)<=range;
        if((left||right)&&(top||bottom))
            PlaceCorner(top?(left?WidgetCorner.TopLeft:WidgetCorner.TopRight):(left?WidgetCorner.BottomLeft:WidgetCorner.BottomRight),null,true);
        else if(AutoSnapped)ChooseCorner(WidgetCorner.Free);
    }
    private void MoveScreen(nint hwnd,int x,int y,int width,int height,uint flags)
    {
        var point=new NativePoint{X=x,Y=y};
        if(DesktopLayer)ScreenToClient(desktopParent,ref point);
        SetWindowPos(hwnd,0,point.X,point.Y,width,height,flags);
    }
    public bool SetDesktopLayer(bool enabled)
    {
        if(!enabled){DesktopLayerWanted=false;shellRetry?.Stop();}
        if(enabled==DesktopLayer)return true;
        var hwnd=new WindowInteropHelper(this).Handle;
        if(hwnd==0 || !GetWindowRect(hwnd,out var rect))return false;
        nint parent=0;
        if(enabled){
            EnumWindows((candidate,_)=>{
                var name=new System.Text.StringBuilder(64);
                GetClassName(candidate,name,name.Capacity);
                if(name.ToString() is not ("WorkerW" or "Progman"))return true;
                parent=FindWindowEx(candidate,0,"SHELLDLL_DefView",null);
                return parent==0;
            },0);
            if(parent==0)return false;
            originalStyle=GetWindowLongPtr(hwnd,GwlStyle);
            SetWindowLongPtr(hwnd,GwlStyle,(originalStyle & ~unchecked((nint)0x80000000L)) | 0x40000000);
        }
        // SetParent(NULL) assigns the desktop window while WS_CHILD is still set.
        // GetParent may return that HWND until the top-level style is restored.
        Marshal.SetLastPInvokeError(0);
        var previous=SetParent(hwnd,parent);
        if(previous==0 && Marshal.GetLastPInvokeError()!=0 || enabled && GetParent(hwnd)!=parent){
            if(enabled)SetWindowLongPtr(hwnd,GwlStyle,originalStyle);
            return false;
        }
        desktopParent=parent;
        DesktopLayerWanted=enabled;
        WatchDesktopForeground();
        if(enabled)Topmost=false;
        else SetWindowLongPtr(hwnd,GwlStyle,originalStyle);
        MoveScreen(hwnd,rect.Left,rect.Top,0,0,SwpNoSize|SwpNoActivate|0x20);
        ApplyBackdrop();
        AlignCorner();
        PlacementChanged?.Invoke(this,EventArgs.Empty);
        return true;
    }
}
