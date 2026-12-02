using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace Haoduoyu.NativeSticky;

public enum WidgetAppearance { System, Light, Dark }
public sealed class GlassTodoWindow : Window
{
    private readonly StickyViewModel model;
    private readonly GlassTodoView view;
    private HwndSource? source;
    private bool closeAfterWrite;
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
    public bool AllowAcrylic { get; init; } = true;

    public GlassTodoWindow(StickyViewModel model)
    {
        this.model = model;
        Title = "好多鱼 · 桌面挂件";
        // A widget is never a full-screen window: no maximize, and a width cap that also bounds snapping.
        Width = 356; Height = 456; MinWidth = 320; MinHeight = 330; MaxWidth = 560; MaxHeight = 720;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize;
        WindowState = WindowState.Normal; ShowInTaskbar = true; Topmost = false;
        AllowsTransparency = false;
        Background = Solid();
        WindowChrome.SetWindowChrome(this, new WindowChrome {
            CaptionHeight = 46, ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false
        });
        view = new GlassTodoView(model);
        view.OpenRequested += (_, row) => OpenRequested?.Invoke(this, row);
        view.CloseRequested += (_, _) => Close();
        Content = view;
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
            SystemParameters.StaticPropertyChanged -= SystemSettingsChanged;
            if(source is not null)WTSUnRegisterSessionNotification(source.Handle);
            source?.RemoveHook(WindowMessage);
            source = null;
        };
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != TopmostProperty) return;
        view?.SyncPin(Topmost);
        PlacementChanged?.Invoke(this, EventArgs.Empty);
    }
    private void SystemSettingsChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.InvokeAsync(ApplyBackdrop);
    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // WM_SETTINGCHANGE, WM_THEMECHANGED, WM_DWMCOMPOSITIONCHANGED. No settings are changed.
        if (message is 0x001A or 0x031A or 0x031E or 0x02B1) Dispatcher.InvokeAsync(ApplyBackdrop);
        if (message == 0x0232) PlacementChanged?.Invoke(this, EventArgs.Empty); // WM_EXITSIZEMOVE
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
        var enabled = false;
        if (source is not null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            try
            {
                var darkValue=dark && !highContrast ? 1 : 0;
                _=DwmSetWindowAttribute(source.Handle,20,ref darkValue,sizeof(int));
                var composition = DwmIsCompositionEnabled(out var available) >= 0 && available;
                var request = BackdropPolicy.CanRequestAcrylic(true, highContrast, composition, AllowAcrylic && !SystemParameters.IsRemoteSession);
                var material = request ? 3 : 1; // DWMSBT_TRANSIENTWINDOW (Desktop Acrylic) or NONE.
                enabled = DwmSetWindowAttribute(source.Handle, 38, ref material, sizeof(int)) >= 0 && request;
                var margins = new Margins { Left = enabled ? -1 : 0, Right = enabled ? -1 : 0,
                    Top = enabled ? -1 : 0, Bottom = enabled ? -1 : 0 };
                if (DwmExtendFrameIntoClientArea(source.Handle, ref margins) < 0) enabled = false;
                var corners = 2; // DWMWCP_ROUND; this affects only this explicitly opened window.
                _ = DwmSetWindowAttribute(source.Handle, 33, ref corners, sizeof(int));
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { enabled = false; }
        }
        AcrylicRequestAccepted = enabled;
        var fallback = highContrast ? SystemColors.WindowColor : dark ? Color.FromRgb(32,48,47) : Solid().Color;
        if (source?.CompositionTarget is { } target) target.BackgroundColor = enabled ? Colors.Transparent : fallback;
        Background = enabled ? Brushes.Transparent : new SolidColorBrush(fallback);
        view.SetSurface(enabled, highContrast, dark);
    }
    private const int GwlStyle = -16;
    private const nint WsMaximizeBox = 0x00010000;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("wtsapi32.dll")] private static extern bool WTSRegisterSessionNotification(IntPtr window,uint flags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(IntPtr window);
    private static SolidColorBrush Solid() => new(Color.FromRgb(244, 242, 237));
    [StructLayout(LayoutKind.Sequential)] private struct Margins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref Margins margins);
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
}
