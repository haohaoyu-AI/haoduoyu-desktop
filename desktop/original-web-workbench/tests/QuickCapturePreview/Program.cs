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
            var clicks=0;
            var rows=new[]{"核对本周复盘指标","整理十二月的阅读笔记","安排明天的访谈","汇总本周的讨论记录","读完采访稿"}.Select((t,i)=>
                new TrayRow(Guid.NewGuid().ToString(),t,1,i==3,"todo","2026-12-01")).ToArray();
            using var menu=TrayMenu.Build(new TraySnapshot("2026-12-01",7,rows,[]),r=>{if(r==rows[0])clicks++;},()=>{},()=>{});
            menu.Show(10,10);
            using(var frame=new System.Drawing.Bitmap(menu.Width,menu.Height)){
                menu.DrawToBitmap(frame,new System.Drawing.Rectangle(0,0,menu.Width,menu.Height));
                frame.Save(Path.Combine(dir.FullName,"tray.png"),System.Drawing.Imaging.ImageFormat.Png);
            }
            menu.Items[1].PerformClick();
            if(clicks!=1||menu.Items[6].Text!="还有 2 项…")throw new Exception("Tray rows or count differ");
            menu.Close();
            foreach(var kind in new[]{"todo","work"}){
                var toast=NotificationContent.Create("haoduoyudesktoppreview",rows[0] with {Kind=kind, Text="合成通知样例"},Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
                var actions=toast.Descendants("action").Select(x=>(string?)x.Attribute("content")).ToArray();
                if(!actions.SequenceEqual(new[]{kind=="work"?"查看":"完成","稍后 15 分钟"}))throw new Exception("Wrong toast actions");
                var longText=NotificationContent.Create("sample",rows[0] with {Text="采访\u0001"+new string('长',300)},Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
                var clipped=longText.Descendants("text").Last().Value;
                if(clipped.Length>225||clipped.Contains('\u0001')||!clipped.EndsWith('…'))throw new Exception("Toast preview must be bounded and XML-safe");
                toast.Save(Path.Combine(dir.FullName,"toast-"+kind+".xml"));
            }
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
