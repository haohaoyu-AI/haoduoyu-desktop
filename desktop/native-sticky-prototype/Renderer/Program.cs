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
        Render(args[0], "pending-400x650.png", 400, 650, completed: false, contrast: false);
        Render(args[0], "completed-400x650.png", 400, 650, completed: true, contrast: false);
        Render(args[0], "narrow-300x420.png", 300, 420, completed: false, contrast: false);
        Render(args[0], "high-contrast-400x650.png", 400, 650, completed: false, contrast: true);
        Console.WriteLine("PASS four synthetic offscreen WPF renders; no visible window, Window.Show, wallpaper, database or network.");
        return 0;
    }
    private static int CheckDwm()
    {
        var model = new StickyViewModel(new LocalTodoClient(new PreviewTransport()), new DateOnly(2026, 11, 11), syntheticPreview: true);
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
        var model = new StickyViewModel(new LocalTodoClient(new PreviewTransport()), new DateOnly(2026, 11, 11), syntheticPreview: true);
        model.RefreshAsync().GetAwaiter().GetResult();
        model.ShowCompleted = completed;
        var view = new GlassTodoView(model) { Width = width, Height = height };
        if (completed) view.FindName("CompletedTab").As<System.Windows.Controls.RadioButton>().IsChecked = true;
        view.SetSurface(acrylic: false, highContrast: contrast);
        view.Measure(new Size(width, height)); view.Arrange(new Rect(0, 0, width, height)); view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write);
        encoder.Save(file);
    }
    private static T As<T>(this object value) => (T)value;
    private sealed class PreviewTransport : ILocalTodoTransport
    {
        public string WorkspaceToken => "synthetic-render-only";
        public Task<JsonElement> CallAsync(string path, string method, JsonElement? body, CancellationToken cancellation)
        {
            if (method != "GET" || path != "/todos?date=2026-11-11") throw new InvalidOperationException("This preview transport is read-only.");
            return Task.FromResult(JsonSerializer.SerializeToElement(new {
                date = "2026-11-11", today = "2026-11-11",
                items = new[] {
                    Row("1", "整理今天的阅读笔记", false, "把值得留下的想法记下来"),
                    Row("2", "给桌上的绿植浇水", false, ""),
                    Row("3", "傍晚留半小时散步，顺便看看街角的新书店", false, ""),
                    Row("4", "完成晨间拉伸", true, "")
                }
            }));
        }
        private static object Row(string id, string text, bool completed, string note) => new {
            id = "81000000-0000-4000-8000-00000000000" + id,
            date = "2026-11-11", text, completed, version = 1, deleted_at = (string?)null, note
        };
    }
}
