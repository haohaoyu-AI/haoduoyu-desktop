#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Haoduoyu.OriginalUi;

/// <summary>
/// 阅读小窗：和主窗口共用同一份 WebView2 资料，直接打开网站的独立书房。
/// 平时只有正文；顶上留一条窄边，移上去或用 Tab 走到时才出现几个小钮。
/// 底板由窗口画，网页那层是透明的：底可以淡到没有，字始终是原来的颜色。
/// 收起只是隐藏窗口，页面留着，再打开就在原处。
/// </summary>
internal sealed class ReadingWidgetWindow : Window, IReadingPane
{
    // 顶条和下边之外，还放得下两行多一点的字。
    private const double Edge = 5, StripHeight = 26, LeastWidth = 320, LeastHeight = 112;
    private const int GwlExStyle = -20, GwlStyle = -16;
    private const long WsExToolWindow = 0x80, WsExAppWindow = 0x40000, WsMaximizeBox = 0x10000;

    /// <summary>Opacity 从前是整窗的不透明度，现在只管底板，0 是没有底板。旧版读到低于 30 的会按 30 算。
    /// Ink 是字色，空的跟着纸走。Fade 是鼠标移开后隐去文字。</summary>
    internal sealed record Saved(int Left, int Top, int Right, int Bottom, bool Pinned = false, int Opacity = 100, int Zoom = 100, string Paper = "F8F4E9", int Dpi = 96,
        string Ink = "", bool Fade = true);
    private static readonly (string Name, string Color)[] Inks = [("跟着纸色", ""), ("黑", "111418"), ("深灰", "4A4F55"), ("中灰", "808489"), ("浅灰", "C4C8CC"), ("白", "FFFFFF")];

    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Dot { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct ScreenInfo { public int Size; public Box Monitor, Work; public int Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct StyleChange { public int Old, New; }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Box rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Dot point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Box rect, int flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref ScreenInfo info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int kind, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Dot point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint kind);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private readonly WebView2 browser = new() { AllowExternalDrop = false, AllowDrop = false };
    private readonly Border strip;
    private readonly AdornerDecorator tools;
    private readonly ToggleButton pin;
    private readonly Slider opacity;
    private readonly StackPanel problem;
    private readonly DispatcherTimer pointerWatch = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly string file;
    private readonly IntPtr nearby;
    private Saved saved;
    private bool placed, displaced, final, pageTools, moving, menuOpen, over, held, away;
    private Key woke;
    private int showing;
    private ContextMenu? lookMenu;
    private string openTitle = "";

    /// <summary>点「工作台」，不论是顶条上的钮还是书房页里自己的那个。小窗留着。</summary>
    internal event Action? WorkbenchRequested;
    /// <summary>书房页里点了站外链接，交给系统浏览器。</summary>
    internal event Action<string>? ExternalRequested;
    internal event Action? FocusChanged;
    /// <summary>本人在小窗里往下读了。</summary>
    internal event Action? Moved;
    /// <summary>指针刚移进来，或键盘刚交过来。</summary>
    internal event Action? Entered;
    internal CoreWebView2? Core => browser.CoreWebView2;
    public WebView2 Browser => browser;
    public bool Behind { get; set; }
    internal bool ToolsShown => tools.Opacity > 0;

    /// <param name="folder">和待办挂件的位置文件放在一起。</param>
    /// <param name="nearby">第一次打开时，落在这个窗口所在的显示器上。</param>
    internal ReadingWidgetWindow(string folder, IntPtr nearby)
    {
        file = Path.Combine(folder, "reading-widget.json");
        this.nearby = nearby;
        saved = Load(file);
        // 标题只写功能名。书名不进标题，任务切换和读屏都不会替主人说出在读什么。
        Title = "阅读小窗";
        Width = 420; Height = 640; MinWidth = LeastWidth; MinHeight = LeastHeight;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false; ShowActivated = false; Topmost = saved.Pinned;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"); FontSize = 12;
        WindowChrome.SetWindowChrome(this, new WindowChrome {
            // 整个窗口交给 DWM 按每个像素的透明度合成，底才能单独变淡。没有用整窗透明度，也没有抠色。
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(Edge), GlassFrameThickness = new Thickness(-1),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false
        });

        var looks = (ResourceDictionary)XamlReader.Parse(Looks);
        var quiet = (Style)looks["Quiet"];
        Button Tool(string text, string tip, Action run)
        {
            var button = new Button { Content = text, ToolTip = tip, Style = quiet };
            button.Click += (_, _) => run();
            return button;
        }
        var home = Tool("工作台", "把工作台叫到前面，小窗留着", () => WorkbenchRequested?.Invoke());
        AutomationProperties.SetName(home, "返回工作台");
        var fold = Tool("收起", "收起 · Esc 或 Ctrl+Alt+B，再按 Ctrl+Alt+B 回到原处", HideQuietly);
        pin = new ToggleButton { Content = "置顶", ToolTip = "一直放在其他窗口上面", Style = quiet, IsChecked = saved.Pinned };
        // 读屏软件切换时没有 Click，只有选中状态会变。
        void Pin() { Topmost = pin.IsChecked == true; saved = saved with { Pinned = Topmost }; Save(); }
        pin.Checked += (_, _) => Pin();
        pin.Unchecked += (_, _) => Pin();
        var look = Tool("字", "字色，鼠标移开后要不要隐去文字", () => { });
        AutomationProperties.SetName(look, "文字设置");
        look.Click += (_, _) => OpenLook(look);
        opacity = new Slider { Minimum = 0, Maximum = 100, Value = saved.Opacity, SmallChange = 5, LargeChange = 10,
            TickFrequency = 5, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Width = 76,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
        AutomationProperties.SetName(opacity, "背景深浅");
        opacity.ValueChanged += (_, _) => {
            saved = saved with { Opacity = (int)Math.Round(opacity.Value) };
            DescribeOpacity(); ApplyPaper(); Save();
        };
        DescribeOpacity();
        var row = new DockPanel { LastChildFill = false };
        foreach (var (item, side) in new (UIElement, Dock)[] { (home, Dock.Left), (opacity, Dock.Left), (look, Dock.Left), (fold, Dock.Right), (pin, Dock.Right) }) {
            DockPanel.SetDock(item, side);
            row.Children.Add(item);
        }
        // 键盘焦点的虚线框也画在这一层里，才会跟着钮一起隐去。
        tools = new AdornerDecorator { Opacity = 0, Child = row };
        strip = new Border { Height = StripHeight, Child = tools };
        strip.MouseEnter += (_, _) => { ShowTools(); Tell(new { kind = "reading-strip", on = true }); };
        strip.MouseLeave += (_, _) => { if (!strip.IsMouseCaptureWithin) LeaveStrip(); };
        strip.LostMouseCapture += (_, _) => { if (!strip.IsMouseOver) LeaveStrip(); };
        strip.IsKeyboardFocusWithinChanged += (_, _) => ShowTools();
        // 键盘走在顶条上也算在用。字隐去时按的第一下只把字叫出来，不按到看不见的钮。
        strip.PreviewKeyDown += (_, e) => {
            if (e.Key is Key.Escape or Key.System or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
                or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.CapsLock) return;
            if (away && e.Key != Key.Tab || e.IsRepeat && e.Key == woke) { woke = e.Key; e.Handled = true; }
            else woke = Key.None;
            Tell(new { kind = "reading-key" });
        };
        strip.PreviewKeyUp += (_, e) => {
            if (woke == Key.None || e.Key != woke) return;
            woke = Key.None;
            e.Handled = true;
        };
        strip.MouseLeftButtonDown += (_, e) => {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            DragMove();
            browser.Focus(); // 拖完接着用方向键翻页，Esc 也还在正文里
        };

        problem = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24), Visibility = Visibility.Collapsed };
        problem.Children.Add(new TextBlock { Text = "书房暂时打不开，联网后再试。", TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, FontSize = 14, Margin = new Thickness(0, 0, 0, 12) });
        var retry = Tool("重试", "重新打开书房", () => Reload(""));
        retry.HorizontalAlignment = HorizontalAlignment.Center; retry.FontSize = 14; retry.MinHeight = 32;
        problem.Children.Add(retry);

        var body = new Grid();
        body.Children.Add(browser);
        body.Children.Add(problem);
        var layout = new DockPanel { Margin = new Thickness(Edge, 0, Edge, Edge) };
        DockPanel.SetDock(strip, Dock.Top);
        layout.Children.Add(strip);
        layout.Children.Add(body);
        Content = layout;
        ApplyPaper();

        SourceInitialized += (_, _) => {
            var hwnd = Handle;
            if (HwndSource.FromHwnd(hwnd) is { } source) {
                source.AddHook(OnMessage);
                source.CompositionTarget!.BackgroundColor = Colors.Transparent;
            }
            // 双击、Win+↑、拖到屏幕顶都不会把小窗变成全屏。
            SetWindowLongPtr(hwnd, GwlStyle, (IntPtr)((long)GetWindowLongPtr(hwnd, GwlStyle) & ~WsMaximizeBox));
            // 让 OnMessage 把工具窗口的样式补上。
            SetWindowLongPtr(hwnd, GwlExStyle, GetWindowLongPtr(hwnd, GwlExStyle));
            ApplyPaper();
        };
        Activated += (_, _) => Entered?.Invoke();
        Deactivated += (_, _) => { woke = Key.None; Tell(new { kind = "reading-left" }); };
        StateChanged += (_, _) => { if (WindowState != WindowState.Normal) WindowState = WindowState.Normal; };
        PreviewKeyDown += (_, e) => {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            HideQuietly();
        };
        SystemParameters.StaticPropertyChanged += SystemLookChanged;
        pointerWatch.Tick += (_, _) => WatchPointer();
        IsVisibleChanged += (_, _) => { if (!IsVisible) { pointerWatch.Stop(); over = false; Rest(); } };
        Closed += (_, _) => {
            pointerWatch.Stop();
            SystemParameters.StaticPropertyChanged -= SystemLookChanged;
            browser.Dispose();
        };
    }

    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    private const string Looks = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Style x:Key="Quiet" TargetType="{x:Type ButtonBase}">
            <Setter Property="Foreground" Value="{Binding Foreground,RelativeSource={RelativeSource AncestorType={x:Type Window}}}"/>
            <Setter Property="VerticalAlignment" Value="Center"/>
            <Setter Property="MinHeight" Value="22"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="{x:Type ButtonBase}">
                  <Border x:Name="Face" CornerRadius="4" Padding="7,2" Background="Transparent">
                    <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Background" Value="#24808080"/></Trigger>
                    <Trigger Property="ToggleButton.IsChecked" Value="True"><Setter TargetName="Face" Property="Background" Value="#40808080"/></Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
        </ResourceDictionary>
        """;

    // ---- 打开、收起、关闭 ----

    /// <summary>显示在原来的位置，不抢正在用的窗口的焦点。focus 为真时才把键盘交给正文。</summary>
    internal void ShowQuietly(bool focus)
    {
        new WindowInteropHelper(this).EnsureHandle();
        Place();
        if (!IsVisible) ShowFresh();
        // 跨不同缩放的显示器时，窗口第一次露面会再按新缩放调一次大小，所以露面后再核对一次。
        Place();
        if (!Topmost) {
            // 从隐藏恢复时可能压在别的窗口下面：提到最上面，但不激活。
            const uint quietly = 0x0001 | 0x0002 | 0x0010; // NOSIZE | NOMOVE | NOACTIVATE
            SetWindowPos(Handle, -1, 0, 0, 0, 0, quietly);
            SetWindowPos(Handle, -2, 0, 0, 0, 0, quietly);
        }
        // 刚打开时字是看得见的，等指针来过又走了才隐去。
        Tell(new { kind = "reading-show" });
        pointerWatch.Start();
        if (focus) TakeFocus();
    }

    /// <summary>收着时窗口不重画，刚露面那一下还是收起前的样子。先让系统遮着，画好新的几帧再放出来；画不出来也最多等 0.3 秒。</summary>
    private async void ShowFresh()
    {
        var turn = ++showing;
        Cloak(true);
        try {
            Show();
            var drawn = new TaskCompletionSource();
            int frames = 0;
            void Count(object? sender, EventArgs e) { if (++frames == 3) drawn.TrySetResult(); }
            CompositionTarget.Rendering += Count;
            try { await Task.WhenAny(drawn.Task, Task.Delay(300)); }
            finally { CompositionTarget.Rendering -= Count; }
        } finally { if (turn == showing && !final) Cloak(false); }
    }
    private void Cloak(bool on)
    {
        int value = on ? 1 : 0;
        DwmSetWindowAttribute(Handle, 13, ref value, sizeof(int)); // DWMWA_CLOAK
    }

    internal void TakeFocus()
    {
        Activate();
        browser.Focus();
        // 字正隐着时，键盘一交过来就要看得见。
        Tell(new { kind = "reading-show" });
    }

    internal void HideQuietly()
    {
        if (!IsVisible) return;
        if (lookMenu is not null) lookMenu.IsOpen = false;
        Remember();
        Hide();
    }

    /// <summary>真的关掉。平时的关闭（Alt+F4）只是收起。</summary>
    internal void CloseForGood()
    {
        if (final) return;
        Remember();
        final = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (final || Dispatcher.HasShutdownStarted) return;
        e.Cancel = true;
        HideQuietly();
    }

    // ---- 书房页 ----

    /// <summary>title 是工作台书房里正开着的那本；空的就接着读最近的一本。</summary>
    internal async Task StartAsync(CoreWebView2Environment environment, string title)
    {
        openTitle = title;
        await browser.EnsureCoreWebView2Async(environment);
        if (final) return;
        var core = browser.CoreWebView2;
        // 站内的其他地址都算「工作台」，不在小窗里打开。
        ReadingPage.Guard(core, false, () => Dispatcher.InvokeAsync(() => WorkbenchRequested?.Invoke()), uri => ExternalRequested?.Invoke(uri));
        browser.ZoomFactor = saved.Zoom / 100d;
        ReadingPage.Listen(core, OnPage);
        core.NavigationCompleted += (_, e) => {
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            ShowProblem(!e.IsSuccess);
        };
        core.ProcessFailed += (_, e) => {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.BrowserProcessExited) ShowProblem(true);
        };
        await core.AddScriptToExecuteOnDocumentCreatedAsync(await ReadingPage.ScriptAsync("ReadingWidgetJs"));
        if (!final) core.Navigate(ReadingPage.Address);
    }

    private void OnPage(string message)
    {
        switch (message) {
            case "reading:hide": HideQuietly(); return;
            case "reading:ready":
                Away(false);
                TellLook();
                Tell(new { kind = "reading-open", title = openTitle });
                Tell(new { kind = "reading-near", on = over });
                Tell(new { kind = "reading-hold", on = held });
                openTitle = "";
                return;
            case "focus-changed": FocusChanged?.Invoke(); return;
            case "open-workbench": WorkbenchRequested?.Invoke(); return;
            case "reading:moved": Moved?.Invoke(); return;
            case "reading:entered": Entered?.Invoke(); return;
            // 网页比小窗先看见指针。记下来，下次看时指针已经走了，才会告诉网页。
            case "reading:near": if (IsVisible && !over) { over = true; Entered?.Invoke(); } return;
            case "reading:away:1": Away(true); return;
            case "reading:away:0": Away(false); return;
            case "reading:tools:1": pageTools = true; ShowTools(); return;
            case "reading:tools:0": pageTools = false; ShowTools(); return;
            case "reading:zoom:in": Zoom(1); return;
            case "reading:zoom:out": Zoom(-1); return;
            case "reading:zoom:reset": Zoom(0); return;
        }
        const string paper = "reading:paper:";
        if (message.StartsWith(paper, StringComparison.Ordinal) && message.Length == paper.Length + 6 &&
            message[paper.Length..].ToUpperInvariant() is var color && color.All(char.IsAsciiHexDigit) && color != saved.Paper) {
            saved = saved with { Paper = color };
            ApplyPaper();
            Save();
        }
    }

    /// <summary>页面自己锁住了（退出过登录，或断网时核对不了登录）。</summary>
    internal async Task<bool> NeedsReloadAsync()
    {
        if (problem.Visibility == Visibility.Visible) return true;
        try { return Core is { } core && await core.ExecuteScriptAsync("!!document.querySelector('#library.locked')") == "true"; }
        catch (Exception ex) when (ex is InvalidOperationException or COMException) { return true; }
    }

    /// <summary>重新载入。给了书名就再打开那一本，停在最新的位置。</summary>
    private Task<bool>? closingTask;
    public Task<bool> ClosePageAsync(int timeoutMs = 1500) => closingTask ??= ReadingPage.CloseAsync(Core, timeoutMs);

    public void Reload(string title)
    {
        if (Core is not { } core) return;
        openTitle = title;
        try { ReadingPage.Reload(core); }
        catch (Exception ex) when (ex is InvalidOperationException or COMException) { ShowProblem(true); }
    }

    private void ShowProblem(bool failed)
    {
        if (final) return;
        problem.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        browser.Visibility = failed ? Visibility.Hidden : Visibility.Visible;
        if (failed) Away(false);
    }

    private void Tell(object message) => ReadingPage.Tell(Core, message);

    private void Zoom(int step)
    {
        var next = ReadingPage.NextZoom(saved.Zoom, step);
        if (next == saved.Zoom) return;
        saved = saved with { Zoom = next };
        browser.ZoomFactor = next / 100d;
        Save();
    }

    // ---- 顶条 ----

    private void ShowTools()
    {
        // 字隐去时，只剩键盘停在工具上不算，顶条要跟着字一起隐去。
        var on = strip.IsMouseOver || strip.IsMouseCaptureWithin || menuOpen || !away && (pageTools || strip.IsKeyboardFocusWithin);
        tools.Opacity = on ? 1 : 0;
        // 钮出来时垫上纸色才看得清；平时顶条什么也不画，但仍要接得住鼠标。
        strip.Background = on ? Solid : Brushes.Transparent;
        Hold();
    }
    private void Away(bool now)
    {
        away = now;
        ShowTools();
    }
    /// <summary>菜单开着、正在拖窗口或拖滑块时，页面别把字隐去。</summary>
    private void Hold()
    {
        var now = menuOpen || moving || strip.IsMouseCaptureWithin;
        if (now == held) return;
        held = now;
        Tell(new { kind = "reading-hold", on = now });
    }
    private void OpenLook(FrameworkElement by)
    {
        var menu = new ContextMenu { PlacementTarget = by, Placement = PlacementMode.Bottom };
        foreach (var (name, color) in Inks) {
            var item = new MenuItem { Header = name, IsCheckable = true, IsChecked = saved.Ink == color };
            item.Click += (_, _) => { saved = saved with { Ink = color }; TellLook(); Save(); };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var fade = new MenuItem { Header = "鼠标移开后隐去文字", IsCheckable = true, IsChecked = saved.Fade };
        fade.Click += (_, _) => { saved = saved with { Fade = fade.IsChecked }; TellLook(); Save(); };
        menu.Items.Add(fade);
        menu.Closed += (_, _) => { menuOpen = false; lookMenu = null; ShowTools(); };
        menuOpen = true; lookMenu = menu;
        ShowTools();
        menu.IsOpen = true;
    }
    private void LeaveStrip()
    {
        ShowTools();
        Tell(new { kind = "reading-strip", on = false });
    }
    private void Rest()
    {
        pageTools = false;
        tools.Opacity = 0;
        strip.Background = Brushes.Transparent;
        Tell(new { kind = "reading-rest" });
    }
    /// <summary>指针很快移出小窗时，网页不一定收得到离开的通知，工具会一直留着。看一眼指针在不在窗口里。</summary>
    private void WatchPointer()
    {
        // 顶条、网页和四边都算在小窗上；被别的窗口盖住的地方不算。
        // 从小窗上打开的菜单、拖着的窗口，指针还算在小窗上。
        var now = over && (menuOpen || moving) || GetCursorPos(out var at) && GetAncestor(WindowFromPoint(at), 2) == Handle;
        if (now != over) {
            over = now;
            Tell(new { kind = "reading-near", on = now });
            if (now) Entered?.Invoke();
        }
        if (!now && ToolsShown && !menuOpen && !strip.IsKeyboardFocusWithin) Tell(new { kind = "reading-rest" });
    }

    // ---- 样子 ----

    private void SystemLookChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.InvokeAsync(ApplyPaper);
    private Color Paper => Color.FromRgb((byte)(PaperValue >> 16), (byte)(PaperValue >> 8), (byte)PaperValue);
    private int PaperValue => Convert.ToInt32(saved.Paper, 16);
    private static bool Dark(Color color) => color.R * 299 + color.G * 587 + color.B * 114 < 128000;
    /// <summary>高对比度时按系统的来：底是实的，不描边，也不隐去文字。</summary>
    private bool Clear => saved.Opacity < 100 && !SystemParameters.HighContrast;
    private Brush Solid => SystemParameters.HighContrast ? SystemColors.WindowBrush : new SolidColorBrush(Paper);

    private void ApplyPaper()
    {
        var paper = Paper;
        Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush
            : new SolidColorBrush(Dark(paper) ? Color.FromRgb(0xC4, 0xCC, 0xC4) : Color.FromRgb(0x5B, 0x60, 0x56));
        Background = Clear ? new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * saved.Opacity / 100d), paper.R, paper.G, paper.B)) : Solid;
        problem.Background = Solid;
        // 100% 和高对比度时网页自己也垫实，不靠透明合成，哪台电脑上都不会透。
        var under = SystemParameters.HighContrast ? SystemColors.WindowColor : paper;
        browser.DefaultBackgroundColor = Clear ? System.Drawing.Color.Transparent : System.Drawing.Color.FromArgb(255, under.R, under.G, under.B);
        ShowTools();
        var hwnd = Handle;
        if (hwnd != IntPtr.Zero && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) {
            // 底一变淡，圆角、细边和阴影都收起来，不然透明处会留下一个框。
            int corner = Clear ? 1 : 2, border = unchecked((int)(Clear ? 0xFFFFFFFE : 0xFFFFFFFF));
            DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
            DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));
        }
        if (hwnd != IntPtr.Zero) {
            int frame = Clear ? 1 : 0; // DWMWA_NCRENDERING_POLICY
            DwmSetWindowAttribute(hwnd, 2, ref frame, sizeof(int));
        }
        TellLook();
    }

    private void TellLook()
    {
        var ink = SystemParameters.HighContrast ? "" : saved.Ink;
        // 描边用和字相反的一边。跟着纸色时用纸色，字原来就是配着它的。
        var halo = ink.Length == 0 ? saved.Paper : Dark((Color)ColorConverter.ConvertFromString("#" + ink)) ? "FFFFFF" : "000000";
        Tell(new { kind = "reading-look", clear = Clear, ink = ink.Length == 0 ? "" : "#" + ink, halo = "#" + halo });
        Tell(new { kind = "reading-fade", on = saved.Fade && !SystemParameters.HighContrast });
    }

    private void DescribeOpacity() => opacity.ToolTip = saved.Opacity == 0 ? "背景全透明" : "背景 " + saved.Opacity + "%";

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message) {
            case 0x007C when unchecked((int)(long)wParam) == GwlExStyle: // WM_STYLECHANGING
                var style = Marshal.PtrToStructure<StyleChange>(lParam);
                // 工具窗口不进 Alt+Tab 和任务视图，那里会露出正文的缩略图。
                var next = (long)(uint)style.New & ~WsExAppWindow | WsExToolWindow;
                style.New = unchecked((int)(uint)next);
                Marshal.StructureToPtr(style, lParam, false);
                handled = true;
                break;
            case 0x0231: // WM_ENTERSIZEMOVE
                moving = true;
                Hold();
                break;
            case 0x0232: // WM_EXITSIZEMOVE
                moving = false;
                Hold();
                displaced = false;
                if (GetWindowRect(hwnd, out var dropped)) FitMinimum(dropped);
                Remember();
                break;
            case 0x02E0: // WM_DPICHANGED：WPF 会先自己缩放一次，等它做完再核对
                Dispatcher.InvokeAsync(ScaleChanged, DispatcherPriority.Background);
                break;
            case 0x007E: // WM_DISPLAYCHANGE
            case 0x001A when (long)wParam == 0x2F: // SPI_SETWORKAREA
                Dispatcher.InvokeAsync(DisplayChanged, DispatcherPriority.Background);
                break;
        }
        return IntPtr.Zero;
    }

    // ---- 位置 ----

    /// <summary>拔掉显示器时先挪到看得见的地方，但记着原来的位置，显示器回来后下次打开还在原处。</summary>
    private void DisplayChanged()
    {
        // 正拖着跨屏时不插手，松手后再记。
        if (final || !IsVisible || moving) return;
        Place();
    }

    /// <summary>Win+Shift+方向键把小窗送到缩放不同的屏幕时，没有拖动的通知。那是主人要的新位置，记下来，不拉回去。</summary>
    private void ScaleChanged()
    {
        if (final || !IsVisible || moving) return;
        var raw = new Box { Left = saved.Left, Top = saved.Top, Right = saved.Right, Bottom = saved.Bottom };
        var home = MonitorFromRect(ref raw, 0);
        if (placed && !displaced && home != IntPtr.Zero && home != MonitorFromWindow(Handle, 2) && GetWindowRect(Handle, out var now)) {
            FitMinimum(now);
            Remember();
            return;
        }
        Place();
    }

    private void Place()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero) return;
        var raw = new Box { Left = saved.Left, Top = saved.Top, Right = saved.Right, Bottom = saved.Bottom };
        bool known = raw.Right > raw.Left && raw.Bottom > raw.Top;
        var wanted = known ? Rescaled(raw) : Default();
        var target = Reachable(wanted);
        // 换算时会顺手收进剩下的屏幕，所以要拿没换算过的位置问「原来的地方还在不在」。不在就只算临时，不改记录。
        displaced = !Same(target, wanted) || known && !Same(Reachable(raw), raw);
        FitMinimum(target);
        for (int i = 0; i < 2; i++) {
            if (GetWindowRect(hwnd, out var now) && Same(now, target)) break;
            // 第一次移过去可能触发按新显示器缩放，第二次才定得住大小。
            SetWindowPos(hwnd, IntPtr.Zero, target.Left, target.Top, target.Right - target.Left, target.Bottom - target.Top, 0x0014); // NOZORDER | NOACTIVATE
        }
        placed = true;
    }

    private Box Default()
    {
        var monitor = MonitorFromWindow(nearby, 2);
        var info = new ScreenInfo { Size = Marshal.SizeOf<ScreenInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return new Box { Left = 80, Top = 80, Right = 500, Bottom = 720 };
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96d : 1;
        int width = (int)(420 * scale), height = Math.Min((int)(640 * scale), info.Work.Bottom - info.Work.Top);
        int left = info.Work.Right - width - (int)(28 * scale), top = info.Work.Top + (info.Work.Bottom - info.Work.Top - height) / 2;
        return new Box { Left = left, Top = top, Right = left + width, Bottom = top + height };
    }

    /// <summary>位置按像素记。那块屏幕的缩放变了，或换到缩放不同的屏幕，就按比例换算大小，再收进屏幕里。</summary>
    private Box Rescaled(Box box)
    {
        var monitor = MonitorFromRect(ref box, 2);
        var info = new ScreenInfo { Size = Marshal.SizeOf<ScreenInfo>() };
        if (GetDpiForMonitor(monitor, 0, out var dpi, out _) != 0 || dpi == saved.Dpi || !GetMonitorInfo(monitor, ref info)) return box;
        var work = info.Work;
        double scale = dpi / (double)saved.Dpi;
        int width = Math.Min((int)Math.Round((box.Right - box.Left) * scale), work.Right - work.Left);
        int height = Math.Min((int)Math.Round((box.Bottom - box.Top) * scale), work.Bottom - work.Top);
        int left = Math.Clamp(box.Left, work.Left, work.Right - width), top = Math.Clamp(box.Top, work.Top, work.Bottom - height);
        return new Box { Left = left, Top = top, Right = left + width, Bottom = top + height };
    }

    /// <summary>平时最窄 320，最矮放得下两三行字。放大显示的小屏幕连这么大都放不下时，最小尺寸让到工作区那么大，四边才都够得着。</summary>
    private void FitMinimum(Box box)
    {
        var monitor = MonitorFromRect(ref box, 2);
        var info = new ScreenInfo { Size = Marshal.SizeOf<ScreenInfo>() };
        if (GetDpiForMonitor(monitor, 0, out var dpi, out _) != 0 || dpi == 0 || !GetMonitorInfo(monitor, ref info)) return;
        MinWidth = Math.Min(LeastWidth, Math.Floor((info.Work.Right - info.Work.Left) * 96d / dpi));
        MinHeight = Math.Min(LeastHeight, Math.Floor((info.Work.Bottom - info.Work.Top) * 96d / dpi));
    }

    /// <summary>顶条还够得着就不动，主人可以故意把小窗搭在屏幕边上。够不着，或比屏幕还大，才收进最近的显示器。</summary>
    private static Box Reachable(Box box)
    {
        var info = new ScreenInfo { Size = Marshal.SizeOf<ScreenInfo>() };
        if (!GetMonitorInfo(MonitorFromRect(ref box, 2), ref info)) return box;
        var work = info.Work;
        bool fits = box.Right - box.Left <= work.Right - work.Left && box.Bottom - box.Top <= work.Bottom - work.Top;
        if (fits && Math.Min(box.Right, work.Right) - Math.Max(box.Left, work.Left) >= 120 && box.Top >= work.Top - 4 && box.Top <= work.Bottom - 48) return box;
        int width = Math.Min(box.Right - box.Left, work.Right - work.Left), height = Math.Min(box.Bottom - box.Top, work.Bottom - work.Top);
        int left = Math.Clamp(box.Left, work.Left, work.Right - width), top = Math.Clamp(box.Top, work.Top, work.Bottom - height);
        return new Box { Left = left, Top = top, Right = left + width, Bottom = top + height };
    }

    private static bool Same(Box a, Box b) => a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

    private void Remember()
    {
        if (!placed || displaced || !GetWindowRect(Handle, out var box)) return;
        var dpi = (int)GetDpiForWindow(Handle);
        if (dpi <= 0) dpi = 96;
        if (dpi == saved.Dpi && box.Left == saved.Left && box.Top == saved.Top && box.Right == saved.Right && box.Bottom == saved.Bottom) return;
        saved = saved with { Left = box.Left, Top = box.Top, Right = box.Right, Bottom = box.Bottom, Dpi = dpi };
        Save();
    }

    private static Saved Load(string file)
    {
        var fresh = new Saved(0, 0, 0, 0);
        try {
            if (!File.Exists(file) || JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) is not { } read) return fresh;
            return read with {
                Dpi = read.Dpi is >= 72 and <= 960 ? read.Dpi : 96,
                Opacity = Math.Clamp(read.Opacity, 0, 100),
                Ink = Inks.Any(i => i.Color == read.Ink) ? read.Ink : "",
                Zoom = ReadingPage.ZoomLevels.Contains(read.Zoom) ? read.Zoom : 100,
                Paper = read.Paper is { Length: 6 } paper && paper.All(char.IsAsciiHexDigit) ? paper : fresh.Paper
            };
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return fresh; }
    }

    private void Save()
    {
        try {
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(saved));
            File.Move(file + ".tmp", file, true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
#endif
