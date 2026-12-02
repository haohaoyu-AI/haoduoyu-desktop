using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Haoduoyu.NativeSticky.Mockups;

/// <summary>
/// Renders the 3.5 widget layout candidates with real WPF layout and text, on a synthetic wallpaper.
/// The glass is simulated (blurred wallpaper + Desktop Acrylic-like luminosity + noise); real
/// translucency comes from Windows 11 DWM. Synthetic data only.
/// </summary>
internal static class Program
{
    private const double Scale = 2;   // 192 DPI, like a 200% display
    private const double Pad = 96;    // wallpaper overscan so the blur never fades inside the scene
    private const double Margin = 56; // wallpaper around a 336 x 448 widget: 448 x 560 scenes
    private static readonly string XamlDir = System.IO.Path.Combine(AppContext.BaseDirectory, "Xaml");
    private static readonly FontFamily Ui = new("Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static readonly (string Key, string Name, string Blurb)[] Versions =
    [
        ("A", "分段标签", "两段对等的胶囊标签；行高 32；输入框单独一块。最接近参考图的节奏。"),
        ("B", "轻标签", "文字标签 + 赤陶短线；行高 28；输入行贴底、不加框。最紧凑，一屏看得最多。"),
        ("C", "纸卡", "日期留在玻璃上，标签、列表、输入收进一张浅色纸卡，行间细线。层次最清楚。"),
    ];

    private enum Overlay { None, Menu, StatusTip }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1 || !System.IO.Path.IsPathFullyQualified(args[0]))
            throw new ArgumentException("Provide a fresh absolute output directory.");
        var output = args[0];
        if (Directory.Exists(output)) throw new IOException("Output directory already exists; nothing overwritten.");
        Directory.CreateDirectory(output);

