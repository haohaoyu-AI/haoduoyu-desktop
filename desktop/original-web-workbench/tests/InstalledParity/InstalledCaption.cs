using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Haoduoyu.OriginalUi;
using Microsoft.Web.WebView2.Wpf;

internal static class InstalledCaption
{
    private sealed record Layout(double ClientWidth, double Top, double RightMargin, double FirstButtonX,
        double ButtonWidth, double ButtonHeight, double BrowserTop, double PixelsPerDip);

    internal static async Task CheckDrawerAsync(OriginalUiWindow window, string evidence)
    {
        var root = (Grid)window.Content;
        var browser = root.Children.OfType<DockPanel>().Single().Children.OfType<WebView2CompositionControl>().Single();
        double BrowserTop() => browser.TranslatePoint(new Point(), root).Y;
        await NativeTodoRestoreFlow.WaitUntil(() => BrowserTop() >= 24);
        var handle = new WindowInteropHelper(window).Handle;
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        var split = JsonSerializer.Deserialize<double>(await window.Core.ExecuteScriptAsync(
            "document.querySelector('.review-drawer[role=dialog]').getBoundingClientRect().left / innerWidth"));
        if (split is <= 0.05 or >= 0.95) throw new InvalidDataException("The proof requires both drawer surfaces in view.");
        var positions = new[] { split / 2, split - 0.02, split + 0.02, (1 + split) / 2 };
        while (true)
        {
            var response = await window.Core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot",
                """{"format":"png","fromSurface":true}""");
            using var data = JsonDocument.Parse(response);
            using var png = new MemoryStream(data.RootElement.GetProperty("data").GetBytesFromBase64());
            var web = new FormatConvertedBitmap(BitmapFrame.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
            var (image, origin) = WindowControls.CaptureFrame(handle);
            var frame = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            Color Sample(double x, double y)
            {
                var p = root.PointToScreen(new Point(x, y)) - origin;
                return Pixel(frame, p.X, p.Y);
            }
            var surfaceTop = BrowserTop();
            var samples = positions.Select(fraction =>
            {
                var x = root.ActualWidth * fraction;
                return (native: Sample(x, surfaceTop / 2), webpage: Sample(x, surfaceTop + 3),
                    reference: Pixel(web, fraction * web.PixelWidth, 3 * web.PixelHeight / browser.ActualHeight));
            }).ToArray();
            // Match the drawer's actual vertical edge in the renderer and in the composed HWND.
            // A blank surface or a stale frame of the gradient behind the closed drawer must fail.
            if (surfaceTop >= 24 && Difference(samples[1].reference, samples[2].reference) >= 30 &&
                samples.All(s => Difference(s.webpage, s.reference) <= 12 && Difference(s.native, s.webpage) <= 16))
            {
                WindowControls.SaveFrame(image, Path.Combine(evidence, "installed-article-caption.png"));
                Console.WriteLine("PASS the installed reserved caption continues the drawer and dimmed webpage across its top edge");
                return;
            }
            if (deadline.Elapsed >= TimeSpan.FromSeconds(10))
            {
                WindowControls.SaveFrame(image, Path.Combine(evidence, $"caption-failure-{Guid.NewGuid():N}.png"));
                throw new InvalidDataException("Caption does not continue both article drawer surfaces: " + string.Join(", ", samples));
            }
            await Task.Delay(200);
        }
        static int Difference(Color a, Color b) =>
            Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
        static Color Pixel(BitmapSource bitmap, double x, double y)
        {
            var bytes = new byte[4];
            bitmap.CopyPixels(new Int32Rect((int)Math.Round(x), (int)Math.Round(y), 1, 1), bytes, 4, 0);
            return Color.FromRgb(bytes[2], bytes[1], bytes[0]);
        }
    }

    internal static async Task CheckAsync(OriginalUiWindow window, string evidence)
    {
        var samples = new Dictionary<string, Layout>();
        var root = (FrameworkElement)window.Content;
        var browser = ((Grid)root).Children.OfType<DockPanel>().Single().Children.OfType<WebView2CompositionControl>().Single();
        async Task<Button[]> Measure(string scenario)
        {
            var expected = new[] { "最小化", window.WindowState == WindowState.Maximized ? "还原" : "最大化", "关闭" };
            Button[] controls = [];
            await NativeTodoRestoreFlow.WaitUntil(() =>
            {
                var buttons = VisualButtons(root).Where(b => b.IsVisible && b.IsEnabled).ToArray();
                controls = expected.SelectMany(name => buttons.Where(b => AutomationProperties.GetName(b) == name)).ToArray();
                if (controls.Length != 3) return false;
                var boxes = controls.Select(b => b.TransformToAncestor(root).TransformBounds(new Rect(b.RenderSize))).ToArray();
                var first = boxes[0];
                var right = root.ActualWidth - boxes[2].Right;
                if (first.Top is < 0 or > 16 || right is < 0 or > 28 || first.Left < root.ActualWidth * 0.5) return false;
                if (boxes.Any(box => box.Width < 40 || box.Height < 24 || Math.Abs(box.Top - first.Top) > 1) ||
                    Math.Abs(boxes[1].Left - boxes[0].Right) > 1 || Math.Abs(boxes[2].Left - boxes[1].Right) > 1) return false;
                var browserTop = browser.TranslatePoint(new Point(), root).Y;
                if (scenario == "review" && root.ActualWidth >= 900 && Math.Abs(browserTop) > 1) return false;
                samples[scenario] = new(root.ActualWidth, first.Top, right, first.Left, first.Width, first.Height, browserTop,
                    VisualTreeHelper.GetDpi(root).PixelsPerDip);
                return true;
            });
            return controls;
        }
        var normal = await Measure("review");
        Invoke(normal[1]);
        await NativeTodoRestoreFlow.WaitUntil(() => window.WindowState == WindowState.Maximized);
        var maximized = await Measure("maximized");
        Invoke(maximized[1]);
        await NativeTodoRestoreFlow.WaitUntil(() => window.WindowState == WindowState.Normal);
        var restored = await Measure("restored");
        Invoke(restored[0]);
        await NativeTodoRestoreFlow.WaitUntil(() => window.WindowState == WindowState.Minimized);
        SystemCommands.RestoreWindow(window);
        await NativeTodoRestoreFlow.WaitUntil(() => window.WindowState == WindowState.Normal);
        window.Width = Math.Max(680, window.MinWidth);
        await NativeTodoRestoreFlow.WaitUntil(() => root.ActualWidth <= window.Width + 1 && root.ActualWidth > 0);
        await Measure("narrow");
        await window.Core.ExecuteScriptAsync("document.querySelector('[data-nav=settings]').click()");
        await NativeTodoRestoreFlow.WaitUntil(() => new Uri(window.Core.Source).Query.Contains("page=settings"));
        var narrow = await Measure("narrow-settings");
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        Invoke(narrow[2]);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await File.WriteAllTextAsync(Path.Combine(evidence, "installed-window-controls.json"),
            JsonSerializer.Serialize(samples, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void Invoke(Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    private static IEnumerable<Button> VisualButtons(DependencyObject root)
    {
        if (root is Button button) yield return button;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var nested in VisualButtons(VisualTreeHelper.GetChild(root, i))) yield return nested;
    }
}
