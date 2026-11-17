using System.Runtime.InteropServices;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private readonly Grid chromeRoot = new();
    private readonly HeaderlessWindowControls windowControls = new();
    private readonly DispatcherTimer chromeTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool chromeReading, chromeClosed, chromeInputPending;
    private HeaderlessChromeLayout chromeLayout;
    private int chromeEpoch;
    private HwndSource? chromeSource;

    private void InitializeHeaderlessChrome(UIElement content)
    {
        // WindowChrome extends the client into the old title area, retaining the native
        // system menu, resize styles and Windows shortcuts. No layout row or top margin.
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, CornerRadius = new CornerRadius(0), GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(HeaderlessChromeLayout.Edge), UseAeroCaptionButtons = false
        });
        chromeRoot.Children.Add(content); chromeRoot.Children.Add(windowControls); Content = chromeRoot;
        windowControls.MinimizeRequested += () => VerifyChromeButton(0, () => SystemCommands.MinimizeWindow(this));
        windowControls.ToggleMaximizeRequested += () => VerifyChromeButton(1, ToggleChromeMaximize);
        // This follows the existing Closing/flush handshake without bypassing it.
        windowControls.CloseRequested += () => VerifyChromeButton(2, () => SystemCommands.CloseWindow(this));
        windowControls.DragRequested += args =>
        {
            args.Handled = true;
            var twice = args.ClickCount == 2;
            _ = VerifyChromeActionAsync(chromeLayout.Drag, () =>
            {
                if (Mouse.LeftButton != MouseButtonState.Pressed) return;
                if (twice) ToggleChromeMaximize();
                else try { DragMove(); } catch (InvalidOperationException) { /* Mouse released before dispatch. */ }
            }, false);
        };
        windowControls.MenuRequested += args =>
        {
            args.Handled = true;
            var point = PointToScreen(args.GetPosition(this));
            _ = VerifyChromeActionAsync(chromeLayout.Drag, () => SystemCommands.ShowSystemMenu(this, point), false);
        };
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.System && args.SystemKey == Key.Space)
            {
                args.Handled = true; SystemCommands.ShowSystemMenu(this, PointToScreen(new Point(8, 8)));
            }
        };
        // Hide measured surfaces before page input can scroll, zoom or change routes.
        // Read again afterward, as well as polling for timer-driven DOM changes.
        browser.PreviewMouseDown += (_, _) => InvalidateChromeGeometry();
        browser.PreviewMouseWheel += (_, _) => InvalidateChromeGeometry();
        browser.PreviewKeyDown += (_, _) => InvalidateChromeGeometry();
        browser.ZoomFactorChanged += (_, _) => InvalidateChromeGeometry();
        SizeChanged += (_, _) => InvalidateChromeGeometry();
        StateChanged += (_, _) => { windowControls.SetMaximized(WindowState == WindowState.Maximized); InvalidateChromeGeometry(); };
        chromeTimer.Tick += async (_, _) => await RefreshChromeGeometryAsync();
        SourceInitialized += (_, _) =>
        {
            chromeSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            chromeSource?.AddHook(ChromeWindowProc);
        };
        Loaded += (_, _) => chromeTimer.Start();
        Closed += (_, _) =>
        {
            chromeClosed = true; chromeEpoch++; chromeTimer.Stop();
            chromeSource?.RemoveHook(ChromeWindowProc); chromeSource = null;
        };
    }

    private void ToggleChromeMaximize()
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void InvalidateChromeGeometry()
    {
        chromeEpoch++; ApplyChromeLayout(default);
    }

    private void ApplyChromeLayout(HeaderlessChromeLayout layout)
    {
        chromeLayout = layout; windowControls.Apply(layout);
    }

    private void VerifyChromeButton(int index, Action action)
    {
        var rect = chromeLayout.Controls is { } controls ? new ChromeRect(controls.X + index * HeaderlessChromeLayout.ButtonWidth,
            controls.Y, HeaderlessChromeLayout.ButtonWidth, controls.Height) : (ChromeRect?)null;
        _ = VerifyChromeActionAsync(rect, action, Mouse.LeftButton == MouseButtonState.Pressed);
    }

    private async Task VerifyChromeActionAsync(ChromeRect? region, Action action, bool waitForRelease)
    {
        if (chromeClosed || chromeInputPending || region is not { } rect) return;
        chromeInputPending = true;
        InvalidateChromeGeometry(); // Withdraw the stale hit target before asking the renderer.
        var epoch = chromeEpoch;
        try
        {
            var width = browser.ActualWidth; var height = browser.ActualHeight;
            async Task<bool> ClearAsync()
            {
                if (chromeClosed || epoch != chromeEpoch) return false;
                if (failed) return true; // Known-margin error view, without a renderer.
                var occupied = await ReadChromeOccupiedAsync(width, height);
                return !chromeClosed && epoch == chromeEpoch && width == browser.ActualWidth && height == browser.ActualHeight &&
                    HeaderlessChromeLayout.IsRegionClear(rect, width, height, occupied);
            }
            if (!await ClearAsync()) return;
            if (waitForRelease)
            {
                // Match normal button semantics: release in the same button, and do not
                // turn a held press or a drag away into an irreversible window command.
                for (var n = 0; Mouse.LeftButton == MouseButtonState.Pressed; n++)
                {
                    if (n >= 300 || chromeClosed || epoch != chromeEpoch) return;
                    var pointer = Mouse.GetPosition(chromeRoot);
                    if (pointer.X < rect.X || pointer.X > rect.X + rect.Width || pointer.Y < rect.Y || pointer.Y > rect.Y + rect.Height) return;
                    await Task.Delay(10);
                }
                var release = Mouse.GetPosition(chromeRoot);
                if (release.X < rect.X || release.X > rect.X + rect.Width || release.Y < rect.Y || release.Y > rect.Y + rect.Height || !await ClearAsync()) return;
            }
            action();
        }
        catch (Exception) { /* Geometry failure cancels the native command; never replay unknown page input. */ }
        finally { chromeInputPending = false; await RefreshChromeGeometryAsync(); }
    }

    private async Task<ChromeRect[]?> ReadChromeOccupiedAsync(double width, double height)
    {
        var reply = await Core.ExecuteScriptAsync(HeaderlessPageGeometry.Read + "(" + JsonSerializer.Serialize(width) + ")")
            .WaitAsync(TimeSpan.FromSeconds(2));
        if (reply.Length > 262144) throw new InvalidDataException("Viewport geometry is oversized.");
        using var json = JsonDocument.Parse(reply);
        var value = json.RootElement;
        if (value.ValueKind != JsonValueKind.Object) return null;
        var cssWidth = value.GetProperty("width").GetDouble(); var cssHeight = value.GetProperty("height").GetDouble();
        if (!double.IsFinite(cssWidth) || !double.IsFinite(cssHeight) || cssWidth <= 0 || cssHeight <= 0)
            throw new InvalidDataException("Invalid viewport dimensions.");
        var sx = width / cssWidth; var sy = height / cssHeight;
        var rects = value.GetProperty("rects").EnumerateArray().Select(item => new ChromeRect(
            item[0].GetDouble() * sx, item[1].GetDouble() * sy, item[2].GetDouble() * sx, item[3].GetDouble() * sy)).ToArray();
        return rects.Length <= 2048 && rects.All(rect => rect.Valid) ? rects : null;
    }

    private async Task RefreshChromeGeometryAsync()
    {
        if (chromeClosed || chromeInputPending || recoveryStaging || WindowState == WindowState.Minimized) return;
        if (failed)
        {
            // The error view has a known 32 DIP margin; retain close access after renderer failure.
            ApplyChromeLayout(HeaderlessChromeLayout.Find(ActualWidth, ActualHeight,
                new[] { new ChromeRect(0, 34, ActualWidth, Math.Max(0, ActualHeight - 34)) }));
            return;
        }
        if (chromeReading) return;
        if (!ready.Task.IsCompletedSuccessfully || !IsVisible) return;
        var epoch = chromeEpoch;
        var width = browser.ActualWidth; var height = browser.ActualHeight;
        chromeReading = true;
        try
        {
            var rects = await ReadChromeOccupiedAsync(width, height);
            if (chromeClosed || failed || epoch != chromeEpoch || width != browser.ActualWidth || height != browser.ActualHeight) return;
            ApplyChromeLayout(rects is null ? default : HeaderlessChromeLayout.Find(width, height, rects));
        }
        catch (Exception) { if (!chromeClosed) ApplyChromeLayout(default); }
        finally { chromeReading = false; }
    }

    private void ShowChromeFailureContent(UIElement content)
    {
        InvalidateChromeGeometry();
        chromeRoot.Children.RemoveAt(0); chromeRoot.Children.Insert(0, content);
        _ = RefreshChromeGeometryAsync();
    }

    private IntPtr ChromeWindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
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