        var comparison = new List<(string Caption, BitmapSource Image)> { ("3.4 现在", RenderCurrent()) };
        foreach (var (key, name, blurb) in Versions)
        {
            var prefix = key + "-" + name + "-";
            var lightTodo = RenderWidget(key, MockState.Todo(), dark: false);
            var lightNote = RenderWidget(key, MockState.Note(), dark: false);
            var darkTodo = RenderWidget(key, MockState.DarkTodo(), dark: true);
            var capsules = RenderCapsules(key);
            var menu = RenderWidget(key, MockState.Todo(), dark: false, Overlay.Menu);
            var status = RenderWidget(key, MockState.OfflineTodo(), dark: false, Overlay.StatusTip);
            Save(output, prefix + "1-浅色-待办.png", lightTodo);
            Save(output, prefix + "2-浅色-碎碎念.png", lightNote);
            Save(output, prefix + "3-深色-待办.png", darkTodo);
            Save(output, prefix + "4-收起胶囊.png", capsules);
            Save(output, prefix + "5-更多菜单.png", menu);
            Save(output, prefix + "6-离线图标悬停.png", status);
            Save(output, "总览-" + key + "-" + name + ".png", Sheet(key + " · " + name, blurb,
            [
                ("浅色 · 待办", lightTodo), ("浅色 · 碎碎念", lightNote), ("深色 · 待办（置顶，已完成展开）", darkTodo),
                ("收起后的胶囊（上浅下深）", capsules), ("“⋯”菜单", menu), ("离线时的小图标，悬停才出说明", status),
            ], columns: 3));
            comparison.Add((key + " · " + name, lightTodo));
        }
        Save(output, "对比-3.4与三个版本.png", Sheet("同一份待办、同一比例",
            "最左是现在的 3.4 挂件，其余是三个新版本。毛玻璃为模拟效果，真机透色以 Windows 11 为准。", comparison, columns: 4));
        return 0;
    }

    private static BitmapSource RenderWidget(string key, MockState state, bool dark, Overlay overlay = Overlay.None)
    {
        var widget = Load(key + ".xaml", dark);
        widget.DataContext = state;
        var size = Measure(widget);
        var scene = Scene(size.Width + Margin * 2, size.Height + Margin * 2, dark, out var wall);
        AddGlass(scene, wall, new Rect(Margin, Margin, size.Width, size.Height), 8, dark, widget);
        Layout(scene);
        if (overlay == Overlay.Menu) AddMenu(scene, wall, widget, dark);
        if (overlay == Overlay.StatusTip) AddTip(scene, widget, dark, "离线：改动先存在本机，联网后自动同步");
        return Snapshot(scene);
    }

    private static BitmapSource RenderCapsules(string key)
    {
        var stack = new StackPanel();
        foreach (var dark in new[] { false, true })
        {
            var capsule = Load(key + ".Capsule.xaml", dark);
            capsule.DataContext = MockState.Todo();
            var size = Measure(capsule);
            var scene = Scene(448, 140, dark, out var wall);
            // Collapsing keeps the widget's top-right corner, where the "—" button was clicked.
            AddGlass(scene, wall, new Rect(448 - Margin - size.Width, 54, size.Width, size.Height), 8, dark, capsule);
            AddCursor(scene, new Point(448 - Margin - 12, 54 + size.Height / 2 + 3));
            stack.Children.Add(scene);
        }
        Measure(stack);
        return Snapshot(stack);
    }

    /// <summary>The 3.4.0-preview widget, rendered from the shipped view with the same synthetic todos.</summary>
    private static BitmapSource RenderCurrent()
    {
        var model = new StickyViewModel(new LocalTodoClient(new CurrentTransport()), new DateOnly(2026, 12, 2), syntheticPreview: true);
        model.RefreshAsync().GetAwaiter().GetResult();
        var view = new GlassTodoView(model) { Width = 356, Height = 456 };
        view.SetSurface(acrylic: true, highContrast: false, dark: false);
        var scene = Scene(448, 560, false, out var wall);
        AddGlass(scene, wall, new Rect((448 - 356) / 2.0, (560 - 456) / 2.0, 356, 456), 18, false, view);
        return Snapshot(scene);
    }

    private static FrameworkElement Load(string file, bool dark)
    {
        using var stream = File.OpenRead(System.IO.Path.Combine(XamlDir, file));
        var root = (FrameworkElement)XamlReader.Load(stream);
        root.Resources.MergedDictionaries.Add(Theme(dark));
        return root;
    }

    private static ResourceDictionary Theme(bool dark)
    {
        using var stream = File.OpenRead(System.IO.Path.Combine(XamlDir, dark ? "Theme.Dark.xaml" : "Theme.Light.xaml"));
        return (ResourceDictionary)XamlReader.Load(stream);
    }

    private static Brush B(ResourceDictionary theme, string key) => theme[key] as Brush ?? throw new KeyNotFoundException(key);

    private sealed record Wall(BitmapSource Sharp, BitmapSource Blurred);

    private static Canvas Scene(double width, double height, bool dark, out Wall wall)
    {
        wall = MakeWall(width, height, dark);
        return new Canvas
        {
            Width = width, Height = height, ClipToBounds = true, UseLayoutRounding = true,
            Background = new ImageBrush(wall.Sharp)
            {
                Viewbox = new Rect(Pad, Pad, width, height), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill,
            },
        };
    }

    private static Wall MakeWall(double width, double height, bool dark)
    {
        var w = width + Pad * 2;
        var h = height + Pad * 2;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var sky = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            var stops = dark
                ? new[] { (0.0, "#0E1826"), (0.55, "#1D2133"), (1.0, "#2A1E29") }
                : new[] { (0.0, "#86A9C6"), (0.55, "#E9C9B5"), (1.0, "#F0B79C") };
            foreach (var (offset, color) in stops) sky.GradientStops.Add(new GradientStop(C(color), offset));
            dc.DrawRectangle(sky, null, new Rect(0, 0, w, h));
            var blobs = dark
                ? new[] { (.10, .12, .45, "#2C5B70"), (.88, .30, .40, "#5A3550"), (.30, .88, .42, "#1C4A44"), (.92, .92, .26, "#7A4632") }
                : new[] { (.05, .05, .45, "#5C86B0"), (.88, .25, .40, "#E79A80"), (.45, .50, .33, "#F4D7B5"), (.10, .82, .42, "#9CC2AC") };
            foreach (var (x, y, r, hex) in blobs)
            {
                var color = C(hex);
                var radius = r * Math.Max(w, h);
                dc.DrawEllipse(new RadialGradientBrush(color, Color.FromArgb(0, color.R, color.G, color.B)), null, new Point(x * w, y * h), radius, radius);
            }
            // A sun and three crisp ribbons give the glass something to blur.
            dc.DrawEllipse(new SolidColorBrush(C(dark ? "#E6D6B2" : "#FFF4E2")) { Opacity = dark ? .5 : .9 }, null, new Point(.80 * w, .18 * h), 30, 30);
            dc.DrawGeometry(new SolidColorBrush(C(dark ? "#5E3B4E" : "#F2B59A")) { Opacity = .75 }, null, Ribbon(w, h, .50, .40, .62));
            dc.DrawGeometry(new SolidColorBrush(C(dark ? "#1E4A4A" : "#7FAF98")) { Opacity = .8 }, null, Ribbon(w, h, .68, .60, .80));
            dc.DrawGeometry(new SolidColorBrush(C(dark ? "#122C3C" : "#4F7F95")) { Opacity = .85 }, null, Ribbon(w, h, .84, .80, .92));
        }
        var sharp = new RenderTargetBitmap(Px(w, Scale), Px(h, Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        sharp.Render(visual);
        sharp.Freeze();
        var image = new Image
        {
            Source = sharp, Width = w, Height = h, Stretch = Stretch.Fill,
            Effect = new BlurEffect { Radius = 56, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality },
        };
        var host = new Grid { Width = w, Height = h };
        host.Children.Add(image);
        host.Measure(new Size(w, h));
        host.Arrange(new Rect(0, 0, w, h));
        host.UpdateLayout();
        var blurred = new RenderTargetBitmap(Px(w, 1), Px(h, 1), 96, 96, PixelFormats.Pbgra32);
        blurred.Render(host);
        blurred.Freeze();
        return new Wall(sharp, blurred);
    }

    private static Geometry Ribbon(double w, double h, double left, double middle, double right)
    {
        var figure = new PathFigure { StartPoint = new Point(0, left * h), IsClosed = true };
        figure.Segments.Add(new BezierSegment(new Point(w * .32, (middle - .12) * h), new Point(w * .62, (middle + .10) * h), new Point(w, right * h), true));
        figure.Segments.Add(new LineSegment(new Point(w, h), false));
        figure.Segments.Add(new LineSegment(new Point(0, h), false));
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>A window on the wallpaper: system-like shadow, blurred backdrop, acrylic luminosity and noise, then the content.</summary>
    private static void AddGlass(Canvas scene, Wall wall, Rect rect, double radius, bool dark, FrameworkElement content)
    {
        foreach (var (blur, depth, opacity) in new[] { (44.0, 14.0, dark ? .5 : .22), (10.0, 2.0, dark ? .4 : .14) })
        {
            var shadow = new Border
            {
                Width = rect.Width, Height = rect.Height, CornerRadius = new CornerRadius(radius),
                Background = new SolidColorBrush(C(dark ? "#20262A" : "#E7E1DA")),
                Effect = new DropShadowEffect { BlurRadius = blur, ShadowDepth = depth, Direction = 270, Opacity = opacity, Color = Colors.Black, RenderingBias = RenderingBias.Quality },
            };
            Place(scene, shadow, rect.X, rect.Y);
        }
        var glass = new Grid
        {
            Width = rect.Width, Height = rect.Height,
            Clip = new RectangleGeometry(new Rect(0, 0, rect.Width, rect.Height), radius, radius),
        };
        glass.Children.Add(new Border
        {
            Background = new ImageBrush(wall.Blurred)
            {
                Viewbox = new Rect(rect.X + Pad, rect.Y + Pad, rect.Width, rect.Height), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill,
            },
        });
        glass.Children.Add(new Border { Background = new SolidColorBrush(dark ? Color.FromArgb(150, 30, 32, 34) : Color.FromArgb(150, 250, 249, 248)) });
        glass.Children.Add(new Border { Background = Noise(dark) });
        glass.Children.Add(content);
        Place(scene, glass, rect.X, rect.Y);
    }

    private static ImageBrush Noise(bool dark)
    {
        const int size = 128;
        var random = new Random(7);
        var pixels = new byte[size * size * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var alpha = dark ? 10 : 7;
            var value = (byte)(random.Next(256) * alpha / 255);
            pixels[i] = value; pixels[i + 1] = value; pixels[i + 2] = value; pixels[i + 3] = (byte)alpha;
        }
        var bitmap = BitmapSource.Create(size, size, 96 * Scale, 96 * Scale, PixelFormats.Pbgra32, null, pixels, size * 4);
        bitmap.Freeze();
        return new ImageBrush(bitmap) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, size / Scale, size / Scale), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
    }

    private static void AddMenu(Canvas scene, Wall wall, FrameworkElement widget, bool dark)
    {
        var theme = Theme(dark);
        var anchor = widget.FindName("MoreButton") as FrameworkElement ?? throw new InvalidOperationException("MoreButton");
        var corner = anchor.TransformToAncestor(scene).Transform(new Point(anchor.ActualWidth, anchor.ActualHeight));
        var items = new StackPanel { Margin = new Thickness(4) };
        items.Children.Add(MenuItem("跟随系统", check: true, hover: false, theme));
        items.Children.Add(MenuItem("浅色", check: false, hover: false, theme));
        items.Children.Add(MenuItem("深色", check: false, hover: false, theme));
        items.Children.Add(new Border { Height = 1, Margin = new Thickness(8, 4, 8, 4), Background = B(theme, "Divider") });
        var hide = MenuItem("隐藏挂件", check: false, hover: true, theme);
        items.Children.Add(hide);
        var menu = new Border
        {
            Width = 144, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            BorderBrush = B(theme, "GlassEdge"), Background = B(theme, "MenuTint"), Child = items, UseLayoutRounding = true,
        };
        TextElement.SetFontFamily(menu, Ui);
        TextElement.SetFontSize(menu, 13);
        TextElement.SetForeground(menu, B(theme, "Ink"));
        var size = Measure(menu);
        AddGlass(scene, wall, new Rect(corner.X - size.Width + 4, corner.Y + 4, size.Width, size.Height), 8, dark, menu);
        Layout(scene);
        var target = hide.TransformToAncestor(scene).Transform(new Point(56, hide.ActualHeight / 2));
        AddCursor(scene, target);
    }

    private static FrameworkElement MenuItem(string text, bool check, bool hover, ResourceDictionary theme)
    {
        var row = new Grid { Height = 28 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        if (hover) row.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = B(theme, "Track") });
        if (hover) Grid.SetColumnSpan(row.Children[0], 2);
        if (check)
            row.Children.Add(new TextBlock
            {
                Text = "", FontFamily = Icons, FontSize = 11, Foreground = B(theme, "Accent"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        return row;
    }

    private static void AddTip(Canvas scene, FrameworkElement widget, bool dark, string text)
    {
        var theme = Theme(dark);
        var anchor = widget.FindName("StatusIcon") as FrameworkElement ?? throw new InvalidOperationException("StatusIcon");
        var origin = anchor.TransformToAncestor(scene).Transform(new Point(0, anchor.ActualHeight));
        var tip = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 5, 8, 5), BorderThickness = new Thickness(1),
            Background = B(theme, "TipBg"), BorderBrush = B(theme, "TipEdge"), UseLayoutRounding = true,
            Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 3, Direction = 270, Opacity = .16 },
            Child = new TextBlock { Text = text, FontFamily = Ui, FontSize = 12, Foreground = B(theme, "Ink") },
        };
        Place(scene, tip, origin.X - 6, origin.Y + 10);
        AddCursor(scene, new Point(origin.X + anchor.ActualWidth / 2 + 4, origin.Y - anchor.ActualHeight / 2 + 4));
    }

    private static void AddCursor(Canvas scene, Point at)
    {
        var arrow = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M0,0 L0,15.5 L3.8,11.9 L6.6,18.2 L9.1,17.1 L6.4,10.9 L11.6,10.9 Z"),
            Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 1, StrokeLineJoin = PenLineJoin.Round,
            Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Opacity = .3, Direction = 270 },
        };
        Place(scene, arrow, at.X, at.Y);
    }

    private static BitmapSource Sheet(string title, string blurb, IReadOnlyList<(string Caption, BitmapSource Image)> tiles, int columns)
    {
        var root = new StackPanel { Background = new SolidColorBrush(C("#F2EFEB")), UseLayoutRounding = true };
        TextElement.SetFontFamily(root, Ui);
        root.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeights.Light, Foreground = new SolidColorBrush(C("#24323F")), Margin = new Thickness(40, 32, 40, 6) });
        root.Children.Add(new TextBlock { Text = blurb, FontSize = 14, Foreground = new SolidColorBrush(C("#5C6068")), Margin = new Thickness(40, 0, 40, 20) });
        var grid = new WrapPanel { Margin = new Thickness(32, 0, 32, 28), Width = columns * (448 + 16) + 1 };
        foreach (var (caption, image) in tiles)
        {
            var cell = new StackPanel { Margin = new Thickness(8, 0, 8, 20), Width = 448 };
            cell.Children.Add(new Image { Source = image, Width = image.Width, Height = image.Height, HorizontalAlignment = HorizontalAlignment.Left });
            cell.Children.Add(new TextBlock { Text = caption, FontSize = 14, Foreground = new SolidColorBrush(C("#5C6068")), Margin = new Thickness(2, 10, 0, 0) });
            grid.Children.Add(cell);
        }
        root.Children.Add(grid);
        Measure(root);
        return Snapshot(root, 1.5);
    }

    /// <summary>Lets deferred data binding run before text is measured (no window or message loop here).</summary>
    private static void Flush() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));

    private static Size Measure(FrameworkElement element)
    {
        Flush();
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = double.IsNaN(element.Width) ? Math.Ceiling(element.DesiredSize.Width) : element.Width;
        var height = double.IsNaN(element.Height) ? Math.Ceiling(element.DesiredSize.Height) : element.Height;
        element.Width = width;
        element.Height = height;
        return new Size(width, height);
    }

    private static void Layout(FrameworkElement element)
    {
        element.Measure(new Size(element.Width, element.Height));
        element.Arrange(new Rect(0, 0, element.Width, element.Height));
        element.UpdateLayout();
    }

    private static BitmapSource Snapshot(FrameworkElement element, double scale = Scale)
    {
        Flush();
        Layout(element);
        var bitmap = new RenderTargetBitmap(Px(element.Width, scale), Px(element.Height, scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(element);
        bitmap.Freeze();
        return bitmap;
    }

    private static void Place(Canvas canvas, UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        canvas.Children.Add(element);
    }

    private static int Px(double dips, double scale) => (int)Math.Ceiling(dips * scale);
    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static void Save(string directory, string name, BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = new FileStream(System.IO.Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write);
        encoder.Save(file);
    }

    /// <summary>Feeds the shipped 3.4 view the same synthetic todos, read-only.</summary>
    private sealed class CurrentTransport : ILocalTodoTransport
    {
        public string WorkspaceToken => "synthetic-render-only";
        public Task<JsonElement> CallAsync(string path, string method, JsonElement? body, CancellationToken cancellation)
        {
            if (method != "GET" || path != "/todos?date=2026-12-02") throw new InvalidOperationException("This preview transport is read-only.");
            var state = MockState.Todo();
            var rows = state.Pending.Concat(state.Done).Select((row, index) => (object)new
            {
                id = "81000000-0000-4000-8000-00000000000" + (index + 1).ToString(CultureInfo.InvariantCulture),
                date = "2026-12-02", text = row.Text, completed = row.Completed, version = 1, deleted_at = (string?)null,
                note = row.HasCount ? row.Count + " 次" : "",
            }).ToArray();
            return Task.FromResult(JsonSerializer.SerializeToElement(new { date = "2026-12-02", today = "2026-12-02", items = rows }));
        }
    }
}

public sealed class MockTodo
{
    public string Text { get; init; } = "";
    public string Count { get; init; } = "";
    public bool HasCount => Count.Length > 0;
    public bool CanCount { get; init; }
    public bool Completed { get; init; }
    public bool Hover { get; init; }
}

public sealed class MockNote
{
    public string Time { get; init; } = "";
    public string Text { get; init; } = "";
    public bool Work { get; init; }
}

public sealed class MockState
{
    public string DateLabel => "12月2日 周三";
    public string ShortDate => "12/2";
    public bool NoteTab { get; init; }
    public bool DoneExpanded { get; init; }
    public bool Pinned { get; init; }
    public bool Offline { get; init; }
    public bool NoteWork { get; init; }
    public string CategoryLabel => NoteWork ? "工作" : "生活";
    public string Placeholder => NoteTab ? "记一句…" : "待办…";
    public IReadOnlyList<MockTodo> Pending { get; init; } = [];
    public IReadOnlyList<MockTodo> Done { get; init; } = [];
    public IReadOnlyList<MockNote> Notes { get; init; } = [];
    public string PendingCount => Pending.Count.ToString(CultureInfo.InvariantCulture);
    public string DoneCount => Done.Count.ToString(CultureInfo.InvariantCulture);
    public string NoteCount => Notes.Count.ToString(CultureInfo.InvariantCulture);

    private static MockState Base(bool noteTab = false, bool doneExpanded = false, bool pinned = false, bool offline = false) => new()
    {
        NoteTab = noteTab, DoneExpanded = doneExpanded, Pinned = pinned, Offline = offline,
        // With the completed group open, one fewer row keeps the whole list in view (no half-scrolled row).
        Pending = doneExpanded ? PendingRows.Where(row => row.Text != "核对本周的选题清单").ToArray() : PendingRows,
        Done =
        [
            new() { Text = "预约周五的理发", Completed = true },
            new() { Text = "取快递", Completed = true },
        ],
        Notes = NoteRows,
    };

    private static readonly MockTodo[] PendingRows =
        [
            new() { Text = "整理今天的阅读笔记" },
            new() { Text = "给绿植浇水", Count = "2/∞", CanCount = true },
            new() { Text = "回复出版社的邮件" },
            new() { Text = "拉伸十分钟", Count = "1/3", CanCount = true },
            new() { Text = "傍晚散步半小时，顺便看看街角新开的那家书店" },
            new() { Text = "核对本周的选题清单" },
            new() { Text = "喝水", Count = "8/8" },
        ];

    private static readonly MockNote[] NoteRows =
        [
            new() { Time = "08:42", Text = "地铁上读完那篇长文，结构比想象中清楚" },
            new() { Time = "10:15", Text = "选题会：下周先做城市骑行那篇", Work = true },
            new() { Time = "12:30", Text = "新开的面馆味道一般，窗边的光很好" },
            new() { Time = "15:06", Text = "采访提纲第三部分要重写，问题太散，先列关键人物再排顺序", Work = true },
            new() { Time = "17:48", Text = "下班前把桌面清空了" },
        ];

    public static MockState Todo() => Base();
    public static MockState Note() => Base(noteTab: true);
    public static MockState DarkTodo() => Base(doneExpanded: true, pinned: true);
    public static MockState OfflineTodo() => Base(offline: true);
}
