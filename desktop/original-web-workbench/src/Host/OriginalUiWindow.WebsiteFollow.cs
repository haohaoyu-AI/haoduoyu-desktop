#if DESKTOP_PRODUCTION
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

/// <summary>跟上网站：网站发版后，网站自己的 Service Worker 在后台装好新版；桌面端在开屏时或主人没在看时
/// 重新载入页面，打开就是新版。正在输入的字、打开的对话框、没存的草稿和录音都会让它等下一次。</summary>
internal sealed partial class OriginalUiWindow
{
    private static readonly TimeSpan FollowProbeInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FollowAwayDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan FollowStartupGrace = TimeSpan.FromSeconds(30);
    private readonly DispatcherTimer followTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private DateTime nextFollowProbe = DateTime.MinValue;
    private DateTime firstRevealAt = DateTime.MinValue;
    private DateTime? deactivatedAt;
    private string? followTarget, followedTarget;
    private bool followInstalling, followBusy;
    private int websiteCalls;

    private sealed record WebsiteShell(string Page, string Active, bool Installing)
    {
        public bool Newer => IsShellVersion(Page) && IsShellVersion(Active) && Page != Active;
    }

    // 读网站 Service Worker：本页的版本、已装好可用的版本（网站 sw.js 的 ACTIVE 记录），以及是否正在装新版。
    // update 时让浏览器重新核对 /sw.js（静态文件，不碰数据库）；新版装好后网站自己 1.5 秒内启用，这里只是不再等。
    private const string ShellProbe = """
        (async (update, wait) => {
          if (location.origin !== 'https://haoduoyu.xyz' || self !== top) return null;
          const valid = /^[a-f0-9]{64}$/;
          const page = document.querySelector('meta[name="haoduoyu-shell-version"]')?.content || '';
          const registration = await navigator.serviceWorker?.getRegistration('/').catch(() => null);
          if (!registration) return { page, active: '', installing: false };
          if (update) await registration.update().catch(() => {});
          const installing = () => !!(registration.installing || registration.waiting);
          for (const end = Date.now() + wait; installing() && Date.now() < end;) {
            registration.waiting?.postMessage({ type: 'HAODUOYU_SHELL_ACTIVATE' });
            await new Promise(done => setTimeout(done, 250));
          }
          let active = '';
          try {
            if (await caches.has('haoduoyu-shell-clients-v1')) {
              const record = await (await caches.open('haoduoyu-shell-clients-v1')).match(location.origin + '/__haoduoyu_sw_internal__/active');
              const version = record && (await record.json()).version;
              if (valid.test(version || '') && await caches.has('haoduoyu-shell-v1-' + version)) active = version;
            }
          } catch {}
          return { page, active, installing: installing() };
        })
        """;

    // 网站拦离开的地方（没存的日记、录音、浮窗便签）都挂在 beforeunload 上；这里先问一遍，再看输入框和对话框。
    private const string FollowSafety = """
        (untouched => {
          if (location.origin !== 'https://haoduoyu.xyz' || self !== top || !window.haoduoyuDesktop) return 'page';
          if (untouched && window.__haoduoyuDesktopTouched?.()) return 'touched';
          const field = document.activeElement;
          const typed = field?.isContentEditable ? field.textContent
            : field?.matches?.('textarea,input:not([type]),input[type=text],input[type=search],input[type=url],input[type=email],input[type=tel],input[type=number]') ? field.value : '';
          if (String(typed || '').trim()) return 'typing';
          if (document.querySelector('#overlay')?.childElementCount) return 'dialog';
          if (window.haoduoyuDesktop.snapshot?.()?.length) return 'draft';
          const leave = new Event('beforeunload', { cancelable: true });
          dispatchEvent(leave);
          return leave.defaultPrevented ? 'busy' : '';
        })
        """;

