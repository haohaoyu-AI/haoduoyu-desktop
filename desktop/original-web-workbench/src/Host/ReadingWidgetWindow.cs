#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
/// 平时只有正文；顶上留一条和纸同色的窄边，移上去或用 Tab 走到时才出现几个小钮。
/// 收起只是隐藏窗口，页面留着，再打开就在原处。
/// </summary>
internal sealed class ReadingWidgetWindow : Window
{
    internal const string Address = "https://haoduoyu.xyz/reading/";
    private static readonly int[] ZoomLevels = [75, 85, 100, 110, 125, 150, 175, 200];
    private const int MinOpacity = 30;
    private const double Edge = 5, StripHeight = 26, LeastWidth = 320, LeastHeight = 480;
    private const int GwlExStyle = -20, GwlStyle = -16;
    private const long WsExLayered = 0x80000, WsExToolWindow = 0x80, WsExAppWindow = 0x40000, WsMaximizeBox = 0x10000;

    internal sealed record Saved(int Left, int Top, int Right, int Bottom, bool Pinned = false, int Opacity = 100, int Zoom = 100, string Paper = "F8F4E9", int Dpi = 96);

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
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private readonly WebView2 browser = new() { AllowExternalDrop = false, AllowDrop = false };
    private readonly Border strip;
    private readonly DockPanel tools;
    private readonly ToggleButton pin;
    private readonly Slider opacity;
    private readonly StackPanel problem;
    private readonly DispatcherTimer pointerWatch = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly string file;
    private readonly IntPtr nearby;
    private Saved saved;
    private bool placed, displaced, final, pageTools, moving;
    private string openTitle = "";

