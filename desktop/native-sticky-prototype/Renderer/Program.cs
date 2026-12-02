using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Haoduoyu.NativeSticky;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--check-dwm"]) return CheckDwm();
        if (args.Length != 1 || !Path.IsPathFullyQualified(args[0])) throw new ArgumentException("Provide a fresh absolute output directory.");
        if (Directory.Exists(args[0])) throw new IOException("Output directory already exists; nothing overwritten.");
        Directory.CreateDirectory(args[0]);
        foreach (var name in new[] { "light", "dark", "hover", "note", "count", "contrast" })
            Render(args[0], name, 356, name=="count" ? 365 : 456, completed: false, contrast: name == "contrast");
        return 0;
    }
    private static int CheckDwm()
    {
        var model = new StickyViewModel(new LocalTodoClient(new PreviewTransport()), new DateOnly(2026, 12, 2), syntheticPreview: true);
        var foreground = GetForegroundWindow();
        var window = new GlassTodoWindow(model) { ShowInTaskbar = false, ShowActivated = false };
        try
        {
            var handle = new WindowInteropHelper(window).EnsureHandle();
            var visible = IsWindowVisible(handle) || window.IsVisible;
            var result = DwmGetWindowAttribute(handle, 38, out var backdrop, sizeof(int));
            Console.WriteLine(JsonSerializer.Serialize(new { supported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621),
                highContrast = SystemParameters.HighContrast, windowVisible = visible, foregroundIsTestWindow = GetForegroundWindow() == handle,
                foregroundUnchanged = GetForegroundWindow() == foreground, window.AcrylicRequestAccepted, backdropReadResult = result, backdrop }));
            if (visible || GetForegroundWindow() == handle || window.AcrylicRequestAccepted && (result != 0 || backdrop != 3))
                return 1;
            return 0;
        }
        finally { window.Close(); }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    private static void Render(string directory, string name, int width, int height, bool completed, bool contrast)
    {
        var model = new StickyViewModel(new LocalTodoClient(new PreviewTransport()), new DateOnly(2026, 12, 2), syntheticPreview: true);
        model.RefreshAsync().GetAwaiter().GetResult();
        model.ShowCompleted = completed;
        var view = new GlassTodoView(model) { Width = width, Height = height };
        if (completed) view.FindName("CompletedTab").As<System.Windows.Controls.RadioButton>().IsChecked = true;
        view.SetSurface(acrylic: true, highContrast: contrast, dark: name == "dark");
        view.SetNoteMode(name == "note");
        view.SyncPin(name == "count");
        if (name=="note") {
            var labels=(System.Windows.Controls.ListBox)view.FindName("Labels");
            labels.ItemsSource=new[]{"散步","灵感"}; labels.SelectedIndex=0;
        }
        var scene = new System.Windows.Controls.Grid { Width = width+100, Height = height+80 };
        var sky = new LinearGradientBrush { StartPoint=new Point(0,0), EndPoint=new Point(.65,1) };
        sky.GradientStops.Add(new GradientStop(Color.FromRgb(66,113,132),0));
        sky.GradientStops.Add(new GradientStop(Color.FromRgb(171,201,181),.47));
        sky.GradientStops.Add(new GradientStop(Color.FromRgb(236,194,157),.73));
        sky.GradientStops.Add(new GradientStop(Color.FromRgb(88,128,126),1));
        scene.Background = sky;
        view.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius=22, ShadowDepth=4, Opacity=.25 };
        scene.Children.Add(view);
        width+=100; height+=80;
        scene.Measure(new Size(width, height)); scene.Arrange(new Rect(0, 0, width, height)); scene.UpdateLayout();
        RenderTargetBitmap Paint()
        {
            var frame=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            frame.Render(scene);
            return frame;
        }
        var bitmap=Paint();
        if (name == "hover") {
            var rows=(System.Windows.Controls.ItemsControl)view.FindName("TodoRows");
            var item=(System.Windows.Controls.ContentPresenter)rows.ItemContainerGenerator.ContainerFromIndex(0);
            var row=(System.Windows.Controls.Border)item.ContentTemplate.FindName("RowHighlight",item);
            row.Background=(Brush)view.Resources["InputBrush"];
            var hint=(FrameworkElement)item.ContentTemplate.FindName("OpenHint",item);
            hint.Visibility=Visibility.Visible;
            scene.UpdateLayout(); bitmap=Paint();
        }
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = new FileStream(Path.Combine(directory, name+".png"), FileMode.CreateNew, FileAccess.Write);
        encoder.Save(file);
    }
    private static T As<T>(this object value) => (T)value;
    private sealed class PreviewTransport : ILocalTodoTransport
    {
        public string WorkspaceToken => "synthetic-render-only";
        public Task<JsonElement> CallAsync(string path, string method, JsonElement? body, CancellationToken cancellation)
        {
            if (method != "GET" || path != "/todos?date=2026-12-02") throw new InvalidOperationException("This preview transport is read-only.");
            return Task.FromResult(JsonSerializer.SerializeToElement(new {
                date = "2026-12-02", today = "2026-12-02",
                items = new[] {
                    Row("1", "整理今天的阅读笔记", false, "把值得留下的想法记下来"),
                    Row("2", "给桌上的绿植浇水", false, "2/∞ 次"),
                    Row("3", "傍晚留半小时散步，顺便看看街角的新书店", false, ""),
                    Row("4", "完成晨间拉伸", true, "")
                }
            }));
        }
        private static object Row(string id, string text, bool completed, string note) => new {
            id = "81000000-0000-4000-8000-00000000000" + id,
            date = "2026-12-02", text, completed, version = 1, deleted_at = (string?)null, note
        };
    }
}
