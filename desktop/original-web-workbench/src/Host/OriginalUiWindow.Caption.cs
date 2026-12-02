using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    // Drawn in the client area; Windows keeps drawing and running minimize, maximize and close.
    private readonly WorkbenchCaption caption = new();
    internal WorkbenchCaption Caption => caption;

    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint icons);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

    private void InstallCaption()
    {
        // The caption row is the window's own title bar: drag, double-click, snap and the system
        // menu stay native (HTCAPTION), and DWM draws the caption buttons over the extended frame.
        var resize = SystemParameters.WindowResizeBorderThickness;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = Math.Max(16, WorkbenchCaption.RowHeight - resize.Top),
            ResizeBorderThickness = resize,
            GlassFrameThickness = new Thickness(0, WorkbenchCaption.RowHeight, 0, 0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = true,
            NonClientFrameEdges = NonClientFrameEdges.None,
        });
        caption.SetTitle(Title, WorkbenchCaption.ProductVersion);
        DependencyPropertyDescriptor.FromProperty(TitleProperty, typeof(Window))
            .AddValueChanged(this, (_, _) => caption.SetTitle(Title, WorkbenchCaption.ProductVersion));
        DependencyPropertyDescriptor.FromProperty(IconProperty, typeof(Window))
            .AddValueChanged(this, (_, _) => caption.SetIcon(Icon ?? ProgramIcon()));
        SourceInitialized += (_, _) => { caption.SetIcon(Icon ?? ProgramIcon()); UpdateCaptionLayout(); };
        Activated += (_, _) => caption.SetActive(true);
        Deactivated += (_, _) => caption.SetActive(false);
        StateChanged += (_, _) => { caption.HideTip(); UpdateCaptionLayout(); };
        SizeChanged += (_, _) => UpdateCaptionLayout();
        LocationChanged += (_, _) => { caption.HideTip(); UpdateCaptionLayout(); };
        DpiChanged += (_, _) => UpdateCaptionLayout();
        Closed += (_, _) => caption.HideTip();
    }

    /// <summary>A maximized window hangs over the screen edge by its frame: pad the content back inside
    /// the work area. Leave room on the right for the system caption buttons.</summary>
    private void UpdateCaptionLayout()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var window)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var inset = new Thickness();
        if (WindowState == WindowState.Maximized)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info))
            {
                var left = Math.Max(0, info.Work.Left - window.Left);
                var top = Math.Max(0, info.Work.Top - window.Top);
                // Windows keeps its invisible resize frame even when the maximized HWND is
                // constrained to a smaller work area. Its opposite edges still need that inset.
                var right = window.Right < info.Work.Right ? left : window.Right - info.Work.Right;
                var bottom = window.Bottom < info.Work.Bottom ? top : window.Bottom - info.Work.Bottom;
                inset = new Thickness(left / dpi.DpiScaleX, top / dpi.DpiScaleY,
                    right / dpi.DpiScaleX, bottom / dpi.DpiScaleY);
            }
        }
        if (windowSurface.Margin != inset) windowSurface.Margin = inset;
        var reserve = 3 * 46d; // Windows 11 caption buttons at 100 %.
        const int captionButtonBounds = 5;
        if (DwmGetWindowAttribute(hwnd, captionButtonBounds, out var buttons, Marshal.SizeOf<Rect>()) == 0 &&
            buttons.Right > buttons.Left && buttons.Left > 0)
            reserve = (window.Right - window.Left - buttons.Left) / dpi.DpiScaleX - inset.Right;
        caption.ReserveRight(reserve);
    }

    private static ImageSource? ProgramIcon()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrEmpty(path)) return null;
        var large = new IntPtr[1];
        try
        {
            if (ExtractIconEx(path, 0, large, null, 1) == 0 || large[0] == IntPtr.Zero) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(large[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is ExternalException or ArgumentException) { return null; }
        finally { if (large[0] != IntPtr.Zero) DestroyIcon(large[0]); }
    }

    private sealed record Onboarding(string? WidgetButton = null);
    private bool widgetTipChecked;
    private string OnboardingFile => Path.Combine(Path.GetDirectoryName(profileDirectory)!, "System", "onboarding.json");

    /// <summary>The first time a 3.5 workbench is on screen, point once at the new widget button.</summary>
    internal void MaybeShowWidgetTip(bool force = false)
    {
        if (!force && widgetTipChecked) return;
        if (!IsVisible || loadingOffscreen || WindowState == WindowState.Minimized || failed ||
            caption.Widget.Visibility != Visibility.Visible || !caption.Widget.IsEnabled) return;
        widgetTipChecked = true;
#if DESKTOP_PRODUCTION
        try
        {
            if (!force && File.Exists(OnboardingFile) &&
                JsonSerializer.Deserialize<Onboarding>(File.ReadAllText(OnboardingFile))?.WidgetButton is not null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(OnboardingFile)!);
            File.WriteAllText(OnboardingFile + ".tmp", JsonSerializer.Serialize(new Onboarding(WorkbenchCaption.ProductVersion)));
            File.Move(OnboardingFile + ".tmp", OnboardingFile, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return; }
        caption.ShowTip(TimeSpan.FromSeconds(12));
#else
        if (force) caption.ShowTip(TimeSpan.FromSeconds(12));
#endif
    }
}
