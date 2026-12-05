using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Haoduoyu.NativeSticky;

public enum WidgetAppearance { System, Light, Dark }
public sealed partial class GlassTodoWindow : Window
{
    private readonly StickyViewModel model;
    private readonly GlassTodoView view;
    private HwndSource? source;
    private bool closeAfterWrite;
    private readonly DispatcherTimer wallpaperTimer=new(){Interval=TimeSpan.FromSeconds(15)};
    private DesktopWallpaper? wallpaper;
    private bool readingWallpaper, refreshWallpaperAgain, wallpaperEnabled;

    /// <summary>The expanded size while the widget is folded into its capsule, in device-independent pixels.</summary>
    private Size expandedSize;
    private const double ExpandedMinWidth = 300, ExpandedMinHeight = 300, ExpandedMaxWidth = 560, ExpandedMaxHeight = 720, HeaderHeight = 44;
    public event EventHandler<NativeTodo?>? OpenRequested;
    public event EventHandler? AppearanceChanged;
    /// <summary>A move, resize or pin change finished; the host saves placement right away.</summary>
    public event EventHandler? PlacementChanged;
    public WidgetAppearance Appearance {get; private set;}
    public void SetAppearance(WidgetAppearance appearance)
    {
        if (!Enum.IsDefined(appearance) || appearance==Appearance) return;
        Appearance=appearance; ApplyBackdrop();
        if (IsVisible && !SystemParameters.HighContrast && SystemParameters.ClientAreaAnimation)
            view.BeginAnimation(OpacityProperty,new System.Windows.Media.Animation.DoubleAnimation(.68,1,TimeSpan.FromMilliseconds(160)));
        AppearanceChanged?.Invoke(this,EventArgs.Empty);
    }
    public bool AcrylicRequestAccepted { get; private set; }
    /// <summary>Folded into the small capsule ("12/2 · 3"); the same window, so it stays open for the host.</summary>
    public bool Collapsed { get; private set; }
    public StickyViewModel Model => model;
    /// <summary>The host reports the website connection; the widget shows a small cloud with the detail on hover.</summary>
    public void SetOffline(bool offline, string? detail = null) => model.SetOffline(offline, detail);
    public bool AllowAcrylic { get; init; } = true;

    public GlassTodoWindow(StickyViewModel model)
    {
        this.model = model;
        Title = "好多鱼 · 桌面挂件";
        // A widget is never a full-screen window: no maximize, and a width cap that also bounds snapping.
        Width = 336; Height = 448; MinWidth = ExpandedMinWidth; MinHeight = ExpandedMinHeight; MaxWidth = ExpandedMaxWidth; MaxHeight = ExpandedMaxHeight;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize;
        WindowState = WindowState.Normal; ShowInTaskbar = true; Topmost = false;
        AllowsTransparency = false;
        Background = Solid();
        WindowChrome.SetWindowChrome(this, Chrome(collapsed: false));
        view = new GlassTodoView(model);
        view.OpenRequested += (_, row) => OpenRequested?.Invoke(this, row);
        view.CloseRequested += (_, _) => Close();
        view.CollapseRequested += (_, _) => SetCollapsed(true);
        view.ExpandRequested += (_, _) => SetCollapsed(false);
        view.CapsulePressed += (_, _) => CapsulePressed();
        void ModelChanged(object? sender,PropertyChangedEventArgs e) {
            if (Collapsed && e.PropertyName is nameof(StickyViewModel.CapsuleLabel) or null)
                Dispatcher.InvokeAsync(FitCapsule, DispatcherPriority.Loaded);
        }
        model.PropertyChanged += ModelChanged;
        Content = view;
        wallpaperTimer.Tick+=(_,_)=>RefreshWallpaper();
        LocationChanged+=(_,_)=>CropWallpaper();
        SizeChanged+=(_,_)=>CropWallpaper();
        SourceInitialized += (_, _) =>
        {
            source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            if (source is not null)
            {
                // WindowStyle.None + CanResize keeps WS_MAXIMIZEBOX, which lets a caption double-click,
                // Win+Up or a drag to the top edge maximize the widget. Remove it.
                var style = GetWindowLongPtr(source.Handle, GwlStyle);
                SetWindowLongPtr(source.Handle, GwlStyle, style & ~WsMaximizeBox);
            }
            if(source is not null)WTSRegisterSessionNotification(source.Handle,0);
            source?.AddHook(WindowMessage);
            SystemParameters.StaticPropertyChanged += SystemSettingsChanged;
            ApplyBackdrop();
        };
        Closing += async (_, e) => {
            if(view.UnsavedQuickNote){
                e.Cancel=true;view.Feedback("草稿尚未落盘，请先复制原文或按回车保存。");return;
            }
            if(view.UnsavedRemark){
                e.Cancel=true;
                if(closeAfterWrite)return;
                closeAfterWrite=true;
                try{
                    if(await view.CommitRemark() && !view.UnsavedRemark)_=Dispatcher.InvokeAsync(Close);
                }finally {closeAfterWrite=false;}
                return;
            }
            if (model.TryClose()) return;
            e.Cancel=true;
            if (model.Writing) {
                // Close as soon as the pending local receipt lands instead of ignoring the click.
                if (closeAfterWrite) return;
                closeAfterWrite = true;
                try { for (var waited = 0; model.Writing && waited < 200; waited++) await Task.Delay(25); }
                finally { closeAfterWrite = false; }
                if (!model.Writing && IsLoaded) Close();
                return;
            }
            var question=model.HasDraft ? "输入框还有内容。放弃这次输入并关闭挂件？" : "上次保存的结果需要在主窗口核对。关闭挂件？";
            if (MessageBox.Show(this,question,"桌面挂件",MessageBoxButton.YesNo,MessageBoxImage.Question,
                MessageBoxResult.No)==MessageBoxResult.Yes) e.Cancel=false;
        };
        StateChanged += (_, _) => { if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal; };
        Closed += (_, _) =>
        {
            if(foregroundHook!=0)UnhookWinEvent(foregroundHook);
            shellRetry?.Stop();
            wallpaperEnabled=false;
            wallpaperTimer.Stop();
            wallpaper=null;
            model.PropertyChanged -= ModelChanged;
            SystemParameters.StaticPropertyChanged -= SystemSettingsChanged;
            if(source is not null)WTSUnRegisterSessionNotification(source.Handle);
            source?.RemoveHook(WindowMessage);
            source = null;
        };
    }