    private async Task InstallWebsiteFollowAsync(CoreWebView2 core)
    {
        // 记下主人有没有碰过这一页：开屏刚显示、还没碰过时，可以直接换成新版。
        await core.AddScriptToExecuteOnDocumentCreatedAsync("""
            if(self===top && location.origin==='https://haoduoyu.xyz'){
              let touched=false;
              for(const type of ['pointerdown','keydown','wheel'])addEventListener(type,()=>{touched=true},{capture:true,passive:true});
              Object.defineProperty(window,'__haoduoyuDesktopTouched',{value:()=>touched});
            }
            """);
        followTimer.Tick += async (_, _) => await FollowTickAsync();
        Activated += (_, _) => {
            deactivatedAt = null;
            if (DateTime.UtcNow >= nextFollowProbe) _ = FollowTickAsync();
        };
        Deactivated += (_, _) => deactivatedAt = DateTime.UtcNow;
        IsVisibleChanged += (_, _) => { if (!IsVisible) _ = FollowSoonAsync(); };
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) _ = FollowSoonAsync(); };
        Closed += (_, _) => followTimer.Stop();
        followTimer.Start();
    }

    private async Task<WebsiteShell?> ProbeWebsiteShellAsync(bool update, int waitMilliseconds)
    {
        if (!LiveWebsite || surfaceClosed || !IsWebsite(Core.Source)) return null;
        var generation = websiteGeneration;
        var expression = "(" + ShellProbe + ")(" + (update ? "true" : "false") + "," + waitMilliseconds + ")";
        var result = await Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            JsonSerializer.Serialize(new { expression, awaitPromise = true, returnByValue = true }));
        if (generation != websiteGeneration || surfaceClosed) return null;
        using var doc = JsonDocument.Parse(result);
        if (doc.RootElement.TryGetProperty("exceptionDetails", out _) ||
            !doc.RootElement.GetProperty("result").TryGetProperty("value", out var shell) || shell.ValueKind != JsonValueKind.Object) return null;
        return new WebsiteShell(shell.GetProperty("page").GetString() ?? "", shell.GetProperty("active").GetString() ?? "",
            shell.GetProperty("installing").GetBoolean());
    }

    private void NoteWebsiteShell(WebsiteShell? shell)
    {
        if (shell == null) return;
        followInstalling = shell.Installing;
        // 已经为这一版重新载入过还没换上，就不再反复载入，等网站发下一版或下次启动。
        followTarget = shell.Newer && shell.Active != followedTarget ? shell.Active : null;
    }

    private bool CanFollowWebsite() =>
        LiveWebsite && websiteReady && !surfaceClosed && !failed && !flushingClose && !exiting &&
        !offlineDraftUnsaved && !offeringDraft && websiteError == null && websiteCalls == 0 && lastEdits.Length == 0 &&
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        recordingPage == null &&
#endif
        IsWebsite(Core.Source);

    /// <summary>主人此刻没在看这个窗口：在托盘里、最小化、还在后台加载，或切走两分钟以上。</summary>
    private bool WebsiteOutOfSight() =>
        loadingOffscreen || !IsVisible || WindowState == WindowState.Minimized ||
        !IsActive && deactivatedAt is { } since && DateTime.UtcNow - since >= FollowAwayDelay;

    private async Task<string> WebsiteFollowBlockerAsync(bool untouched)
    {
        var raw = await Core.ExecuteScriptAsync("(" + FollowSafety + ")(" + (untouched ? "true" : "false") + ")");
        return JsonSerializer.Deserialize<string>(raw) ?? "page";
    }

    private void ReloadWebsiteForUpdate(string target)
    {
        followedTarget = target; followTarget = null;
        var path = Uri.TryCreate(Core.Source, UriKind.Absolute, out var uri) ? uri.AbsolutePath : "";
        // 网站页面都在 / 上（?page=…）；用上次缓存打开的页换回首页，由 Service Worker 给新版。
        if (path is "/" or "/index.html") Core.Reload(); else Core.Navigate(WebsiteHome);
    }

    /// <summary>开屏时（页面已画好、还没交给主人和挂件）：新版已经装好就直接换上；正在装就让开屏多等最多 5 秒。
    /// 返回 true 表示正在换新版。</summary>
    private async Task<bool> FollowAtStartupAsync(int generation)
    {
        try {
            var shell = await ProbeWebsiteShellAsync(false, 0);
            // 只在已有旧版、正在装新版时多等；第一次安装（还没有可用版本）不拖慢开屏。
            if (shell is { Installing: true, Newer: false } && IsShellVersion(shell.Active)) shell = await ProbeWebsiteShellAsync(false, 5000);
            if (shell is not { Newer: true } || shell.Active == followedTarget || generation != websiteGeneration) return false;
            if (await WebsiteFollowBlockerAsync(false) != "" || generation != websiteGeneration || surfaceClosed || websiteCalls != 0) return false;
            ReloadWebsiteForUpdate(shell.Active);
            return true;
        } catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    /// <summary>每次页面就绪后核对一次网站有没有新版；刚开屏、主人还没碰页面时，新版装好就直接换上。</summary>
    private async Task FollowAfterLoadAsync(int generation)
    {
        if (firstRevealAt == DateTime.MinValue) firstRevealAt = DateTime.UtcNow;
        nextFollowProbe = DateTime.UtcNow + FollowProbeInterval;
        try { NoteWebsiteShell(await ProbeWebsiteShellAsync(true, 15000)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return; }
        if (generation != websiteGeneration || followTarget == null) return;
        var startup = IsVisible && !loadingOffscreen && DateTime.UtcNow - firstRevealAt < FollowStartupGrace;
        await TryFollowWebsiteAsync(startup);
    }

    private async Task FollowTickAsync()
    {
        if (!LiveWebsite || !websiteReady || surfaceClosed || followBusy) return;
        var due = DateTime.UtcNow >= nextFollowProbe;
        if (due) nextFollowProbe = DateTime.UtcNow + FollowProbeInterval;
        if (due || followTarget != null || followInstalling) {
            try { NoteWebsiteShell(await ProbeWebsiteShellAsync(due, 0)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return; }
        }
        await TryFollowWebsiteAsync(false);
    }

    private async Task FollowSoonAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(2));
        await TryFollowWebsiteAsync(false);
    }

    /// <summary>有新版且此刻不打扰主人时，先让网站存好草稿，再重新载入。startup：开屏后主人还没碰过页面。</summary>
    private async Task TryFollowWebsiteAsync(bool startup)
    {
        bool Allowed() => CanFollowWebsite() && (startup ? IsVisible : WebsiteOutOfSight());
        if (followBusy || followTarget is not { } target) return;
        followBusy = true;
        var generation = websiteGeneration;
        try {
            if (!Allowed() || await WebsiteFollowBlockerAsync(startup) != "") return;
            // 与网站自己的「有新版本」按钮一样，先让各页把草稿存好；网站没确认就不载入。
            await WebsiteCallAsync("flushDrafts", null);
            if (generation != websiteGeneration || followTarget != target || !Allowed() ||
                await WebsiteFollowBlockerAsync(startup) != "" || generation != websiteGeneration || !Allowed()) return;
            ReloadWebsiteForUpdate(target);
        } catch (Exception ex) when (ex is not OutOfMemoryException) {
            // 页面正在换或网站没确认：留到下次。
        } finally { followBusy = false; }
    }
}
#endif
