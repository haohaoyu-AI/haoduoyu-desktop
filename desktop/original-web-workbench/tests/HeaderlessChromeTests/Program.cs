using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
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
        var caption = new HeaderlessWindowControls();
        var actions = caption.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
        Check(actions.Length == 3 && actions.All(button => button.ToolTip is ToolTip hint &&
            Equals(hint.Content, AutomationProperties.GetName(button)) && RoundedOutline(hint)),
            "all three accessible controls use a matching rounded tooltip");
        Check(actions.All(button => button.FocusVisualStyle is { } style && RoundedOutline(new Control { Style = style })),
            "keyboard focus has a visible rounded outline");
        caption.SetMaximized(true);
        Check(AutomationProperties.GetName(actions[1]) == "还原" && Equals(((ToolTip)actions[1].ToolTip).Content, "还原"),
            "the restore tooltip and accessible name follow the actual window state");
        var desktop = HeaderlessChromeLayout.Find(1280, 850, empty);
        Check(desktop.Controls is { Width: 132, Height: 28, Y: 5 } desktopButtons &&
            desktopButtons.X + desktopButtons.Width == 1280 - HeaderlessChromeLayout.RightInset && !desktop.ReserveCaption,
            "three 44 DIP buttons stay in the top-right corner without a separate caption on a clear page");
        Check(desktop.Drag is { Width: > 1000 }, "desktop blank region keeps a separate drag target");
        var mobileOccupied = new[] { new ChromeRect(16, 8, 120, 44), new ChromeRect(340, 8, 44, 44) };
        var mobile = HeaderlessChromeLayout.Find(400, 600, mobileOccupied);
        var narrowClear = HeaderlessChromeLayout.Find(400, 600, empty);
        Check(mobile.ReserveCaption && mobile.Controls == narrowClear.Controls && mobile.Controls is { } m &&
            m.Y + m.Height < HeaderlessChromeLayout.CaptionHeight, "narrow window reserves space above page controls without moving caption buttons");
        Check(HeaderlessChromeLayout.Find(400, 600, new[] { new ChromeRect(0, 0, 400, 64) }) == mobile,
            "fully occupied page keeps both fixed controls and a distinct drag target in the caption");
        Check(HeaderlessChromeLayout.Find(400, 600, new[] { new ChromeRect(double.NaN, 0, 1, 1) }) == mobile &&
            HeaderlessChromeLayout.Find(400, 600, null) == mobile, "unavailable geometry reserves the native caption");
        Check(HeaderlessChromeLayout.Find(100, 600, empty).Controls is null, "too-small viewport does not clip system controls");
        Check(HeaderlessChromeLayout.Find(400.5, 600, empty).Drag is not null, "fractional DIP widths retain available drag interval");
        var oldButton = narrowClear.Controls!.Value;
        Check(HeaderlessChromeLayout.IsRegionClear(oldButton, 400, 600, empty), "fresh observed blank target permits a native action");
        Check(!HeaderlessChromeLayout.IsRegionClear(oldButton, 400, 600, mobileOccupied),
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
            var backdrop = new LinearGradientBrush(Color.FromRgb(244, 178, 139), Color.FromRgb(194, 208, 209), 0);
            var root = new Grid { Width = width, Height = 64, Background = backdrop };
            var expectedInset = layout.ReserveCaption ? HeaderlessChromeLayout.CaptionHeight : 0;
            var webpage = new Border { Background = backdrop, Margin = new Thickness(0, expectedInset, 0, 0) };
            root.Children.Add(webpage);
            root.Measure(new Size(width, 64)); root.Arrange(new Rect(0, 0, width, 64)); root.UpdateLayout();
            var background = Render(root, dpi);
            root.Children.Add(controls);
            root.Measure(new Size(width, 64)); root.Arrange(new Rect(0, 0, width, 64)); root.UpdateLayout();
            Check(webpage.TranslatePoint(new Point(), root).Y == expectedInset && webpage.ActualHeight == 64 - expectedInset,
                name + " uses the measured page inset at " + dpi + " DPI");
            var buttonGroup = controls.Children.OfType<StackPanel>().Single();
            Check(buttonGroup.TranslatePoint(new Point(buttonGroup.ActualWidth, 0), root) == new Point(width - HeaderlessChromeLayout.RightInset,
                HeaderlessChromeLayout.Edge), name + " anchors the rendered WPF group to the window right at " + dpi + " DPI");
            Check(controls.Background is null && controls.Children.Count == 2, name + " adds no caption/brand/status surface at " + dpi + " DPI");
            var bitmap = Render(root, dpi);
            foreach (var button in buttonGroup.Children.OfType<Button>())
            {
                var bounds = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));
                Check(button.Focusable && VisualTreeHelper.HitTest(controls, new Point(bounds.Left + 2, bounds.Top + 2))?.VisualHit is DependencyObject target &&
                    (target == button || button.IsAncestorOf(target)), name + " keeps the full button hit area at " + dpi + " DPI");
                if (!SystemParameters.HighContrast)
                    Check(OnlyGlyphChanged(background, bitmap, bounds, dpi / 96), name + " draws only the idle glyph over the glass at " + dpi + " DPI");
            }
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(args[0], $"offscreen-controls-only-{name}-{dpi}.png")); encoder.Save(file);
        }
        File.WriteAllText(Path.Combine(args[0], "geometry-script.js"), HeaderlessPageGeometry.Read);
        File.WriteAllText(Path.Combine(args[0], "headerless-checks.json"), JsonSerializer.Serialize(new
        {
            passed = checks.Count, checks, nativeWindowCreated = false, webViewCreated = false,
            scope = "Pure layout policy and actual WPF controls rendered offscreen at three DPI settings."
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"PASS {checks.Count} checks; actual controls rendered without Window/HWND/WebView creation.");
        return 0;
    }

    private static RenderTargetBitmap Render(FrameworkElement root, double dpi)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi / 96),
            (int)Math.Ceiling(root.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(root);
        return bitmap;
    }

    private static bool RoundedOutline(Control control)
    {
        control.ApplyTemplate();
        return VisualTreeHelper.GetChildrenCount(control) > 0 && VisualTreeHelper.GetChild(control, 0) is Border
            { CornerRadius.TopLeft: > 0, BorderThickness.Left: > 0, BorderBrush: not null };
    }

    private static bool OnlyGlyphChanged(BitmapSource background, BitmapSource caption, Rect button, double scale)
    {
        var left = (int)Math.Ceiling(button.Left * scale);
        var top = (int)Math.Ceiling(button.Top * scale);
        var box = new Int32Rect(left, top, (int)Math.Floor(button.Right * scale) - left, (int)Math.Floor(button.Bottom * scale) - top);
        var baseline = new int[box.Width * box.Height];
        var rendered = new int[baseline.Length];
        background.CopyPixels(box, baseline, box.Width * 4, 0);
        caption.CopyPixels(box, rendered, box.Width * 4, 0);
        var centerX = (button.Left + button.Width / 2) * scale;
        var centerY = (button.Top + button.Height / 2) * scale;
        var visibleGlyph = false;
        for (var i = 0; i < rendered.Length; i++)
        {
            if (baseline[i] == rendered[i]) continue;
            if (Math.Abs(left + i % box.Width + 0.5 - centerX) > 10 * scale ||
                Math.Abs(top + i / box.Width + 0.5 - centerY) > 10 * scale) return false;
            // The neutral glyph must have a visible stroke on the tinted background.
            visibleGlyph |= Math.Abs((baseline[i] & 255) - (rendered[i] & 255)) >= 40;
        }
        return visibleGlyph;
    }
}
