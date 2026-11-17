using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1 || !Path.IsPathFullyQualified(args[0])) throw new ArgumentException("Absolute evidence directory required.");
        Directory.CreateDirectory(args[0]);
        var checks = new List<string>();
        void Check(bool value, string name) { if (!value) throw new Exception(name); checks.Add(name); }
        var empty = Array.Empty<ChromeRect>();
        var desktop = HeaderlessChromeLayout.Find(1280, 850, empty);
        Check(desktop.Controls is { Width: 132, Height: 28, Y: 5 }, "three 44 DIP buttons occupy measured blank space");
        Check(desktop.Drag is { Width: > 1000 }, "desktop blank region keeps a separate drag target");
        var mobileOccupied = new[] { new ChromeRect(16, 8, 120, 44), new ChromeRect(340, 8, 44, 44) };
        var mobile = HeaderlessChromeLayout.Find(400, 600, mobileOccupied);
        Check(mobile.Controls is { } m && !mobileOccupied.Any(r => m.Overlaps(r)), "narrow controls avoid measured title and settings button");
        Check(HeaderlessChromeLayout.Find(400, 600, new[] { new ChromeRect(0, 0, 400, 64) }) == default,
            "fully occupied top exposes no mouse targets; system keyboard fallback required");
        Check(HeaderlessChromeLayout.Find(400, 600, new[] { new ChromeRect(double.NaN, 0, 1, 1) }) == default, "invalid geometry fails closed");
        Check(HeaderlessChromeLayout.Find(100, 600, empty).Controls is null, "too-small viewport does not clip system controls");
        Check(HeaderlessChromeLayout.Find(400.5, 600, empty).Drag is not null, "fractional DIP widths retain available drag interval");
        var oldButton = mobile.Controls!.Value;
        Check(HeaderlessChromeLayout.IsRegionClear(oldButton, 400, 600, mobileOccupied), "fresh observed blank target permits a native action");
        Check(!HeaderlessChromeLayout.IsRegionClear(oldButton, 400, 600, mobileOccupied.Append(oldButton).ToArray()),
            "DOM content moving into an old target rejects its native action");
        Check(!HeaderlessChromeLayout.IsRegionClear(oldButton, 200, 600, empty), "viewport shrinking invalidates an old target");
        Check(!HeaderlessChromeLayout.IsRegionClear(oldButton, 400, 600, null), "unavailable renderer geometry rejects a native action");
        var monitor = HeaderlessChromeLayout.WorkArea(-1920, -240, -1880, -240, 0, 800);
        Check(monitor == (40, 0, 1880, 1040), "negative monitor origin and left taskbar produce physical maximize work area");
        var topBar = HeaderlessChromeLayout.WorkArea(1920, 0, 1920, 48, 4480, 1440);
        Check(topBar == (0, 48, 2560, 1392), "top taskbar uses physical pixel offsets without DIP conversion");
        foreach (var scale in new[] { 1.0, 1.25, 2.0 })
        {
            // Feed equivalent observed CSS geometry at different browser zoom factors.
            var css = mobileOccupied.Select(r => new ChromeRect(r.X / scale, r.Y / scale, r.Width / scale, r.Height / scale));
            var dips = css.Select(r => new ChromeRect(r.X * scale, r.Y * scale, r.Width * scale, r.Height * scale)).ToArray();
            Check(HeaderlessChromeLayout.Find(400, 600, dips) == mobile, "CSS to DIP mapping at scale " + scale);
        }
        foreach (var (name, width, layout) in new[] { ("desktop", 1280, desktop), ("narrow", 400, mobile) })
        foreach (var dpi in new[] { 96.0, 120.0, 192.0 })
        {
            var controls = new HeaderlessWindowControls(); controls.Apply(layout);
            var root = new Grid { Width = width, Height = 64, Background = Brushes.White };
            var webpage = new Border { Background = Brushes.White };
            root.Children.Add(webpage); root.Children.Add(controls);
            root.Measure(new Size(width, 64)); root.Arrange(new Rect(0, 0, width, 64)); root.UpdateLayout();
            Check(root.RowDefinitions.Count == 0 && webpage.TranslatePoint(new Point(), root).Y == 0 && webpage.ActualHeight == 64,
                name + " keeps page at y=0 with zero additional layout height at " + dpi + " DPI");
            Check(controls.Background is null && controls.Children.Count == 2, name + " adds no caption/brand/status surface at " + dpi + " DPI");
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * dpi / 96), (int)Math.Ceiling(64 * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(args[0], $"offscreen-controls-only-{name}-{dpi}.png")); encoder.Save(file);
        }
        File.WriteAllText(Path.Combine(args[0], "geometry-script.js"), HeaderlessPageGeometry.Read);
        File.WriteAllText(Path.Combine(args[0], "headerless-checks.json"), JsonSerializer.Serialize(new
        {
            passed = checks.Count, checks, nativeWindowCreated = false, webViewCreated = false,
            scope = "Pure layout policy and actual WPF controls rendered offscreen. No native integration or full-window screenshot.",
            pending = new[] { "real WebView2 CompositionControl rendering and IME", "drag/resize/Alt+Space/Alt+F4 and flush handshake", "mixed-DPI/maximize/taskbars", "DOM movement and popup interactions" }
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"PASS {checks.Count} checks; actual controls rendered without Window/HWND/WebView creation.");
        return 0;
    }
}