    public bool CloseWasRequested {get;private set;}
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        CloseWasRequested=!e.Cancel;
    }

    private static WindowChrome Chrome(bool collapsed) => new() {
        // The capsule moves by DragMove so that a plain click can expand it; it has no resize border.
        CaptionHeight = collapsed ? 0 : HeaderHeight, ResizeBorderThickness = new Thickness(collapsed ? 0 : 6),
        GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false
    };

    /// <summary>Folds the widget into its capsule or opens it again, keeping the top-right corner where it is
    /// (that is where "—" was clicked) and the whole window on the screen.</summary>
    public void SetCollapsed(bool collapse)
    {
        if (collapse == Collapsed) return;
        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (!GetWindowRect(handle, out var before)) return;
        var scale = Scale();
        Size target;
        if (collapse)
        {
            expandedSize = new Size((before.Right - before.Left) / scale, (before.Bottom - before.Top) / scale);
            Collapsed = true; view.SetCollapsed(true);
            WindowChrome.SetWindowChrome(this, Chrome(collapsed: true));
            MinWidth = 0; MinHeight = 0;
            target = view.CapsuleSize();
        }
        else
        {
            Collapsed = false; view.SetCollapsed(false);
            WindowChrome.SetWindowChrome(this, Chrome(collapsed: false));
            MaxWidth = ExpandedMaxWidth; MaxHeight = ExpandedMaxHeight;
            target = expandedSize.Width > 0 ? expandedSize : new Size(336, 448);
        }
        ApplyBackdrop();
        MoveKeepingTopRight(handle, before, target, scale);
        if (collapse) { MaxWidth = target.Width; MaxHeight = target.Height; }
        else { MinWidth = ExpandedMinWidth; MinHeight = ExpandedMinHeight; }
        PlacementChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The size to restore, in device pixels at the current scale, while folded (for the saved placement).</summary>
    public (int Width, int Height) ExpandedPixels
    {
        get { var scale = Scale(); return ((int)Math.Round(expandedSize.Width * scale), (int)Math.Round(expandedSize.Height * scale)); }
    }

    /// <summary>A press on the capsule: dragging moves it, a click without movement opens the widget.</summary>
    private void CapsulePressed()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || !GetWindowRect(handle, out var before)) return;
        try { if (!CornerLocked && Mouse.LeftButton == MouseButtonState.Pressed) DragMove(); }
        catch (InvalidOperationException) { /* The button was already released: a click. */ }
        if (!GetWindowRect(handle, out var after)) return;
        if (Math.Abs(after.Left - before.Left) + Math.Abs(after.Top - before.Top) <= 3) SetCollapsed(false);
        else PlacementChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The capsule grows or shrinks with its text ("12/2 · 9" to "12/2 · 10"); the right edge stays put.</summary>
    internal void FitCapsule()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (!Collapsed || handle == 0 || !GetWindowRect(handle, out var before)) return;
        var scale = Scale();
        var target = view.CapsuleSize();
        if (Math.Abs((before.Right - before.Left) / scale - target.Width) < .5) return;
        MinWidth = 0; MaxWidth = double.PositiveInfinity;
        MoveKeepingTopRight(handle, before, target, scale);
        MinWidth = 0; MaxWidth = target.Width;
    }

    /// <summary>Keeps the window on a monitor after a display change or a restored placement.</summary>
    public void EnsureOnScreen()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || !GetWindowRect(handle, out var rect)) return;
        var visible = Clamp(rect);
        if (visible.Left != rect.Left || visible.Top != rect.Top)
            MoveScreen(handle, visible.Left, visible.Top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    private void MoveKeepingTopRight(nint handle, Rect32 anchor, Size size, double scale)
    {
        var width = (int)Math.Round(size.Width * scale);
        var height = (int)Math.Round(size.Height * scale);
        var rect = Clamp(new Rect32 { Left = anchor.Right - width, Top = anchor.Top, Right = anchor.Right, Bottom = anchor.Top + height });
        MoveScreen(handle, rect.Left, rect.Top, width, height, SwpNoZOrder | SwpNoActivate);
        AlignCorner();
    }

    /// <summary>Moves a rectangle fully into the work area of the monitor it mostly lies on.</summary>
    internal static Rect32 Clamp(Rect32 rect)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var monitor = MonitorFromRect(ref rect, 2); // MONITOR_DEFAULTTONEAREST
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info)) return rect;
        var width = rect.Right - rect.Left; var height = rect.Bottom - rect.Top;
        var left = Math.Max(info.Work.Left, Math.Min(rect.Left, info.Work.Right - width));
        var top = Math.Max(info.Work.Top, Math.Min(rect.Top, info.Work.Bottom - height));
        return new Rect32 { Left = left, Top = top, Right = left + width, Bottom = top + height };
    }

    private double Scale() => source?.CompositionTarget?.TransformToDevice.M11 ?? VisualTreeHelper.GetDpi(this).DpiScaleX;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != TopmostProperty) return;
        view?.SyncPin(Topmost);
        PlacementChanged?.Invoke(this, EventArgs.Empty);
    }
    private void SystemSettingsChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.InvokeAsync(() => {ApplyBackdrop(); AlignCorner();});
    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // WM_SETTINGCHANGE, WM_THEMECHANGED, WM_DWMCOMPOSITIONCHANGED. No settings are changed.
        if (message is 0x001A or 0x031A or 0x031E or 0x02B1) Dispatcher.InvokeAsync(ApplyBackdrop);
        if(message==0x0216)movedByUser=true; // WM_MOVING
        if(message==0x0112 && ((long)wParam & 0xFFF0)==0xF010 && CornerLocked)handled=true;
        if(message is 0x007E or 0x02E0 or 0x001A)Dispatcher.InvokeAsync(AlignCorner);
        if(message==0x0232) {
            if(movedByUser)SnapAfterDrag();
            movedByUser=false;
            AlignCorner();
            PlacementChanged?.Invoke(this,EventArgs.Empty);
        } // WM_EXITSIZEMOVE
        // WM_SYSCOMMAND SC_MAXIMIZE, and WM_NCLBUTTONDBLCLK on the caption (HTCAPTION): stay a widget.
        // Also a double-click on the top or bottom border (HTTOP, HTBOTTOM), which would stretch it to full height.
        if (message == 0x0112 && ((long)wParam & 0xFFF0) == 0xF030 || message == 0x00A3 && (long)wParam is 2 or 12 or 15)
            handled = true;
        return 0;
    }
    private void ApplyBackdrop()
    {
        var highContrast = SystemParameters.HighContrast;
        var dark = Appearance==WidgetAppearance.Dark || Appearance==WidgetAppearance.System && Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        var transparency=Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) is not 0;
        var enabled = false;
        if (source is not null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            try
            {
                var darkValue=dark && !highContrast ? 1 : 0;
                _=DwmSetWindowAttribute(source.Handle,20,ref darkValue,sizeof(int));
                var composition = DwmIsCompositionEnabled(out var available) >= 0 && available;
                var request = BackdropPolicy.CanRequestAcrylic(true, highContrast, composition, AllowAcrylic && !DesktopLayer && !SystemParameters.IsRemoteSession);
                request &= transparency;
                // Accent acrylic keeps sampling behind an inactive top-level window.
                // Ask for the documented desktop backdrop when accent acrylic is unavailable.
                bool accent = TryAccent(source.Handle, dark, request ? (dark ? (byte)163 : (byte)65) : (byte)0) && request;
                var material = request && !accent ? 3 : 1;
                var backdrop = DwmSetWindowAttribute(source.Handle, 38, ref material, sizeof(int));
                enabled = request && (accent || backdrop>=0);
                var margins = new Margins { Left = enabled ? -1 : 0, Right = enabled ? -1 : 0,
                    Top = enabled ? -1 : 0, Bottom = enabled ? -1 : 0 };
                if (DwmExtendFrameIntoClientArea(source.Handle, ref margins) < 0) enabled = false;
                var corners = 2; // DWMWCP_ROUND; this affects only this explicitly opened window.
                _ = DwmSetWindowAttribute(source.Handle, 33, ref corners, sizeof(int));
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { enabled = false; }
        }
        var frame = new Thickness(enabled ? -1 : 0);
        var chrome = WindowChrome.GetWindowChrome(this);
        if(chrome is not null && chrome.GlassFrameThickness != frame) chrome.GlassFrameThickness=frame;
        AcrylicRequestAccepted = enabled;
        var fallback = highContrast ? SystemColors.WindowColor : dark ? Color.FromRgb(31,37,40) : Solid().Color;
        if (source?.CompositionTarget is { } target) target.BackgroundColor = enabled ? Colors.Transparent : fallback;
        Background = enabled ? Brushes.Transparent : new SolidColorBrush(fallback);
        view.SetSurface(enabled, highContrast, dark);
        wallpaperEnabled=DesktopLayer && AllowAcrylic && transparency && !highContrast;
        if(wallpaperEnabled){
            // Match the chosen material's tint over a locally blurred desktop image.
            view.Resources["SurfaceBrush"]=new SolidColorBrush(dark?Color.FromArgb(176,26,33,36):Color.FromArgb(84,255,251,248));
            CropWallpaper();
            wallpaperTimer.Start();
            RefreshWallpaper();
        } else {
            wallpaperTimer.Stop();
            wallpaper=null;
        }
    }
    private async void RefreshWallpaper()
    {
        if(!wallpaperEnabled)return;
        if(readingWallpaper){refreshWallpaperAgain=true;return;}
        readingWallpaper=true;
        refreshWallpaperAgain=false;
        var prior=wallpaper;
        var scale=Scale();
        DesktopWallpaper? next=null;
        try { next=await Task.Run(()=>DesktopWallpaper.Read(prior,scale)).ConfigureAwait(false); }
        catch(Exception e) when(e is System.IO.IOException or COMException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException){
            // Explorer may be changing displays. Retain the last image and retry on the next tick.
        }
        if(Dispatcher.HasShutdownStarted)return;
        await Dispatcher.InvokeAsync(()=>{
            readingWallpaper=false;
            if(!wallpaperEnabled)return;
            if(next!=null){wallpaper=next;CropWallpaper();}
            if(refreshWallpaperAgain)RefreshWallpaper();
        });
    }

    private void CropWallpaper()
    {
        if(!wallpaperEnabled || wallpaper==null || source==null || !GetWindowRect(source.Handle,out var rect))return;
        if(rect.Right>rect.Left && rect.Bottom>rect.Top)
            Background=wallpaper.Crop(new Rect(rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top));
    }

    [StructLayout(LayoutKind.Sequential)] private struct Accent { public int State, Flags; public uint Abgr; public int Animation; }
    [StructLayout(LayoutKind.Sequential)] private struct CompositionData { public int Attribute; public nint Data; public nuint Size; }
    [DllImport("user32.dll")] private static extern bool SetWindowCompositionAttribute(nint window, ref CompositionData data);
    private static bool TryAccent(nint handle, bool dark, byte tint)
    {
        var accent = new Accent { State = tint == 0 ? 0 : 4, Flags = 2,
            Abgr = (uint)tint << 24 | (dark ? 0x0028201Cu : 0x00F8FBFFu) };
        var size = Marshal.SizeOf<Accent>();
        var buffer = Marshal.AllocHGlobal(size);
        try {
            Marshal.StructureToPtr(accent, buffer, false);
            var data = new CompositionData { Attribute = 19, Data = buffer, Size = (nuint)size };
            return SetWindowCompositionAttribute(handle, ref data);
        } catch(EntryPointNotFoundException) {return false;} finally { Marshal.FreeHGlobal(buffer); }
    }

    private const int GwlStyle = -16;
    private const nint WsMaximizeBox = 0x00010000;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("wtsapi32.dll")] private static extern bool WTSRegisterSessionNotification(IntPtr window,uint flags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(IntPtr window);
    private static SolidColorBrush Solid() => new(Color.FromRgb(244, 241, 236));
    [StructLayout(LayoutKind.Sequential)] private struct Margins { public int Left, Right, Top, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct Rect32 { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect32 Monitor, Work; public uint Flags; }
    private const uint SwpNoSize = 0x0001, SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd, out Rect32 rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref Rect32 rect, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref Margins margins);
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
}