    /// <summary>点「返回工作台」，不论是顶条上的钮还是书房页里自己的那个。</summary>
    internal event Action? WorkbenchRequested;
    /// <summary>书房页里点了站外链接，交给系统浏览器。</summary>
    internal event Action<string>? ExternalRequested;
    internal CoreWebView2? Core => browser.CoreWebView2;
    internal WebView2 Browser => browser;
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
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(Edge), GlassFrameThickness = new Thickness(0),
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
        var home = Tool("工作台", "关掉小窗，回到工作台", () => WorkbenchRequested?.Invoke());
        AutomationProperties.SetName(home, "返回工作台");
        var fold = Tool("收起", "收起 · Esc 或 Ctrl+Alt+B，再按 Ctrl+Alt+B 回到原处", HideQuietly);
        pin = new ToggleButton { Content = "置顶", ToolTip = "一直放在其他窗口上面", Style = quiet, IsChecked = saved.Pinned };
        // 读屏软件切换时没有 Click，只有选中状态会变。
        void Pin() { Topmost = pin.IsChecked == true; saved = saved with { Pinned = Topmost }; Save(); }
        pin.Checked += (_, _) => Pin();
        pin.Unchecked += (_, _) => Pin();
        opacity = new Slider { Minimum = MinOpacity, Maximum = 100, Value = saved.Opacity, SmallChange = 5, LargeChange = 10,
            TickFrequency = 5, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Width = 76,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
        AutomationProperties.SetName(opacity, "不透明度");
        opacity.ValueChanged += (_, _) => {
            saved = saved with { Opacity = (int)Math.Round(opacity.Value) };
            DescribeOpacity(); ApplyOpacity(); Save();
        };
        DescribeOpacity();
        tools = new DockPanel { Opacity = 0, LastChildFill = false };
        foreach (var (item, side) in new (UIElement, Dock)[] { (home, Dock.Left), (opacity, Dock.Left), (fold, Dock.Right), (pin, Dock.Right) }) {
            DockPanel.SetDock(item, side);
            tools.Children.Add(item);
        }
        strip = new Border { Height = StripHeight, Child = tools };
        strip.MouseEnter += (_, _) => { ShowTools(); Tell(new { kind = "reading-strip", on = true }); };
        strip.MouseLeave += (_, _) => { if (!strip.IsMouseCaptureWithin) LeaveStrip(); };
        strip.LostMouseCapture += (_, _) => { if (!strip.IsMouseOver) LeaveStrip(); };
        strip.IsKeyboardFocusWithinChanged += (_, _) => ShowTools();
        strip.MouseLeftButtonDown += (_, e) => {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            DragMove();
            browser.Focus(); // 拖完接着用方向键翻页，Esc 也还在正文里
        };

        problem = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24), Visibility = Visibility.Collapsed };
        problem.Children.Add(new TextBlock { Text = "书房暂时打不开，联网后再试。", TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, FontSize = 14, Margin = new Thickness(0, 0, 0, 12) });
        var retry = Tool("重试", "重新打开书房", Reload);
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
            HwndSource.FromHwnd(hwnd)?.AddHook(OnMessage);
            // 双击、Win+↑、拖到屏幕顶都不会把小窗变成全屏。
            SetWindowLongPtr(hwnd, GwlStyle, (IntPtr)((long)GetWindowLongPtr(hwnd, GwlStyle) & ~WsMaximizeBox));
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) {
                int round = 2;
                DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            }
            ApplyOpacity();
        };
        StateChanged += (_, _) => { if (WindowState != WindowState.Normal) WindowState = WindowState.Normal; };
        PreviewKeyDown += (_, e) => {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            HideQuietly();
        };
        SystemParameters.StaticPropertyChanged += SystemLookChanged;
        pointerWatch.Tick += (_, _) => WatchPointer();
        IsVisibleChanged += (_, _) => { if (!IsVisible) { pointerWatch.Stop(); Rest(); } };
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
        if (!IsVisible) Show();
        // 跨不同缩放的显示器时，窗口第一次露面会再按新缩放调一次大小，所以露面后再核对一次。
        Place();
        if (!Topmost) {
            // 从隐藏恢复时可能压在别的窗口下面：提到最上面，但不激活。
            const uint quietly = 0x0001 | 0x0002 | 0x0010; // NOSIZE | NOMOVE | NOACTIVATE
            SetWindowPos(Handle, -1, 0, 0, 0, 0, quietly);
            SetWindowPos(Handle, -2, 0, 0, 0, 0, quietly);
        }
        pointerWatch.Start();
        if (focus) TakeFocus();
    }

    internal void TakeFocus()
    {
        Activate();
        browser.Focus();
    }

    internal void HideQuietly()
    {
        if (!IsVisible) return;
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

    /// <summary>先收起，等书房把最后的位置写好，再关掉。</summary>
    internal async Task RetireAsync()
    {
        HideQuietly();
        await Task.Delay(1000);
        CloseForGood();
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
        var settings = core.Settings;
        settings.AreHostObjectsAllowed = false;
        settings.AreDevToolsEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        browser.ZoomFactor = saved.Zoom / 100d;

        core.NavigationStarting += (_, e) => {
            if (IsReading(e.Uri)) return;
            e.Cancel = true;
            // 站内的其他地址都算「返回工作台」，不在小窗里打开。
            if (IsSite(e.Uri)) Dispatcher.InvokeAsync(() => WorkbenchRequested?.Invoke());
            else if (e.IsUserInitiated) ExternalRequested?.Invoke(e.Uri);
        };
        core.NewWindowRequested += (_, e) => {
            e.Handled = true;
            if (!e.IsUserInitiated) return;
            var uri = e.Uri;
            if (!IsSite(uri)) ExternalRequested?.Invoke(uri);
            else if (!IsReading(uri)) Dispatcher.InvokeAsync(() => WorkbenchRequested?.Invoke());
        };
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) => {
            e.SavesInProfile = false;
            e.State = CoreWebView2PermissionState.Deny;
            e.Handled = true;
        };
        core.ServerCertificateErrorDetected += (_, e) => e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        core.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        core.ClientCertificateRequested += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.ContextMenuRequested += (_, e) => {
            for (int i = e.MenuItems.Count - 1; i >= 0; i--)
                if (e.MenuItems[i].Name is not ("cut" or "copy" or "paste" or "selectAll" or "undo" or "redo")) e.MenuItems.RemoveAt(i);
            if (e.MenuItems.Count == 0) e.Handled = true;
        };
        core.WebMessageReceived += (_, e) => {
            if (!IsReading(e.Source) || core.Source != e.Source || e.WebMessageAsJson.Length > 60) return;
            string message;
            try { message = e.TryGetWebMessageAsString(); }
            catch (ArgumentException) { return; }
            OnPage(message);
        };
        core.NavigationCompleted += (_, e) => {
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            ShowProblem(!e.IsSuccess);
        };
        core.ProcessFailed += (_, e) => {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.BrowserProcessExited) ShowProblem(true);
        };
        using var stream = typeof(ReadingWidgetWindow).Assembly.GetManifestResourceStream("ReadingWidgetJs")!;
        using var reader = new StreamReader(stream);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(await reader.ReadToEndAsync());
        if (!final) core.Navigate(Address);
    }

    private void OnPage(string message)
    {
        switch (message) {
            case "reading:hide": HideQuietly(); return;
            case "reading:ready":
                Tell(new { kind = "reading-open", title = openTitle });
                openTitle = "";
                return;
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

    internal void Reload()
    {
        if (Core is not { } core) return;
        try {
            // 地址只差 #read 时，再次导航到同一页不会真的重载。
            if (IsReading(core.Source)) core.Reload(); else core.Navigate(Address);
        } catch (Exception ex) when (ex is InvalidOperationException or COMException) { ShowProblem(true); }
    }

    private void ShowProblem(bool failed)
    {
        if (final) return;
        problem.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        browser.Visibility = failed ? Visibility.Hidden : Visibility.Visible;
    }

    private void Tell(object message)
    {
        try { if (Core is { } core && IsReading(core.Source)) core.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
        catch (Exception ex) when (ex is InvalidOperationException or COMException) { }
    }

    private static bool IsSite(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.IdnHost == "haoduoyu.xyz" && uri.IsDefaultPort && uri.UserInfo.Length == 0;
    internal static bool IsReading(string? address) =>
        IsSite(address) && new Uri(address!).AbsolutePath is "/reading/" or "/reading/index.html";

    private void Zoom(int step)
    {
        var index = Math.Max(0, Array.IndexOf(ZoomLevels, saved.Zoom));
        var next = step == 0 ? 100 : ZoomLevels[Math.Clamp(index + step, 0, ZoomLevels.Length - 1)];
        if (next == saved.Zoom) return;
        saved = saved with { Zoom = next };
        browser.ZoomFactor = next / 100d;
        Save();
    }

    // ---- 顶条 ----

    private void ShowTools() => tools.Opacity = pageTools || strip.IsMouseOver || strip.IsMouseCaptureWithin || strip.IsKeyboardFocusWithin ? 1 : 0;
    private void LeaveStrip()
    {
        ShowTools();
        Tell(new { kind = "reading-strip", on = false });
    }
    private void Rest()
    {
        pageTools = false;
        tools.Opacity = 0;
        Tell(new { kind = "reading-rest" });
    }
    /// <summary>指针很快移出小窗时，网页不一定收得到离开的通知，工具会一直留着。看一眼指针在不在窗口里。</summary>
    private void WatchPointer()
    {
        if (!ToolsShown || strip.IsMouseCaptureWithin || strip.IsKeyboardFocusWithin) return;
        if (GetCursorPos(out var at) && GetWindowRect(Handle, out var box) &&
            (at.X < box.Left || at.X >= box.Right || at.Y < box.Top || at.Y >= box.Bottom)) Tell(new { kind = "reading-rest" });
    }

    // ---- 样子 ----

    private void SystemLookChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.InvokeAsync(ApplyPaper);
    private void ApplyPaper()
    {
        var value = Convert.ToInt32(saved.Paper, 16);
        var paper = Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        var dark = paper.R * 299 + paper.G * 587 + paper.B * 114 < 128000;
        if (SystemParameters.HighContrast) {
            Background = SystemColors.WindowBrush; Foreground = SystemColors.WindowTextBrush;
        } else {
            Background = new SolidColorBrush(paper);
            Foreground = new SolidColorBrush(dark ? Color.FromRgb(0xC4, 0xCC, 0xC4) : Color.FromRgb(0x5B, 0x60, 0x56));
        }
        // 透明的条收不到鼠标，要铺上和窗口一样的底色。
        strip.Background = Background;
        browser.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, paper.R, paper.G, paper.B);
    }

    private void DescribeOpacity() => opacity.ToolTip = "不透明度 " + saved.Opacity + "%";
    private void ApplyOpacity()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero) return;
        // 样式的增减都在 OnMessage 里补：WPF 会把它不认识的 WS_EX_LAYERED 抹掉。
        SetWindowLongPtr(hwnd, GwlExStyle, GetWindowLongPtr(hwnd, GwlExStyle));
        if (saved.Opacity < 100) SetLayeredWindowAttributes(hwnd, 0, (byte)Math.Round(255 * saved.Opacity / 100d), 2);
    }

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message) {
            case 0x007C when unchecked((int)(long)wParam) == GwlExStyle: // WM_STYLECHANGING
                var style = Marshal.PtrToStructure<StyleChange>(lParam);
                // 工具窗口不进 Alt+Tab 和任务视图，那里会露出正文的缩略图。
                var next = (long)(uint)style.New & ~WsExAppWindow & ~WsExLayered | WsExToolWindow;
                if (saved.Opacity < 100) next |= WsExLayered;
                style.New = unchecked((int)(uint)next);
                Marshal.StructureToPtr(style, lParam, false);
                handled = true;
                break;
            case 0x0231: // WM_ENTERSIZEMOVE
                moving = true;
                break;
            case 0x0232: // WM_EXITSIZEMOVE
                moving = false;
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

    /// <summary>平时最小 320×480。放大显示的小屏幕连这么大都放不下时，最小尺寸让到工作区那么大，顶条和底栏才都够得着。</summary>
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
                Opacity = Math.Clamp(read.Opacity, MinOpacity, 100),
                Zoom = ZoomLevels.Contains(read.Zoom) ? read.Zoom : 100,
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
