using System.Runtime.InteropServices;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private readonly Grid chromeRoot = new();
    private readonly Border captionBackdrop = new()
    {
        Height = HeaderlessChromeLayout.CaptionHeight, VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false, Focusable = false, Visibility = Visibility.Collapsed
    };
    private readonly VisualBrush pageEdge = new()
    {
        AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute,
        ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill, TileMode = TileMode.FlipX
    };
    private readonly Border captionDrawer = new();
    private readonly VisualBrush drawerPadding = new()
    {
        AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill
    };
    private double? drawerLeft;
    private readonly HeaderlessWindowControls windowControls = new();
    private readonly DispatcherTimer chromeTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool chromeReading, chromeClosed, chromeInputPending;
    private bool mayRemoveCaptionInset = true;
    private HeaderlessChromeLayout chromeLayout;
    private int chromeEpoch;
    private HwndSource? chromeSource;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private void InitializeHeaderlessChrome(UIElement content)
    {
        // WindowChrome extends the client into the old title area, retaining the native
        // system menu, resize styles and Windows shortcuts.
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, CornerRadius = new CornerRadius(0), GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(HeaderlessChromeLayout.Edge), UseAeroCaptionButtons = false
        });
        chromeRoot.Children.Add(content);
        captionBackdrop.Child = captionDrawer;
        chromeRoot.Children.Add(captionBackdrop);
        chromeRoot.Children.Add(windowControls);
        Content = chromeRoot;
        browser.SizeChanged += (_, _) => UpdateCaptionBackdrop();
        ApplyChromeLayout(HeaderlessChromeLayout.Find(Width, Height, null));
        windowControls.MinimizeRequested += () => SystemCommands.MinimizeWindow(this);
        windowControls.ToggleMaximizeRequested += ToggleChromeMaximize;
        // This follows the existing Closing/flush handshake without bypassing it.
        windowControls.CloseRequested += () => SystemCommands.CloseWindow(this);
        windowControls.DragRequested += args =>
        {
            args.Handled = true;
            var twice = args.ClickCount == 2;
            _ = VerifyDragRegionAsync(() =>
            {
                if (twice) ToggleChromeMaximize();
                else if (Mouse.LeftButton == MouseButtonState.Pressed)
                    try { DragMove(); } catch (InvalidOperationException) { /* Mouse released before dispatch. */ }
            });
        };
        windowControls.MenuRequested += args =>
        {
            args.Handled = true;
            var point = PointToScreen(args.GetPosition(this));
            _ = VerifyDragRegionAsync(() => SystemCommands.ShowSystemMenu(this, point));
        };
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.System && args.SystemKey == Key.Space)
            {
                args.Handled = true; SystemCommands.ShowSystemMenu(this, PointToScreen(new Point(8, 8)));
            }
        };
        // Only the transparent drag region depends on the last measured page.
        browser.PreviewMouseDown += (_, _) => InvalidateChromeGeometry();
        browser.PreviewMouseWheel += (_, _) => InvalidateChromeGeometry();
        browser.PreviewKeyDown += (_, _) => InvalidateChromeGeometry();
        browser.ZoomFactorChanged += (_, _) => InvalidateChromeGeometry();
        DpiChanged += (_, _) => InvalidateChromeGeometry();
        SizeChanged += (_, _) => InvalidateChromeGeometry();
        StateChanged += (_, _) => { windowControls.SetMaximized(WindowState == WindowState.Maximized); InvalidateChromeGeometry(); };
        chromeTimer.Tick += async (_, _) => await RefreshChromeGeometryAsync();
        SourceInitialized += (_, _) =>
        {
            chromeSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            chromeSource?.AddHook(ChromeWindowProc);
            if(chromeSource is not null)WTSRegisterSessionNotification(chromeSource.Handle,0);
            ApplyDesktopMaterial();
            SystemParameters.StaticPropertyChanged += MaterialSettingChanged;
        };
        Loaded += (_, _) => chromeTimer.Start();
        Closed += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= MaterialSettingChanged;
            chromeClosed = true; chromeEpoch++; chromeTimer.Stop();
            if(chromeSource is not null)WTSUnRegisterSessionNotification(chromeSource.Handle);
            chromeSource?.RemoveHook(ChromeWindowProc); chromeSource = null;
        };
    }

    [DllImport("wtsapi32.dll")] private static extern bool WTSRegisterSessionNotification(IntPtr window,uint flags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(IntPtr window);
    private bool nativeMaterial;
    private void MaterialSettingChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs args) =>
        Dispatcher.InvokeAsync(ApplyDesktopMaterial);
    private void ApplyDesktopMaterial()
    {
        if(chromeSource is null || chromeClosed)return;
        int dark=0;
        try {using var theme=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            dark=theme?.GetValue("AppsUseLightTheme") is 0?1:0;
        }catch(System.Security.SecurityException){ }
        if(OperatingSystem.IsWindowsVersionAtLeast(10,0,19041))DwmSetWindowAttribute(chromeSource.Handle,20,ref dark,sizeof(int));
        var allowed=!SystemParameters.HighContrast && !SystemParameters.IsRemoteSession;
        var material=allowed?2:1;
        nativeMaterial=OperatingSystem.IsWindowsVersionAtLeast(10,0,22621) &&
            DwmSetWindowAttribute(chromeSource.Handle,38,ref material,sizeof(int))>=0 && allowed;
        var fallback=SystemParameters.HighContrast?SystemColors.WindowColor:dark==1?Color.FromRgb(31,31,31):Color.FromRgb(243,241,239);
        Background=nativeMaterial?Brushes.Transparent:new SolidColorBrush(fallback);
        if(chromeSource.CompositionTarget is {} target)target.BackgroundColor=nativeMaterial?Colors.Transparent:fallback;
        WindowChrome.GetWindowChrome(this).GlassFrameThickness=new Thickness(nativeMaterial?-1:0);
        browser.DefaultBackgroundColor=nativeMaterial?System.Drawing.Color.Transparent:System.Drawing.Color.FromArgb(fallback.R,fallback.G,fallback.B);
        if(ready.Task.IsCompletedSuccessfully && !failed && Core.Settings.IsWebMessageEnabled)PostMaterial();
    }
    private void PostMaterial() => Core.PostWebMessageAsJson(JsonSerializer.Serialize(new {kind="desktop-material",mica=nativeMaterial}));

    private void ToggleChromeMaximize()
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void InvalidateChromeGeometry()
    {
        chromeEpoch++;
        mayRemoveCaptionInset = true;
        if (!chromeLayout.ReserveCaption)
            ApplyChromeLayout(chromeLayout with { Drag = null });
    }

    private void ApplyChromeLayout(HeaderlessChromeLayout layout)
    {
        if (chromeRoot.Children[0] is DockPanel page)
            page.Margin = new Thickness(0, layout.ReserveCaption ? HeaderlessChromeLayout.CaptionHeight : 0, 0, 0);
        chromeLayout = layout;
        if ((layout.ReserveCaption && !failed) != (captionBackdrop.Visibility == Visibility.Visible))
            UpdateCaptionBackdrop();
        windowControls.Apply(layout);
    }

    private void UpdateCaptionBackdrop()
    {
        // Extend the live top edge into the reserved inset, including a drawer and
        // its dimmed backdrop. The web page itself still starts below the hit targets.
        if (chromeLayout.ReserveCaption && !failed && browser.ActualWidth > HeaderlessChromeLayout.RightInset &&
            browser.ActualHeight >= 2)
        {
            // Exclude the scrollbar gutter. Flip the last few DIPs of the page out
            // to the frame edge without shifting the split where a drawer begins.
            var surfaceWidth = browser.ActualWidth - HeaderlessChromeLayout.RightInset;
            pageEdge.Viewbox = new Rect(0, 0.5, surfaceWidth, 1);
            pageEdge.Viewport = new Rect(0, 0, surfaceWidth, HeaderlessChromeLayout.CaptionHeight);
            pageEdge.Visual = browser;
            captionBackdrop.Background = pageEdge;
            captionBackdrop.Visibility = Visibility.Visible;
            if (drawerLeft is double left && left + 3 <= browser.ActualWidth)
            {
                // A scrolling title or metric can cross the top pixel. Extend the
                // drawer's empty left padding instead of stretching those glyphs.
                drawerPadding.Viewbox = new Rect(left + 2, 0.5, 1, 1);
                drawerPadding.Visual = browser;
                captionDrawer.Margin = new Thickness(left, 0, 0, 0);
                captionDrawer.Background = drawerPadding;
            }
            else
            {
                captionDrawer.Background = null;
                drawerPadding.Visual = null;
            }
        }
        else
        {
            captionBackdrop.Visibility = Visibility.Collapsed;
            captionBackdrop.Background = null;
            pageEdge.Visual = null;
            captionDrawer.Background = null;
            drawerPadding.Visual = null;
        }
    }

    private async Task VerifyDragRegionAsync(Action action)
    {
        if (chromeClosed || chromeInputPending || chromeLayout.Drag is not { } rect) return;
        chromeInputPending = true;
        var epoch = chromeEpoch;
        try
        {
            if (!chromeLayout.ReserveCaption && !failed)
            {
                var width = browser.ActualWidth; var height = browser.ActualHeight;
                var geometry = await ReadChromeGeometryAsync(width, height);
                if (chromeClosed || epoch != chromeEpoch || width != browser.ActualWidth || height != browser.ActualHeight ||
                    !HeaderlessChromeLayout.IsRegionClear(rect, width, height, geometry.Occupied)) return;
            }
            action();
        }
        catch (Exception) { /* Geometry failure cancels the native command; never replay unknown page input. */ }
        finally { chromeInputPending = false; await RefreshChromeGeometryAsync(); }
    }

    private async Task<(ChromeRect[]? Occupied, double? DrawerLeft)> ReadChromeGeometryAsync(double width, double height)
    {
        var reply = await Core.ExecuteScriptAsync(HeaderlessPageGeometry.Read + "(" + JsonSerializer.Serialize(width) + ")")
            .WaitAsync(TimeSpan.FromSeconds(2));
        if (reply.Length > 262144) throw new InvalidDataException("Viewport geometry is oversized.");
        using var json = JsonDocument.Parse(reply);
        var value = json.RootElement;
        if (value.ValueKind != JsonValueKind.Object) return default;
        var cssWidth = value.GetProperty("width").GetDouble(); var cssHeight = value.GetProperty("height").GetDouble();
        if (!double.IsFinite(cssWidth) || !double.IsFinite(cssHeight) || cssWidth <= 0 || cssHeight <= 0)
            throw new InvalidDataException("Invalid viewport dimensions.");
        var sx = width / cssWidth; var sy = height / cssHeight;
        var rects = value.GetProperty("rects").EnumerateArray().Select(item => new ChromeRect(
            item[0].GetDouble() * sx, item[1].GetDouble() * sy, item[2].GetDouble() * sx, item[3].GetDouble() * sy)).ToArray();
        if (rects.Length > 2048 || !rects.All(rect => rect.Valid)) return default;
        var edge = value.GetProperty("drawerLeft");
        double? left = edge.ValueKind == JsonValueKind.Number ? edge.GetDouble() * sx : null;
        return (rects, left is >= 0 && left < width ? left : null);
    }

    private async Task RefreshChromeGeometryAsync()
    {
        if (chromeClosed || chromeInputPending || recoveryStaging || WindowState == WindowState.Minimized) return;
        if (failed)
        {
            ApplyChromeLayout(HeaderlessChromeLayout.Find(chromeRoot.ActualWidth, chromeRoot.ActualHeight, null));
            return;
        }
        if (chromeReading) return;
        if (!ready.Task.IsCompletedSuccessfully || !IsVisible) return;
        var epoch = chromeEpoch;
        var width = browser.ActualWidth; var height = browser.ActualHeight;
        chromeReading = true;
        try
        {
            var geometry = await ReadChromeGeometryAsync(width, height);
            if (chromeClosed || failed || epoch != chromeEpoch || width != browser.ActualWidth || height != browser.ActualHeight) return;
            if (drawerLeft != geometry.DrawerLeft)
            {
                drawerLeft = geometry.DrawerLeft;
                UpdateCaptionBackdrop();
            }
            var layout = HeaderlessChromeLayout.Find(width, height, geometry.Occupied);
            if (chromeLayout.ReserveCaption && !layout.ReserveCaption)
            {
                // Shrinking the viewport can itself alter responsive content. Try removing
                // an inset once per user, route or window change to avoid a feedback loop.
                if (!mayRemoveCaptionInset) return;
                mayRemoveCaptionInset = false;
            }
            ApplyChromeLayout(layout);
        }
        catch (Exception)
        {
            if (!chromeClosed && !failed && epoch == chromeEpoch)
                ApplyChromeLayout(HeaderlessChromeLayout.Find(chromeRoot.ActualWidth, chromeRoot.ActualHeight, null));
        }
        finally { chromeReading = false; }
    }

    private void ShowChromeFailureContent(UIElement content)
    {
        InvalidateChromeGeometry();
        if (content is FrameworkElement error)
            error.Margin = new Thickness(error.Margin.Left, HeaderlessChromeLayout.CaptionHeight + error.Margin.Top,
                error.Margin.Right, error.Margin.Bottom);
        chromeRoot.Children.RemoveAt(0); chromeRoot.Children.Insert(0, content);
        _ = RefreshChromeGeometryAsync();
    }

    private IntPtr ChromeWindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if(message is 0x001A or 0x031A or 0x031E or 0x02B1)Dispatcher.InvokeAsync(ApplyDesktopMaterial);
        if (message != 0x0024) return IntPtr.Zero; // WM_GETMINMAXINFO
        var monitor = MonitorFromWindow(hwnd, 2); // nearest monitor, not primary-monitor assumptions
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return IntPtr.Zero;
        var bounds = HeaderlessChromeLayout.WorkArea(info.Monitor.Left, info.Monitor.Top,
            info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
        var limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        limits.MaxPosition = new NativePoint(bounds.X, bounds.Y);
        limits.MaxSize = new NativePoint(bounds.Width, bounds.Height);
        // WPF keeps DPI-aware minimum track sizes; only maximize work area is adjusted.
        Marshal.StructureToPtr(limits, lParam, false); handled = true;
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint(int x, int y) { public int X = x; public int Y = y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public int Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct MinMaxInfo { public NativePoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
