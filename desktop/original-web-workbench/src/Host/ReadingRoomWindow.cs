#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Haoduoyu.OriginalUi;

/// <summary>
/// 书房大窗口：和工作台同时开着的另一扇普通窗口，有自己的任务栏图标。
/// 和工作台、阅读小窗共用同一份 WebView2 资料，登录、书和进度是同一份。
/// </summary>
internal sealed class ReadingRoomWindow : Window, IReadingPane
{
    internal sealed record Saved(int Left, int Top, int Right, int Bottom, bool Maximized = false, int Zoom = 100, string Paper = "FAF9F5");

    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Placement { public int Length, Flags, Show; public Pt Min, Max; public Box Normal; }
    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public int Id; }
    [StructLayout(LayoutKind.Sequential)] private struct PropertyValue { public ushort Type, R1, R2, R3; public IntPtr Value, More; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(in PropertyKey key, out PropertyValue value);
        void SetValue(in PropertyKey key, in PropertyValue value);
        void Commit();
    }
    [DllImport("shell32.dll", PreserveSig = false)] private static extern void SHGetPropertyStoreForWindow(IntPtr hwnd, in Guid id, out IPropertyStore store);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hwnd, ref Placement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hwnd, ref Placement placement);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private readonly WebView2 browser = new() { AllowExternalDrop = false, AllowDrop = false };
    private readonly StackPanel problem;
    private readonly string file;
    private Saved saved;
    private bool final, plain;
    private string openTitle = "";
    private Task<bool>? closingTask;

    internal event Action? WorkbenchRequested;
    internal event Action? WidgetRequested;
    internal event Action<string>? ExternalRequested;
    /// <summary>网页说专注计时变了，转给别的窗口。</summary>
    internal event Action? FocusChanged;
    /// <summary>本人在这里往下读了。</summary>
    internal event Action? Moved;
    /// <summary>指针移进来，或窗口被叫到前面。</summary>
    internal event Action? Entered;
    /// <summary>窗口已经不见了，还在等书房把最后的位置写好。</summary>
    internal event Action? Gone;
    public WebView2 Browser => browser;
    public bool Behind { get; set; }
    internal CoreWebView2? Core => browser.CoreWebView2;

    internal ReadingRoomWindow(string folder)
    {
        file = Path.Combine(folder, "reading-room.json");
        saved = Load(file);
        Title = "书房";
        Icon = BookIcon();
        var work = SystemParameters.WorkArea;
        Width = Math.Min(1180, work.Width * .92); Height = Math.Min(860, work.Height * .92);
        MinWidth = 360; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"); FontSize = 14;

        problem = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24), Visibility = Visibility.Collapsed };
        problem.Children.Add(new TextBlock { Text = "书房暂时打不开，联网后再试。", TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 12) });
        var retry = new Button { Content = "重试", HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(18, 5, 18, 5) };
        AutomationProperties.SetName(retry, "重新打开书房");
        retry.Click += (_, _) => Reload("");
        problem.Children.Add(retry);
        var body = new Grid();
        body.Children.Add(browser);
        body.Children.Add(problem);
        Content = body;
        ApplyPaper();

        SourceInitialized += (_, _) => { StandApart(); Place(); ApplyPaper(); };
        Activated += (_, _) => Entered?.Invoke();
        SystemParameters.StaticPropertyChanged += SystemLookChanged;
        Closing += (_, e) => {
            Remember();
            if (final || Dispatcher.HasShutdownStarted) return;
            // 先看不见，等书房把最后的位置写好再真的关。
            e.Cancel = true;
            _ = RetireAsync();
        };
        Closed += (_, _) => {
            SystemParameters.StaticPropertyChanged -= SystemLookChanged;
            browser.Dispose();
        };
    }

    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>任务栏按程序编号归堆。给书房单独一个编号，它就和工作台各有各的图标。</summary>
    private void StandApart()
    {
        IPropertyStore? store = null;
        var text = Marshal.StringToCoTaskMemUni(App.ProductionWorkspaceName + ".Reading");
        try {
            SHGetPropertyStoreForWindow(Handle, new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), out store);
            var group = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
            // 固定到任务栏的话，点它会打开工作台而不是书房，所以先不让固定。这一项要在编号之前设。
            store.SetValue(new PropertyKey { Format = group, Id = 9 }, new PropertyValue { Type = 11, Value = -1 });
            store.SetValue(new PropertyKey { Format = group, Id = 5 }, new PropertyValue { Type = 31, Value = text });
            store.Commit();
        } catch (Exception ex) when (ex is COMException or ArgumentException or InvalidCastException) {
            System.Diagnostics.Trace.TraceWarning("书房没有单独的任务栏图标：" + ex.Message);
        } finally {
            Marshal.FreeCoTaskMem(text);
            if (store is not null) Marshal.ReleaseComObject(store);
        }
    }

    /// <summary>米白圆角底、深色摊开的书与橙色书签，与 book.svg 一致，和工作台的鱼一眼分得开。</summary>
    internal static ImageSource BookIcon()
    {
        var drawing = new DrawingVisual();
        using (var pen = drawing.RenderOpen()) {
            pen.PushTransform(new ScaleTransform(64d / 48d, 64d / 48d));
            pen.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0xFA, 0xF7, 0xEF)), null, new Rect(0, 0, 48, 48), 11, 11);
            var line = new Pen(new SolidColorBrush(Color.FromRgb(0x28, 0x27, 0x25)), 3.1) { LineJoin = PenLineJoin.Round };
            pen.DrawGeometry(null, line, Geometry.Parse("M24 15 Q15 10 7.5 13 V35 Q16 32 24 37 Q32 32 40.5 35 V13 Q32 10 24 15 V37"));
            pen.DrawGeometry(new SolidColorBrush(Color.FromRgb(0xED, 0x75, 0x43)), null, Geometry.Parse("M29 9 H36 V25 L32.5 22 L29 25 Z"));
            pen.Pop();
        }
        var image = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        image.Render(drawing);
        image.Freeze();
        return image;
    }

    private static readonly Regex PraisePattern = new(
        @"[89]\.\d分|高分推荐|豆瓣|评分|推荐|力荐|口碑|畅销|热销|热卖|必读|获奖|大奖|得主|原著|同名|附赠|赠送|限量|重磅|销量|万册|万读者|榜首|上榜|年度|评价|盛赞|作序|全新|最新|首次|独家|代表作|神作|力作|作者|读者|感动|入选|茅盾文学奖|诺贝尔",
        RegexOptions.Compiled);
    private static readonly Regex VolumeOnlyPattern = new(
        @"^(?:(?:套装|全套|全|共)*第?\s*[\d〇零一二三四五六七八九十百两]+(?:\s*[-—–~～至]\s*[\d〇零一二三四五六七八九十百两]+)?\s*[卷册部集辑季话編编篇]|(?:卷|vol\.?)\s*[\d〇零一二三四五六七八九十百两]+|(?:套装|全套|共)*[上中下]{1,3}(?:[卷册部篇集编]|$)|全集|合集|选集)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex VersionSuffixPattern = new(
        @"(?:版|版本|单行本|全本|足本|译本|注本|评本|绘本|未删节?|精装|平装|修订|增订|套装)$",
        RegexOptions.Compiled);
    private static readonly Regex PieceSplitPattern = new(@"[，,、。；;：:·・|｜/！!？?\s]+", RegexOptions.Compiled);
    private static readonly Regex ColonPattern = new(@"[：:]|——", RegexOptions.Compiled);
    private static readonly Regex GapPattern = new(@"[\s，,。！!|｜]+", RegexOptions.Compiled);
    private static readonly Regex TrailingPunctPattern = new(@"[\s，,。；;：:、·—–-]+$", RegexOptions.Compiled);
    private static readonly Regex UnwrapBracketsPattern = new(@"^\[[^\[\]]+\]\s*\[([^\[\]]+)\]\s*(.*)$", RegexOptions.Compiled | RegexOptions.Singleline);

    private static bool IsVersionOnly(string text) => text.Length <= 10 && !PraisePattern.IsMatch(text) && VersionSuffixPattern.IsMatch(text);
    private static List<string> KeptParts(string text) =>
        PieceSplitPattern.Split(text).Where(p => p.Length > 0 && (VolumeOnlyPattern.IsMatch(p) || IsVersionOnly(p))).ToList();

    /// <summary>与网页 shelf.mjs shortTitle 对齐：只去掉含评分营销的括号、冒号和空格后缀，保留正常冒号副标题、版次与卷号。</summary>
    internal static string ShortTitle(string? title)
    {
        var whole = (title ?? "").Trim();
        if (whole.Length == 0) return whole;
        const string openChars = "（(【[〔", shutChars = "）)】]〕";
        if (openChars.Contains(whole[0])) {
            var m = UnwrapBracketsPattern.Match(whole);
            if (!m.Success) return whole;
            var name = m.Groups[1].Value;
            var tail = m.Groups[2].Value;
            if (name.Length == 0 || !Regex.IsMatch(name, @"[^\d卷第册部集话vol\s]", RegexOptions.IgnoreCase) || IsVersionOnly(name) || VolumeOnlyPattern.IsMatch(name))
                return whole;
            return Regex.Replace(name.Trim() + " " + Regex.Replace(tail, @"[\[\]]+", " "), @"\s+", " ").Trim();
        }
        var output = "";
        var plainText = "";
        var done = false;
        var spare = new List<string>();
        void Flush()
        {
            var text = plainText;
            plainText = "";
            if (done) { spare.AddRange(KeptParts(text)); return; }
            var first = output.Length > 0 ? 0 : Math.Min(1, text.Length);
            var colon = ColonPattern.Match(text, first);
            if (colon.Success) {
                var tail = text[(colon.Index + colon.Length)..];
                if (PraisePattern.IsMatch(tail)) {
                    spare.AddRange(KeptParts(tail));
                    text = text[..colon.Index];
                    done = true;
                }
            }
            foreach (Match gap in GapPattern.Matches(text)) {
                var head = text[..gap.Index];
                var tail = text[(gap.Index + gap.Length)..];
                if ((output.Length > 0 || head.Length > 0) && PraisePattern.IsMatch(tail) && !PraisePattern.IsMatch(head)) {
                    var nextToken = GapPattern.Split(tail).FirstOrDefault() ?? "";
                    if (!PraisePattern.IsMatch(nextToken) && !Regex.IsMatch(gap.Value, @"[，,。！!]")) continue;
                    spare.AddRange(KeptParts(tail));
                    text = head;
                    done = true;
                    break;
                }
            }
            output += text;
        }
        for (int i = 0; i < whole.Length; i++) {
            if (!openChars.Contains(whole[i])) { plainText += whole[i]; continue; }
            int depth = 1, end = i + 1;
            while (end < whole.Length && depth > 0) {
                if (openChars.Contains(whole[end])) depth++;
                else if (shutChars.Contains(whole[end])) depth--;
                end++;
            }
            var inside = whole.Substring(i + 1, (depth > 0 ? end : end - 1) - (i + 1)).Trim();
            Flush();
            if (!done && inside.Length <= 16 && !PraisePattern.IsMatch(inside) && depth == 0) output += whole[i..end];
            else {
                var parts = KeptParts(inside);
                if (!done && parts.Count > 0) output += "（" + string.Join("，", parts) + "）";
                else spare.AddRange(parts);
            }
            i = end - 1;
        }
        Flush();
        output = TrailingPunctPattern.Replace(output, "");
        var extra = spare.Distinct(StringComparer.Ordinal).Where(p => !output.Contains(p, StringComparison.Ordinal)).ToList();
        return (output.Length > 0 ? output : whole) + (output.Length > 0 && extra.Count > 0 ? "（" + string.Join("，", extra) + "）" : "");
    }

    /// <summary>读书时原生窗口标题只保留《短书名》，书架页（含「书房 · 好多鱼」）保持「书房」。</summary>
    internal static string NormalizeWindowTitle(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return "书房";
        foreach (var suffix in new[] { " · 好多鱼书房", " — 好多鱼书房", " - 好多鱼书房", " | 好多鱼书房", "—好多鱼书房", "-好多鱼书房", " · 好多鱼", " — 好多鱼", " - 好多鱼", " | 好多鱼" }) {
            if (text.EndsWith(suffix, StringComparison.Ordinal)) {
                text = text[..^suffix.Length].Trim();
                break;
            }
        }
        if (text.Length == 0 || text is "书房" or "好多鱼书房") return "书房";
        var inner = text.StartsWith('《') && text.EndsWith('》') && text.Length >= 2 ? text[1..^1].Trim() : text;
        if (inner.Length == 0 || inner is "书房" or "好多鱼书房") return "书房";
        return $"《{ShortTitle(inner)}》";
    }

    /// <summary>叫到最前面。最小化了就还原，最大化的仍是最大化，页面不重新载入。</summary>
    internal void BringForward()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();
        browser.Focus();
    }

    /// <summary>书搬去小窗了，这里先让开。</summary>
    internal void StepAside() => WindowState = WindowState.Minimized;

    /// <param name="old">网站还是不会分窗口的旧版。</param>
    internal async Task StartAsync(CoreWebView2Environment environment, bool old)
    {
        plain = old;
        await browser.EnsureCoreWebView2Async(environment);
        if (final) return;
        var core = browser.CoreWebView2;
        ReadingPage.Guard(core, true, () => Dispatcher.InvokeAsync(() => WorkbenchRequested?.Invoke()), uri => ExternalRequested?.Invoke(uri));
        browser.ZoomFactor = saved.Zoom / 100d;
        ReadingPage.Listen(core, OnPage);
        core.DocumentTitleChanged += (_, _) => { if (ReadingPage.IsReading(core.Source) && core.DocumentTitle is { Length: > 0 } title) Title = NormalizeWindowTitle(title); };
        core.NavigationCompleted += (_, e) => {
            if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) ShowProblem(!e.IsSuccess);
        };
        core.ProcessFailed += (_, e) => {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.BrowserProcessExited) ShowProblem(true);
        };
        await core.AddScriptToExecuteOnDocumentCreatedAsync(await ReadingPage.ScriptAsync("ReadingRoomJs"));
        if (!final) core.Navigate(ReadingPage.Address);
    }

    private void OnPage(string message)
    {
        switch (message) {
            case "open-workbench": WorkbenchRequested?.Invoke(); return;
            case "focus-changed": FocusChanged?.Invoke(); return;
            case "reading:widget": WidgetRequested?.Invoke(); return;
            case "reading:moved": Moved?.Invoke(); return;
            case "reading:entered": Entered?.Invoke(); return;
            case "reading:ready":
                ReadingPage.Tell(Core, new { kind = "reading-open", title = openTitle, plain });
                openTitle = "";
                return;
            case "reading:zoom:in": Zoom(1); return;
            case "reading:zoom:out": Zoom(-1); return;
            case "reading:zoom:reset": Zoom(0); return;
        }
        const string paper = "reading:paper:";
        if (message.StartsWith(paper, StringComparison.Ordinal) && message.Length == paper.Length + 6 &&
            message[paper.Length..].ToUpperInvariant() is var color && color.All(char.IsAsciiHexDigit) && color != saved.Paper) {
            saved = saved with { Paper = color };
            ApplyPaper();
        }
    }

    /// <summary>重新载入，再打开原来那本，停在最新的位置。</summary>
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
    }

    private void Zoom(int step)
    {
        var next = ReadingPage.NextZoom(saved.Zoom, step);
        saved = saved with { Zoom = next };
        browser.ZoomFactor = next / 100d;
    }

    public Task<bool> ClosePageAsync(int timeoutMs = 1500) => closingTask ??= ReadingPage.CloseAsync(Core, timeoutMs);

    private async Task RetireAsync()
    {
        if (!IsVisible) return;
        Hide();
        Gone?.Invoke();
        var handled = await ClosePageAsync(1500);
        await Task.Delay(handled ? 150 : 1000);
        CloseForGood();
    }

    /// <summary>立刻关掉，不等。退出登录、换账号、退出程序时用。</summary>
    internal void CloseForGood()
    {
        if (final) return;
        final = true;
        Close();
    }

    // ---- 样子和位置 ----

    private void SystemLookChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Dispatcher.InvokeAsync(ApplyPaper);
    private void ApplyPaper()
    {
        var value = Convert.ToInt32(saved.Paper, 16);
        var paper = Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        var system = SystemParameters.HighContrast;
        int dark = !system && paper.R * 299 + paper.G * 587 + paper.B * 114 < 128000 ? 1 : 0;
        Background = system ? SystemColors.WindowBrush : new SolidColorBrush(paper);
        Foreground = system ? SystemColors.WindowTextBrush : new SolidColorBrush(dark == 1 ? Color.FromRgb(0xC4, 0xCC, 0xC4) : Color.FromRgb(0x5B, 0x60, 0x56));
        browser.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, paper.R, paper.G, paper.B);
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero) return;
        DwmSetWindowAttribute(hwnd, OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) ? 20 : 19, ref dark, sizeof(int));
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        int caption = system ? -1 : paper.R | paper.G << 8 | paper.B << 16; // DWMWA_CAPTION_COLOR
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
    }

    private void Place()
    {
        if (saved.Right <= saved.Left || saved.Bottom <= saved.Top) return;
        // WINDOWPLACEMENT 由系统核对：原来的显示器不在了，会挪到看得见的地方。
        var placement = new Placement { Length = Marshal.SizeOf<Placement>(), Show = 0,
            Normal = new Box { Left = saved.Left, Top = saved.Top, Right = saved.Right, Bottom = saved.Bottom } };
        WindowStartupLocation = WindowStartupLocation.Manual;
        SetWindowPlacement(Handle, ref placement);
        if (saved.Maximized) WindowState = WindowState.Maximized;
    }

    private void Remember()
    {
        var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(Handle, ref placement)) return;
        var box = placement.Normal;
        var maximized = WindowState == WindowState.Maximized || WindowState == WindowState.Minimized && (placement.Flags & 2) != 0;
        saved = saved with { Left = box.Left, Top = box.Top, Right = box.Right, Bottom = box.Bottom, Maximized = maximized };
        try {
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(saved));
            File.Move(file + ".tmp", file, true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static Saved Load(string file)
    {
        var fresh = new Saved(0, 0, 0, 0);
        try {
            if (!File.Exists(file) || JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) is not { } read) return fresh;
            return read with {
                Zoom = ReadingPage.ZoomLevels.Contains(read.Zoom) ? read.Zoom : 100,
                Paper = read.Paper is { Length: 6 } paper && paper.All(char.IsAsciiHexDigit) ? paper : fresh.Paper
            };
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return fresh; }
    }
}
#endif
