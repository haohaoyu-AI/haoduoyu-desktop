#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

/// <summary>
/// 三样东西分得开：主窗口是工作台，书房是另一扇普通窗口，阅读小窗挂在桌面上。
/// 工作台里点「书房」打开或叫回书房，书房里点「工作台」只把主窗口叫到前面，谁也不关谁。
/// 三个窗口用同一个 WebView2 环境，登录和本机阅读进度本来就是同一份，不另存凭据。
/// </summary>
internal sealed partial class OriginalUiWindow
{
    private const int ReadingId = 0x41d4, ReadingFocusId = 0x41d5;
    private CoreWebView2Environment? websiteEnvironment;
    private ReadingWidgetWindow? readingWindow;
    private ReadingRoomWindow? roomWindow;
    // readingKept：关主窗口时是书房或小窗让程序留下来的，这段时间托盘图标一直在，不会找不到程序。
    // closeWhenRoomCloses：主窗口已经点了关闭，书房还开着，等书房也关了再接着关。
    private bool readingBusy, readingKept, readingTaken, closeWhenRoomCloses;
    private DateTime movedAt;
    internal ReadingWidgetWindow? ReadingWidget => readingWindow;
    internal ReadingRoomWindow? ReadingRoom => roomWindow;

    // 先向网页报到：这个程序会分窗口。新网页听到就只发消息，不在页面里开书房。
    // 网页自己还不会时（<html> 上没有 data-reading-windows），替它接住「书房」这一下点击。
    private const string DeskScript = """
        if(self===top && location.origin==='https://haoduoyu.xyz'){
          Object.defineProperty(window,'__haoduoyuWindows',{value:Object.freeze({version:1,kind:'desk'})});
          const post=chrome.webview.postMessage.bind(chrome.webview);
          addEventListener('click',e=>{
            if(document.documentElement.dataset.readingWindows==='1' || !e.target.closest?.('[data-action="open-reading"]'))return;
            e.preventDefault();
            e.stopImmediatePropagation();
            post('open-reading-room');
          },true);
        }
        """;

    private async Task InstallReadingEntryAsync(CoreWebView2 core, CoreWebView2Environment environment)
    {
        websiteEnvironment = environment;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(DeskScript);
        core.WebMessageReceived += (_, e) => {
            if (IsWebsite(e.Source) && core.Source == e.Source && e.WebMessageAsJson == "\"open-reading-room\"") _ = OpenRoomAsync();
        };
        IsVisibleChanged += (_, _) => UpdateTrayPresence();
        Closed += (_, _) => {
            foreach (var window in Application.Current.Windows.OfType<ReadingWidgetWindow>().ToArray()) window.CloseForGood();
            foreach (var window in Application.Current.Windows.OfType<ReadingRoomWindow>().ToArray()) window.CloseForGood();
        };
        if (captureSource is null) return;
        readingTaken = !RegisterHotKey(captureSource.Handle, ReadingId, 0x4003, 0x42);
        RegisterHotKey(captureSource.Handle, ReadingFocusId, 0x4007, 0x42);
        captureSource.AddHook(ReadingHook);
        Closed += (_, _) => {
            UnregisterHotKey(captureSource.Handle, ReadingId);
            UnregisterHotKey(captureSource.Handle, ReadingFocusId);
        };
        if (readingTaken) SetWebsiteSyncStatus(ShortcutProblems());
    }

