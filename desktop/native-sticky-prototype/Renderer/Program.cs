using System.Collections;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Haoduoyu.NativeSticky;

/// <summary>
/// Design previews of the shipped widget view (layout A, chosen 2026-12-02) with synthetic data, on a synthetic
/// wallpaper. The glass is simulated (blurred wallpaper + acrylic-like luminosity + noise); real translucency comes
/// from Windows 11 DWM. Popups (⋯ menu, "#" list, tooltip) are drawn where Windows would place them.
/// </summary>
internal static class Program
{
    private const double Scale = 2;   // 192 DPI, like a 200% display
    private const double Pad = 96;    // wallpaper overscan so the blur never fades inside the scene
    private const double Margin = 56; // wallpaper around a 336 x 448 widget: 448 x 560 scenes
    private static readonly DateOnly Day = new(2026, 12, 2);
    private static readonly FontFamily Ui = new("Segoe UI, Microsoft YaHei UI");
    private static bool baselineMode;

    [STAThread]
    private static int Main(string[] args)
    {
        if(args is ["--baseline",var directory]) { baselineMode = true; Directory.CreateDirectory(directory); NativeScenes(directory,true); return 0; }
        if (args is ["--check-dwm"]) return CheckDwm();
        if (args.Length != 1 || !Path.IsPathFullyQualified(args[0])) throw new ArgumentException("Provide a fresh absolute output directory.");
        if (Directory.Exists(args[0])) throw new IOException("Output directory already exists; nothing overwritten.");
        var output = args[0];
        Directory.CreateDirectory(output);
        var shots = new List<(string Caption, BitmapSource Image)>();
        void Keep(string file, string caption, BitmapSource image) { Save(output, file, image); shots.Add((caption, image)); }
        Keep("1-浅色-待办.png", "浅色 · 待办", Render(View(dark: false), dark: false));
        Keep("2-浅色-碎碎念.png", "浅色 · 碎碎念", Render(View(dark: false, setup: (_, view) => view.ShowNotes(true)), dark: false));
        Keep("3-深色-待办.png", "深色 · 待办（置顶，已完成展开）", Render(View(dark: true, setup: (model, view) => {
            model.CompletedExpanded = true; view.SyncPin(true); }), dark: true));
        Keep("4-收起胶囊.png", "收起后的胶囊（上浅下深）", Capsules());
        Keep("5-更多菜单.png", "“⋯”菜单", Render(View(dark: false), dark: false, Menu));
        Keep("6-碎碎念-输入标签.png", "碎碎念下方标签面板（已选可取消、多选、#搜索与新建）", Render(View(dark: false, setup: (model, view) => {
            view.ShowNotes(true);
            model.LoadLabelsAsync().GetAwaiter().GetResult();
            var toggle = model.GetType().GetMethod("ToggleNoteLabel");
            if (toggle is null)
            {
                if (!baselineMode) throw new InvalidOperationException("Missing StickyViewModel.ToggleNoteLabel");
            }
            else toggle.Invoke(model, ["想法池"]);
            model.Draft = "选题会上想到的 #想";
        }), dark: false, Tags));
        Keep("7-离线图标悬停.png", "离线：小图标，悬停才出说明", Render(View(dark: false, setup: (model, _) => model.SetOffline(true)), dark: false, OfflineTip));
        Keep("8-深色-碎碎念.png", "深色 · 碎碎念（工作）", Render(View(dark: true, setup: (model, view) => { view.ShowNotes(true); model.NoteWork = true; }), dark: true));
        Keep("9-高对比度.png", "高对比度（系统颜色）", Render(View(dark: false, contrast: true), dark: false));
        Save(output, "0-总览.png", Sheet("桌面挂件 3.6 · 参考 macOS", "设计预览：真实挂件界面 + 合成数据；毛玻璃为模拟效果，真机透色以 Windows 11 为准。", shots, columns: 3));
        foreach(bool dark in new[]{false,true}){
            var model=new StickyViewModel(new LocalTodoClient(new PreviewTransport { ReviewCount=1 }),Day);
            model.RefreshAsync().GetAwaiter().GetResult();
            var view=new GlassTodoView(model){Width=336,Height=448};
            view.SetSurface(true,false,dark);
            Save(output,$"往日记录-{(dark?"深":"浅")}.png",Render(view,dark,OfflineTip));
        }
        Comparison(output);
        return 0;
    }

