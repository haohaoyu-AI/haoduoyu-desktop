using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Haoduoyu.OriginalUi;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var theme in new[] { "light", "dark" }) {
            string? saved = null;
            var window = new QuickCaptureWindow((kind, text, id, day) => {
                saved = kind + ":" + text; return Task.FromResult(true);
            });
            window.ShowEditor(theme == "dark");
            var input = window.Input;
            void Press(Key key) => input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
                Environment.TickCount,key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            input.Text = "把访谈中的三个问题整理出来";
            var composition = new TextComposition(InputManager.Current, input, "把");
            input.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputStartEvent });
            Press(Key.Enter); Press(Key.Tab);
            if (saved is not null || !window.IsVisible || window.KindLabel.Text != "待办") throw new Exception("IME composition was interrupted.");
            input.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
            var surface = window.Surface;
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth),(int)Math.Ceiling(surface.ActualHeight),96,96,PixelFormats.Pbgra32);
            bmp.Render(surface);
            var dir = Directory.CreateDirectory(Path.Combine(args[0],theme));
            using var file = File.Create(Path.Combine(dir.FullName,"quick-capture.png"));
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp)); png.Save(file);
            Press(Key.Tab); Press(Key.Escape);
            if(window.IsVisible || saved is not null) throw new Exception("Escape did not retain the draft.");
            window.ShowEditor(theme == "dark"); Press(Key.Enter);
            if (saved != "note:把访谈中的三个问题整理出来" || window.IsVisible) throw new Exception("Tab/Enter did not save the selected type.");
            window.Shutdown();
        }
        app.Shutdown();
    }
}