    private IntPtr ReadingHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != 0x0312 || wParam.ToInt32() is not (ReadingId or ReadingFocusId)) return IntPtr.Zero;
        handled = true;
        _ = ToggleReadingAsync(wParam.ToInt32() == ReadingFocusId);
        return IntPtr.Zero;
    }

    // ---- 书房大窗口 ----

    /// <summary>有就叫到前面，停在原书原处；没有就开一个。连点几下也只有一个。</summary>
    internal async Task OpenRoomAsync()
    {
        if (failed || surfaceClosed || flushingClose || websiteEnvironment is not { } environment) return;
        if (roomWindow is { } open) { open.BringForward(); return; }
        // 没登录，或页面还没准备好：回主窗口去登录。书房不收集账号密码。
        if (loginPage || !websiteReady) { ShowWorkspace(); return; }
        // 收着的小窗把同一本书也开着，两边会互相抢进度，先放掉它。再打开小窗时接最新的位置。
        if (readingWindow is { IsVisible: false }) CloseReading();
        var window = new ReadingRoomWindow(Path.GetDirectoryName(profileDirectory)!);
        window.WorkbenchRequested += ShowWorkspace;
        window.WidgetRequested += () => _ = ShowReadingAsync(false, true);
        window.ExternalRequested += OpenExternal;
        window.FocusChanged += () => { if (websiteReady && !loginPage) ScheduleFocusRefresh(); PassFocus(window.Core); };
        window.Moved += () => _ = MovedAsync(window);
        window.Entered += () => _ = CatchUpAsync(window);
        window.Gone += () => {
            if (roomWindow != window) return;
            roomWindow = null;
            UpdateTrayPresence();
            // 主窗口早就点过关闭了，这时照平时那样接着关：挂件或小窗该留的还会留着。
            if (IsVisible || !closeWhenRoomCloses && !(closeWhenWidgetCloses && stickyWindow is null)) return;
            closeWhenRoomCloses = readingKept = false;
            _ = Dispatcher.InvokeAsync(Close);
        };
        roomWindow = window;
        window.Show();
        window.BringForward();
        UpdateTrayPresence();
        try {
            var fresh = await Core.ExecuteScriptAsync("document.documentElement.dataset.readingWindows==='1'") == "true";
            if (roomWindow == window) await window.StartAsync(environment, !fresh);
        } catch (Exception ex) when (ex is InvalidOperationException or COMException) {
            System.Diagnostics.Trace.TraceWarning("书房没有打开：" + ex.Message);
            if (roomWindow != window || surfaceClosed) return;
            CloseRoom();
            ShowWorkspace();
            SetWebsiteSyncStatus("书房暂时打不开，请稍后再试。");
        }
    }

    /// <summary>立刻关掉书房，不等。退出登录、换账号时用，屏幕上不留正文。</summary>
    private void CloseRoom()
    {
        var window = roomWindow;
        roomWindow = null;
        window?.CloseForGood();
        UpdateTrayPresence();
    }

    // ---- 同一本书在两个窗口里 ----

    /// <summary>在一个窗口里往下读了：收着的小窗直接放掉，开着的那个记下「位置旧了」，用它之前先跟上。</summary>
    private async Task MovedAsync(IReadingPane from)
    {
        movedAt = DateTime.UtcNow;
        IReadingPane? other = from == readingWindow ? roomWindow : readingWindow;
        if (other is null || other.Behind) return;
        if (other is ReadingWidgetWindow { IsVisible: false }) { CloseReading(); return; }
        var title = await ReadingPage.TitleAsync(from.Browser);
        if (title.Length == 0 || await ReadingPage.TitleAsync(other.Browser) != title || other != roomWindow && other != readingWindow) return;
        other.Behind = true;
        ReadingPage.Tell(other.Browser.CoreWebView2, new { kind = "reading-behind", on = true });
    }

    private async Task CatchUpAsync(IReadingPane pane)
    {
        if (!pane.Behind) return;
        pane.Behind = false;
        await SavedAsync();
        if (pane != roomWindow && pane != readingWindow) return;
        var title = await ReadingPage.TitleAsync(pane.Browser);
        // 有没写完的话或开着面板就不动它，免得丢字。位置不一样时，网页下次打开会问。
        if (title.Length > 0 && !await ReadingPage.BusyAsync(pane.Browser)) pane.Reload(title);
        else ReadingPage.Tell(pane.Browser.CoreWebView2, new { kind = "reading-behind", on = false });
    }

    /// <summary>网页在停下来 850 毫秒后才存位置，等它存好。</summary>
    private async Task SavedAsync()
    {
        while (TimeSpan.FromMilliseconds(1100) - (DateTime.UtcNow - movedAt) is { Ticks: > 0 } rest) await Task.Delay(rest);
    }

    /// <summary>专注计时在一个窗口里变了，告诉其余几个。</summary>
    private void PassFocus(CoreWebView2? from)
    {
        foreach (var core in new[] { websiteReady ? Core : null, roomWindow?.Core, readingWindow?.Core })
            if (core is not null && core != from) ReadingPage.Pass(core, "focus-changed");
    }

    // ---- 阅读小窗 ----

    /// <summary>Ctrl+Alt+B 和托盘：开着就收起，收着就在原处打开。加 Shift 时把键盘也交给正文。</summary>
    internal Task ToggleReadingAsync(bool focus)
    {
        if (readingWindow is not { IsVisible: true } open) return ShowReadingAsync(focus);
        if (focus && !open.IsActive) open.TakeFocus(); else open.HideQuietly();
        return Task.CompletedTask;
    }

    /// <param name="move">从书房里点的「小窗」：把正在读的书搬过去，书房最小化。</param>
    internal async Task ShowReadingAsync(bool focus, bool move = false)
    {
        if (readingBusy || failed || surfaceClosed || flushingClose || websiteEnvironment is not { } environment) return;
        // 没登录，或页面还没准备好：回主窗口去登录。小窗不收集账号密码。
        if (loginPage || !websiteReady && readingWindow is null) { ShowWorkspace(); return; }
        readingBusy = true;
        try {
            var title = roomWindow is { } room ? await ReadingPage.TitleAsync(room.Browser) : "";
            if (readingWindow is { } old) {
                if (!move || title.Length == 0 || await ReadingPage.TitleAsync(old.Browser) == title) {
                    old.ShowQuietly(focus);
                    if (move) roomWindow?.StepAside();
                    if (await old.NeedsReloadAsync() && old == readingWindow) old.Reload("");
                    else await CatchUpAsync(old);
                    return;
                }
                CloseReading();
            }
            // 书房那边刚翻过的，等它存好再打开，才接得上。
            if (title.Length > 0) await SavedAsync();
            if (surfaceClosed || loginPage || flushingClose) return;
            var window = new ReadingWidgetWindow(Path.GetDirectoryName(profileDirectory)!, new WindowInteropHelper(this).Handle);
            window.WorkbenchRequested += ShowWorkspace;
            window.ExternalRequested += OpenExternal;
            window.FocusChanged += () => { if (websiteReady && !loginPage) ScheduleFocusRefresh(); PassFocus(window.Core); };
            window.Moved += () => _ = MovedAsync(window);
            window.Entered += () => _ = CatchUpAsync(window);
            window.IsVisibleChanged += (_, _) => UpdateTrayPresence();
            readingWindow = window;
            window.ShowQuietly(focus);
            if (move) roomWindow?.StepAside();
            try { await window.StartAsync(environment, title); }
            catch (Exception ex) when (ex is InvalidOperationException or COMException) {
                if (readingWindow == window) CloseReading();
                System.Diagnostics.Trace.TraceWarning("阅读小窗没有打开：" + ex.Message);
                SetWebsiteSyncStatus("阅读小窗暂时打不开，请稍后再试。");
            }
        } finally { readingBusy = false; }
    }

    /// <summary>立刻关掉小窗，不等。退出登录、换账号时用，屏幕上不留正文。</summary>
    private void CloseReading()
    {
        var window = readingWindow;
        readingWindow = null;
        window?.CloseForGood();
        UpdateTrayPresence();
    }

    /// <summary>退出程序前先收起书房和小窗，共享并等待每个窗口（含已隐藏的书房与已收起的小窗）的关窗落盘任务。</summary>
    private async Task SettleReadingAsync()
    {
        var panes = Application.Current.Windows.OfType<IReadingPane>().ToArray();
        var hadVisible = false;
        foreach (var pane in panes) {
            if (pane is Window { IsVisible: true } window) { window.Hide(); hadVisible = true; }
        }
        var closing = panes.Select(pane => pane.ClosePageAsync(1500)).ToArray();
        var results = closing.Length > 0 ? await Task.WhenAll(closing) : Array.Empty<bool>();
        // 仍有旧版网页或未确认完成落盘的窗口时，保留兜底等待。
        if ((hadVisible || panes.Length > 0) && results.Any(ok => !ok)) await Task.Delay(400);
    }

    /// <summary>主窗口不在、只剩书房或小窗时，托盘图标要在，否则就没有地方找回工作台了。</summary>
    private void UpdateTrayPresence()
    {
        if (tray is null || surfaceClosed) return;
        tray.Visible = preferences.Resident || !IsVisible && (readingWindow is not null || roomWindow is not null || readingKept);
    }
}
#endif