    private static void Comparison(string output)
    {
        var shots = new List<(string Caption, BitmapSource Image)>();
        foreach (bool dark in new[] { false, true })
        foreach (var sample in new[] { ("3.5", 150), ("参考 macOS", 65) })
        {
            var view = View(dark);
            view.SyncPin(true);
            var surface = (Border)view.FindName("Surface");
            if (sample.Item1 == "3.5") {
                surface.CornerRadius = new CornerRadius(8);
                surface.Background = new SolidColorBrush(C(dark ? "#701A2124" : "#52FFFBF8"));
            }
            var scene = Scene(448,560,false,out var wall, sample.Item1=="3.5"?56:34);
            AddGlass(scene,wall,new Rect(Margin,Margin,336,448),surface.CornerRadius.TopLeft,dark,view,(byte)(dark && sample.Item1!="3.5" ? sample.Item2+98 : sample.Item2));
            shots.Add(((dark ? "深色 · " : "浅色 · ") + sample.Item1, Snapshot(scene)));
        }
        Save(output,"模拟-材质与图钉对比.png",Sheet("模拟 · 同壁纸材质对比", "建筑照片 © danielbuechele（CC BY 2.0），叠加文字窗。定稿：参考 macOS，置顶为品牌橙。", shots,2));
        NativeScenes(output);
        PlacementScenes(output);
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window,nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc,int width,int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint dest,int x,int y,int width,int height,nint src,int sx,int sy,uint mode);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool SystemParametersInfo(uint action,uint param,string file,uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct ScreenPoint { public int X,Y; }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(ScreenPoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")] private static extern nint GetParent(nint hwnd);
    private delegate bool EnumProc(nint hwnd,nint param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback,nint param);
    private static void PlacementScenes(string output)
    {
        var model=new StickyViewModel(new LocalTodoClient(new PreviewTransport()),Day,syntheticPreview:true);
        model.RefreshAsync().GetAwaiter().GetResult();
        var widget=new GlassTodoWindow(model);
        widget.Show(); Flush();
        var hwnd=new WindowInteropHelper(widget).Handle;
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!)!;
        try {
            if (!baselineMode)
            {
                widget.SetAppearance(WidgetAppearance.Light);
                var work = SystemParameters.WorkArea;
                widget.Left = work.Left + 80;
                widget.Top = Math.Max(work.Top, work.Bottom - widget.Height - 8);
                var view = (GlassTodoView)widget.Content;
                view.ShowNotes(true);
                model.LoadLabelsAsync().GetAwaiter().GetResult();
                var box = (TextBox)view.FindName("DraftBox");
                box.Focus();
                model.Draft = "底边防裁切 #想";
                box.CaretIndex = box.Text.Length;
                view.GetType().GetMethod("OpenTagPicker")?.Invoke(view, null);
                Flush();
                CaptureArea(output, "真实弹窗-底部防裁切.png", 0, 0, DeskWidth(), DeskHeight());
                model.Draft = "";
                view.ShowNotes(false);
                Flush();
            }
            foreach(bool dark in new[]{false,true}){
                widget.SetAppearance(dark?WidgetAppearance.Dark:WidgetAppearance.Light);
                var theme=dark?"深":"浅";
                // Reflection keeps this recorder buildable against the original 3.5 binaries.
                var choose=widget.GetType().GetMethod("ChooseCorner")!;
                var corner=choose.GetParameters()[0].ParameterType;
                foreach(var name in new[]{"TopLeft","TopRight","BottomLeft","BottomRight"}){
                    choose.Invoke(widget,[Enum.Parse(corner,name),null]); Flush();
                    var at=widget.PointToScreen(new Point(0,0));
                    File.AppendAllText(Path.Combine(output,"桌面层验证.txt"),$"{theme} {name} {at}\n");
                    CaptureArea(output,$"角落-{theme}-{name}.png",0,0,DeskWidth(),DeskHeight());
                }
                var layer=widget.GetType().GetMethod("SetDesktopLayer")!;
                if(!Equals(layer.Invoke(widget,[true]),true))throw new IOException("Desktop shell refused the widget.");
                for(int attempt=0;widget.Background is not ImageBrush && attempt<100;attempt++){
                    System.Threading.Thread.Sleep(50); Flush();
                }
                if(widget.Background is not ImageBrush {ImageSource:BitmapSource blurred})
                    throw new IOException("Desk layer has no sampled wallpaper.");
                var palette=new int[blurred.PixelWidth*blurred.PixelHeight];
                blurred.CopyPixels(palette,blurred.PixelWidth*4,0);
                if(palette.Distinct().Take(32).Count()<32)throw new IOException("Wallpaper sample is a solid color.");
                var cover=new Window {WindowState=WindowState.Maximized,Content=new TextBlock{Text="普通窗口 · 覆盖桌面挂件",FontSize=28}};
                cover.Show(); cover.Activate(); Flush();
                var centre=widget.PointToScreen(new Point(widget.ActualWidth/2,widget.ActualHeight/2));
                var probe=new ScreenPoint{X=(int)centre.X,Y=(int)centre.Y};
                var coverHandle=new WindowInteropHelper(cover).Handle;
                for(int i=0;i<50 && GetAncestor(WindowFromPoint(probe),2)!=coverHandle;i++){System.Threading.Thread.Sleep(50);Flush();}
                CaptureArea(output,$"普通窗口覆盖-{theme}.png",0,0,DeskWidth(),DeskHeight());
                if(GetAncestor(WindowFromPoint(probe),2)!=coverHandle)
                    throw new IOException($"Ordinary cover failed {theme}: probe={probe.X},{probe.Y} cover={coverHandle} hit={WindowFromPoint(probe)} root={GetAncestor(WindowFromPoint(probe),2)} widget={hwnd} desktop={GetAncestor(hwnd,2)} foreground={GetForegroundWindow()}");
                shell.ToggleDesktop();
                try {
                    Flush(); System.Threading.Thread.Sleep(600); Flush();
                    var hit=WindowFromPoint(probe);
                    for(int attempt=0;hit!=hwnd && attempt<60;attempt++){
                        System.Threading.Thread.Sleep(50); Flush(); hit=WindowFromPoint(probe);
                    }
                    var root=GetAncestor(hwnd,2);
                    bool enumerated=false;
                    EnumWindows((top,_)=>{enumerated |= top==root;return !enumerated;},0);
                    File.AppendAllText(Path.Combine(output,"桌面层验证.txt"),$"Win+D: visible={IsWindowVisible(hwnd)} hit={hit==hwnd} parent={GetParent(hwnd)} rootEnumerated={enumerated}\n");
                    CaptureArea(output,$"显示桌面-{theme}.png",0,0,DeskWidth(),DeskHeight());
                    if(!IsWindowVisible(hwnd)||hit!=hwnd||!enumerated)throw new IOException($"Win+D {theme} probe={probe.X},{probe.Y} centreNow={widget.PointToScreen(new Point(widget.ActualWidth/2,widget.ActualHeight/2))} foreground={GetForegroundWindow()} hit={hit} widget={hwnd} cover={new WindowInteropHelper(cover).Handle} visible={IsWindowVisible(hwnd)} root={root} enumerated={enumerated}");
                } finally {shell.ToggleDesktop(); Flush(); cover.Close(); layer.Invoke(widget,[false]);}
            }
        } finally {widget.Close(); Marshal.FinalReleaseComObject(shell);}
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int metric);
    private static int DeskWidth()=>GetSystemMetrics(0);
    private static int DeskHeight()=>GetSystemMetrics(1);

    private static void NativeScenes(string output,bool baseline=false)
    {
        var scene = Scene(500,560,false,out _);
        for (int i=0;i<12;i++)
            Place(scene,new TextBlock { Text = $"背景细节 {i+1}   ────   窗口文字", FontSize = 18 },80,40+i*38);
        var wall = new Window { WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize, Width=500, Height=560, Left=15, Top=15, Content=scene };
        wall.Show();
        var bmp=new BmpBitmapEncoder();
        bmp.Frames.Add(BitmapFrame.Create(MakeWall(700,500,false).Sharp));
        var wallpaper=Path.Combine(output,"wallpaper.bmp");
        using(var file=File.Create(wallpaper))bmp.Save(file);
        SystemParametersInfo(20,0,wallpaper,3);
        foreach (bool dark in new[]{false,true})
        foreach (byte tint in baseline ? new byte[]{150} : new byte[]{65})
        {
            var model = new StickyViewModel(new LocalTodoClient(new PreviewTransport()),Day,syntheticPreview:true);
            model.RefreshAsync().GetAwaiter().GetResult();
            var widget = new GlassTodoWindow(model) { Left=75, Top=65 };
            widget.SetAppearance(dark ? WidgetAppearance.Dark : WidgetAppearance.Light);
            widget.Show(); Flush(); System.Threading.Thread.Sleep(350);
            var origin=scene.PointToScreen(new Point(0,0)); var end=scene.PointToScreen(new Point(500,560));
            int width=(int)(end.X-origin.X), height=(int)(end.Y-origin.Y);
            CaptureArea(output,$"系统桌面-{(dark?"深":"浅")}-{tint}.png",(int)origin.X,(int)origin.Y,width,height);
            var focus=new Window{Left=550,Top=30,Width=140,Height=80,Content="焦点在此窗口"};
            focus.Show(); focus.Activate(); Flush(); System.Threading.Thread.Sleep(200);
            if(widget.IsActive)throw new IOException("Could not transfer focus away from the widget");
            CaptureArea(output,$"失焦-{(dark?"深":"浅")}-{tint}.png",(int)origin.X,(int)origin.Y,width,height);
            focus.Close(); widget.Close();
        }
        wall.Close();
    }

    private static void CaptureArea(string output,string name,int x,int y,int width,int height)
    {
        var dc=GetDC(0); var dest=CreateCompatibleDC(dc); var bitmap=CreateCompatibleBitmap(dc,width,height); var old=SelectObject(dest,bitmap);
        try {
            if(!BitBlt(dest,0,0,width,height,dc,x,y,0x40CC0020))throw new IOException("Desktop capture failed");
            Save(output,name,Imaging.CreateBitmapSourceFromHBitmap(bitmap,0,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions()));
        } finally {SelectObject(dest,old);DeleteObject(bitmap);DeleteDC(dest);ReleaseDC(0,dc);}
    }

    private static GlassTodoView View(bool dark, bool contrast = false, Action<StickyViewModel, GlassTodoView>? setup = null)
    {
        var model = new StickyViewModel(new LocalTodoClient(new PreviewTransport()), Day, syntheticPreview: true);
        model.RefreshAsync().GetAwaiter().GetResult();
        var view = new GlassTodoView(model) { Width = 336, Height = 448 };
        view.SetSurface(acrylic: !contrast, highContrast: contrast, dark: dark);
        setup?.Invoke(model, view);
        return view;
    }

    private static BitmapSource Render(GlassTodoView view, bool dark, Action<Canvas, GlassTodoView>? overlay = null)
    {
        Flush();
        var scene = Scene(336 + Margin * 2, 448 + Margin * 2, dark, out var wall);
        AddGlass(scene, wall, new Rect(Margin, Margin, 336, 448), 8, dark, view);
        Layout(scene);
        overlay?.Invoke(scene, view);
        return Snapshot(scene);
    }

    private static BitmapSource Capsules()
    {
        var stack = new StackPanel();
        foreach (var dark in new[] { false, true })
        {
            var view = View(dark);
            view.SetCollapsed(true);
            Flush();
            var size = view.CapsuleSize();
            view.Width = size.Width; view.Height = size.Height;
            var scene = Scene(448, 140, dark, out var wall);
            // Folding keeps the widget's top-right corner, where "—" was clicked.
            AddGlass(scene, wall, new Rect(448 - Margin - size.Width, 54, size.Width, size.Height), 8, dark, view);
            stack.Children.Add(scene);
        }
        Measure(stack);
        return Snapshot(stack);
    }

    /// <summary>A popup's content, lifted out of its popup and drawn in the scene with the view's resources.</summary>
    private static Border Lift(GlassTodoView view, string popupName, string panelName)
    {
        var popup = (Popup)view.FindName(popupName);
        var panel = (Border)view.FindName(panelName);
        popup.Child = null;
        foreach (DictionaryEntry entry in view.Resources) panel.Resources[entry.Key] = entry.Value;
        return panel;
    }
    private static Point Corner(FrameworkElement element, Visual scene, double x, double y) =>
        element.TransformToAncestor(scene).Transform(new Point(x * element.ActualWidth, y * element.ActualHeight));

    private static void Menu(Canvas scene, GlassTodoView view)
    {
        var more = (FrameworkElement)view.FindName("More");
        var origin = Corner(more, scene, 0, 1);
        ((FrameworkElement)view.FindName("CheckSystem")).Visibility = Visibility.Visible;
        ((FrameworkElement)view.FindName("CheckLight")).Visibility = Visibility.Hidden;
        ((FrameworkElement)view.FindName("CheckDark")).Visibility = Visibility.Hidden;
        var hide = (Button)view.FindName("HideWidget");
        hide.Background = (Brush)view.Resources["TrackBrush"];
        var panel = Lift(view, "MoreMenu", "MoreMenuPanel");
        Place(scene, panel, origin.X - 124, origin.Y - 4);
        Layout(scene);
        AddCursor(scene, Corner(hide, scene, .35, .55));
    }

    private static void Tags(Canvas scene, GlassTodoView view)
    {
        var composer = (FrameworkElement)view.FindName("Composer");
        var list = (ListBox)view.FindName("TagList");
        // Reflection keeps this recorder buildable against the original 3.5 binaries;
        // outside --baseline, the real UpdateTagSuggestions binding must populate existing + create items.
        var itemType = typeof(GlassTodoView).Assembly.GetType("Haoduoyu.NativeSticky.TagSuggestionItem");
        if (itemType is not null)
        {
            var box = (TextBox)view.FindName("DraftBox");
            box.CaretIndex = box.Text.Length;
            var update = typeof(GlassTodoView).GetMethod("UpdateTagSuggestions", [typeof(bool)])
                ?? throw new InvalidOperationException("Missing GlassTodoView.UpdateTagSuggestions(bool)");
            update.Invoke(view, [true]);
            var rendered = list.Items.Cast<object>().ToArray();
            var isCreateProp = itemType.GetProperty("IsCreate")
                ?? throw new InvalidOperationException("Missing TagSuggestionItem.IsCreate");
            var existingCount = rendered.Count(item => !(bool)isCreateProp.GetValue(item)!);
            var createCount = rendered.Count(item => (bool)isCreateProp.GetValue(item)!);
            if (existingCount == 0 || createCount == 0)
                throw new InvalidOperationException($"Expected existing and create tag items, got existing={existingCount}, create={createCount}");
            list.SelectedIndex = 0;
            var panel = Lift(view, "TagPopup", "TagPanel");
            var origin = Corner(composer, scene, 0, 1);
            Place(scene, panel, origin.X - 8, origin.Y - 2);
            return;
        }
        if (!baselineMode) throw new InvalidOperationException("Missing Haoduoyu.NativeSticky.TagSuggestionItem");
        list.ItemsSource = NoteTags.Suggest("想", PreviewTransport.Labels);
        list.SelectedIndex = 0;
        var legacyPanel = Lift(view, "TagPopup", "TagPanel");
        var size = Measure(legacyPanel);
        var legacyOrigin = Corner(composer, scene, 0, 0);
        Place(scene, legacyPanel, legacyOrigin.X - 8, legacyOrigin.Y + 4 - size.Height);
    }

    private static void OfflineTip(Canvas scene, GlassTodoView view)
    {
        var icon = (FrameworkElement)view.FindName("NoticeIcon");
        var origin = Corner(icon, scene, 0, 1);
        var tip = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 5, 8, 5), BorderThickness = new Thickness(1), UseLayoutRounding = true,
            Background = (Brush)view.Resources["TipBrush"], BorderBrush = (Brush)view.Resources["TipEdgeBrush"],
            Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 3, Direction = 270, Opacity = .16 },
            Child = new TextBlock { Text = view.Model.NoticeText, FontFamily = Ui, FontSize = 12, Foreground = (Brush)view.Resources["InkBrush"] },
        };
        Place(scene, tip, origin.X - 4, origin.Y + 10);
        AddCursor(scene, Corner(icon, scene, .7, .7));
    }

    private static int CheckDwm()
    {
        var model = new StickyViewModel(new LocalTodoClient(new PreviewTransport()), Day, syntheticPreview: true);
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
            if (visible || GetForegroundWindow() == handle || window.AcrylicRequestAccepted && (result != 0 || backdrop is not (1 or 3)))
                return 1;
            return 0;
        }
        finally { window.Close(); }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);

    private sealed record Wall(BitmapSource Sharp, BitmapSource Blurred);

    private static Canvas Scene(double width, double height, bool dark, out Wall wall,double blur=34)
    {
        wall = MakeWall(width, height, dark,blur);
        return new Canvas
        {
            Width = width, Height = height, ClipToBounds = true, UseLayoutRounding = true,
            Background = new ImageBrush(wall.Sharp)
            {
                Viewbox = new Rect(Pad, Pad, width, height), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill,
            },
        };
    }

    private static Wall MakeWall(double width, double height, bool dark,double blur=34)
    {
        var w = width + Pad * 2;
        var h = height + Pad * 2;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var photo=new BitmapImage(new Uri(Path.GetFullPath(Path.Combine("Renderer","architecture.jpg"))));
            dc.DrawRectangle(new ImageBrush(photo){Stretch=Stretch.UniformToFill},null,new Rect(0,0,w,h));
            var panel=new Rect(Pad+width*.54,Pad+height*.50,width*.62,height*.32);
            dc.DrawRoundedRectangle(new SolidColorBrush(C("#F2E7DCD1")),new Pen(Brushes.White,1),panel,4,4);
            for(int i=0;i<4;i++){
                var line=new FormattedText(i==0?"阅读笔记":"窗边的建筑 · 第 "+i+" 行",System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,new Typeface(Ui,FontStyles.Normal,i==0?FontWeights.Bold:FontWeights.Normal,FontStretches.Normal),
                    i==0?17:14,Brushes.Black,1);
                dc.DrawText(line,new Point(panel.X+12,panel.Y+10+i*25));
            }
        }
        var sharp = new RenderTargetBitmap(Px(w, Scale), Px(h, Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        sharp.Render(visual);
        sharp.Freeze();
        var image = new Image
        {
            Source = sharp, Width = w, Height = h, Stretch = Stretch.Fill,
            Effect = new BlurEffect { Radius = blur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality },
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

    /// <summary>A window on the wallpaper: system-like shadow, blurred backdrop, acrylic luminosity and noise, then the content.</summary>
    private static void AddGlass(Canvas scene, Wall wall, Rect rect, double radius, bool dark, FrameworkElement content, byte tint = 150)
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
        glass.Children.Add(new Border { Background = new SolidColorBrush(dark ? Color.FromArgb(tint, 30, 32, 34) : Color.FromArgb(tint, 250, 249, 248)) });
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
        using var file = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write);
        encoder.Save(file);
    }


    /// <summary>Synthetic local API answers for 2026-12-02, read-only.</summary>
    private sealed class PreviewTransport : ILocalTodoTransport
    {
        public int ReviewCount { get; init; }
        public static readonly string[] Labels = ["想法池", "想法", "散步", "读书"];
        public string WorkspaceToken => "synthetic-render-only";
        public Task<JsonElement> CallAsync(string path, string method, JsonElement? body, CancellationToken cancellation)
        {
            if (method != "GET") throw new InvalidOperationException("This preview transport is read-only.");
            object reply = path switch
            {
                "/todos?date=2026-12-02" => new { date = "2026-12-02", today = "2026-12-02", widgetNotesForReview=ReviewCount, items = new[] {
                    Row(1, "整理今天的阅读笔记", false, ""), Row(2, "给绿植浇水", false, "2/∞ 次"), Row(3, "回复出版社的邮件", false, ""),
                    Row(4, "拉伸十分钟", false, "1/3 次"), Row(5, "傍晚散步半小时，顺便看看街角新开的那家书店", false, ""),
                    Row(6, "核对本周的选题清单", false, ""), Row(7, "喝水", false, "8/8 次"),
                    Row(8, "预约周五的理发", true, ""), Row(9, "取快递", true, "") } },
                "/note-entries?date=2026-12-02&category=life" => Notes("life",
                    Note(1, "life", "地铁上读完那篇长文，结构比想象中清楚", "00:42"), Note(3, "life", "新开的面馆味道一般，窗边的光很好", "04:30"),
                    Note(5, "life", "下班前把桌面清空了", "09:48")),
                "/note-entries?date=2026-12-02&category=work" => Notes("work",
                    Note(2, "work", "选题会：下周先做城市骑行那篇", "02:15"), Note(4, "work", "采访提纲第三部分要重写，问题太散，先列关键人物再排顺序", "07:06")),
                "/note-entries/labels" => new { labels = Labels.Select(name => new { name }).ToArray(), archived_labels = Array.Empty<object>() },
                _ => throw new InvalidOperationException("Unexpected preview read " + path),
            };
            return Task.FromResult(JsonSerializer.SerializeToElement(reply));
        }
        private static object Row(int id, string text, bool completed, string note) => new {
            id = $"81000000-0000-4000-8000-{id:D12}", date = "2026-12-02", text, completed, version = 1, deleted_at = (string?)null, note };
        private static object Notes(string category, params object[] entries) => new { date = "2026-12-02", category, labels_version = 3, entries, can_edit = true };
        private static object Note(int id, string category, string text, string utc) => new {
            id = $"83000000-0000-4000-8000-{id:D12}", category, date = "2026-12-02", text, version = 1, created_at = "2026-12-02T" + utc + ":00.000Z", deleted_at = (string?)null };
    }
}
