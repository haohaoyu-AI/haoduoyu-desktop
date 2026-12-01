using System.IO;
using System.Windows;
using System.Windows.Controls;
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
                saved = text; return Task.FromResult(true);
            }, _ => true, Key.Space);
#pragma warning disable WPF0001 // ThemeMode is available in the pinned .NET 10 desktop runtime.
            window.ThemeMode = theme == "light" ? ThemeMode.Light : ThemeMode.Dark;
#pragma warning restore WPF0001
            window.ShowEditor(theme == "dark");
            var panel = (StackPanel)window.Content;
            var input = panel.Children.OfType<TextBox>().Single();
            input.Text = "把访谈中的三个问题整理出来";
            var composition = new TextComposition(InputManager.Current, input, "把");
            input.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputStartEvent });
            input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), Environment.TickCount, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            if (saved is not null || !window.IsVisible) throw new Exception("Composition Enter saved too early.");
            input.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
            var width = (int)Math.Ceiling(panel.ActualWidth) + 44;
            var height = (int)Math.Ceiling(panel.ActualHeight) + 44;
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen()) {
                drawing.DrawRectangle(window.Background, null, new Rect(0,0,width,height));
                drawing.DrawRectangle(new VisualBrush(panel), null, new Rect(22,22,panel.ActualWidth,panel.ActualHeight));
            }
            var bmp = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            bmp.Render(visual);
            var dir = Directory.CreateDirectory(Path.Combine(args[0],theme));
            using var file = File.Create(Path.Combine(dir.FullName,"quick-capture.png"));
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp)); png.Save(file);
            panel.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (saved != "把访谈中的三个问题整理出来" || window.IsVisible) throw new Exception("Save did not commit and hide the capture window.");
            window.Shutdown();
        }
        app.Shutdown();
    }
}
