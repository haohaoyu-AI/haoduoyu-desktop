#if DESKTOP_PRODUCTION
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

/// <summary>跟上网站：网站发版后，网站自己的 Service Worker 在后台装好新版；桌面端在开屏时或主人没在看时
/// 重新载入页面，打开就是新版。正在输入的字、打开的面板和对话框、没存的草稿、录音和正在放的声音都会让它等下一次。</summary>
internal sealed partial class OriginalUiWindow
{
    private static readonly TimeSpan FollowProbeInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FollowAwayDelay = TimeSpan.FromMinutes(2);
    private readonly DispatcherTimer followTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private DateTime nextFollowProbe = DateTime.MinValue;
    private DateTime? deactivatedAt;
    private string? followTarget, followedTarget;
    // 这次运行里没能打开、退回了上次缓存的网站版本：不再自动换回它，等网站发更新的版本，或主人自己重新打开了它。
    private string? brokenShell;
    private bool pageFromCache, followInstalling, followBusy;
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

    // 换页前看一遍页面：录音（网站给正在录、正在收尾的每一条录音拿一把 haoduoyu-recording: 锁，收尾到最后一段写进本机、
    // 交给网站为止）、录音面板（收起、暂停也算）、录完选种类、删除确认和别的打开着的弹层、正在放的声音、输入框里的字、
    // 没存的草稿；网站拦离开的地方（没存的日记、录音、浮窗便签）都挂在 beforeunload 上，最后再问一遍。
    private const string FollowSafety = """
        (async () => {
          if (location.origin !== 'https://haoduoyu.xyz' || self !== top || !window.haoduoyuDesktop) return 'page';
          if (window.__haoduoyuDesktopAsking?.()) return 'recording';
          const locks = await navigator.locks?.query?.().catch(() => null);
          if ([...(locks?.held || []), ...(locks?.pending || [])].some(lock => String(lock.name).startsWith('haoduoyu-recording:'))) return 'recording';
          if (document.querySelector('#rl-rec-layer,#rl-sheet-layer,#rl-dialog-layer,.is-recording,.is-transcribing') ||
              document.querySelector('#overlay')?.childElementCount ||
              [...document.querySelectorAll('[aria-modal="true"],dialog[open],.popover')].some(node => node.getClientRects().length)) return 'dialog';
          if ([...document.querySelectorAll('audio,video')].some(media => !media.paused && !media.ended)) return 'playing';
          const field = document.activeElement;
          const typed = field?.isContentEditable ? field.textContent
            : field?.matches?.('textarea,input:not([type]),input[type=text],input[type=search],input[type=url],input[type=email],input[type=tel],input[type=number]') ? field.value : '';
          if (String(typed || '').trim()) return 'typing';
          if (window.haoduoyuDesktop.snapshot?.()?.length) return 'draft';
          const leave = new Event('beforeunload', { cancelable: true });
          dispatchEvent(leave);
          return leave.defaultPrevented ? 'busy' : '';
        })
        """;

    private async Task InstallWebsiteFollowAsync(CoreWebView2 core)
    {
        // 点了录音、还在等麦克风时网站还没拿录音锁：数一下还没答复的 getUserMedia，这时也不换页。
        await core.AddScriptToExecuteOnDocumentCreatedAsync("""
            if(self===top && location.origin==='https://haoduoyu.xyz'){
              const devices=navigator.mediaDevices, ask=devices?.getUserMedia;
              let asking=0;
              if(typeof ask==='function')devices.getUserMedia=function(...args){
                asking++;
                let request;
                try{request=ask.apply(devices,args);}catch(error){asking--;throw error;}
                const done=()=>{asking--};
                Promise.resolve(request).then(done,done);
                return request;
              };
              Object.defineProperty(window,'__haoduoyuDesktopAsking',{value:()=>asking>0});
            }
            """);
        core.NavigationStarting += (_, e) => {
            if (!IsWebsite(e.Uri)) return;
            // 要换的版本跟着每一页重新核对：退回缓存时手里还拿着刚打不开的那一版，不能拿它去换。
            followTarget = null;
            pageFromCache = e.Uri == cachedNavigation;
        };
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

    private async Task<JsonElement?> EvaluateWebsiteAsync(string expression)
    {
        var result = await Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            JsonSerializer.Serialize(new { expression, awaitPromise = true, returnByValue = true }));
        using var doc = JsonDocument.Parse(result);
        if (doc.RootElement.TryGetProperty("exceptionDetails", out _) ||
            !doc.RootElement.GetProperty("result").TryGetProperty("value", out var value)) return null;
        return value.Clone();
    }

    private async Task<WebsiteShell?> ProbeWebsiteShellAsync(bool update, int waitMilliseconds)
    {
        if (!LiveWebsite || surfaceClosed || !IsWebsite(Core.Source)) return null;
        var generation = websiteGeneration;
        var shell = await EvaluateWebsiteAsync("(" + ShellProbe + ")(" + (update ? "true" : "false") + "," + waitMilliseconds + ")");
        if (generation != websiteGeneration || surfaceClosed || shell is not { ValueKind: JsonValueKind.Object } value) return null;
        return new WebsiteShell(value.GetProperty("page").GetString() ?? "", value.GetProperty("active").GetString() ?? "",
            value.GetProperty("installing").GetBoolean());
    }

    private void NoteWebsiteShell(WebsiteShell? shell)
    {
        if (shell == null) return;
        followInstalling = shell.Installing;
        // 没能打开的那一版这次正常打开了（主人自己重试）：不再躲着它。
        if (shell.Page == brokenShell) brokenShell = null;
        // 已经为这一版重新载入过还没换上，就不再反复载入，等网站发下一版或下次启动。
        followTarget = shell.Newer && shell.Active != followedTarget && shell.Active != brokenShell ? shell.Active : null;
    }

    private bool CanFollowWebsite() =>
        LiveWebsite && websiteReady && !surfaceClosed && !failed && !flushingClose && !exiting &&
        !offlineDraftUnsaved && !offeringDraft && websiteError == null && websiteCalls == 0 && lastEdits.Length == 0 && downloads.Count == 0 &&
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        recordingPage == null && !historyDownloads.Values.Any(item=>!item.Done.Task.IsCompleted) &&
        widgetRecorder?.IsRecording!=true && widgetRecorder?.Changing!=true &&
#endif
        IsWebsite(Core.Source);

    /// <summary>主人此刻没在看这个窗口：在托盘里、最小化、还在后台加载，或切走两分钟以上。</summary>
    private bool WebsiteOutOfSight() =>
        loadingOffscreen || !IsVisible || WindowState == WindowState.Minimized ||
        !IsActive && deactivatedAt is { } since && DateTime.UtcNow - since >= FollowAwayDelay;

    /// <summary>空串表示可以换页；否则是要等的原因（recording、dialog、playing、typing、draft、busy、page）。</summary>
    private async Task<string> WebsiteFollowBlockerAsync()
    {
        if (Core.IsDocumentPlayingAudio) return "playing";
        var reason = await EvaluateWebsiteAsync("(" + FollowSafety + ")()");
        if (reason is not { ValueKind: JsonValueKind.String } text) return "page";
        return text.GetString() ?? "page";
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
        // 网站新版没能打开、刚退回上次的缓存：开屏不再换，免得又换回打不开的那一版。
        if (pageFromCache) return false;
        try {
            var shell = await ProbeWebsiteShellAsync(false, 0);
            // 只在已有旧版、正在装新版时多等；第一次安装（还没有可用版本）不拖慢开屏。
            if (shell is { Installing: true, Newer: false } && IsShellVersion(shell.Active)) shell = await ProbeWebsiteShellAsync(false, 5000);
            if (shell is not { Newer: true } || shell.Active == followedTarget || shell.Active == brokenShell || generation != websiteGeneration) return false;
            if (await WebsiteFollowBlockerAsync() != "" || generation != websiteGeneration || surfaceClosed || websiteCalls != 0) return false;
            ReloadWebsiteForUpdate(shell.Active);
            return true;
        } catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    /// <summary>每次页面就绪后核对一次网站有没有新版；主人没在看时就换上。</summary>
    private async Task FollowAfterLoadAsync(int generation)
    {
        nextFollowProbe = DateTime.UtcNow + FollowProbeInterval;
        try {
            // 退回了上次的缓存：网站此刻给的那一版刚才没能打开。先记下它（这时还不让网站去核对新版），之后不再自动换回它。
            if (pageFromCache && await ProbeWebsiteShellAsync(false, 0) is { Newer: true } failedShell) brokenShell = failedShell.Active;
            NoteWebsiteShell(await ProbeWebsiteShellAsync(true, 15000));
        } catch (Exception ex) when (ex is not OutOfMemoryException) { return; }
        if (generation != websiteGeneration || followTarget == null) return;
        await TryFollowWebsiteAsync();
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
        await TryFollowWebsiteAsync();
    }

    private async Task FollowSoonAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(2));
        // 专注计时每 10 秒问一次网站，刚好碰上就换不了。隔一秒再试几次，不必等到下一分钟；要等的事照样会拦住它。
        for (var tries = 0; tries < 5 && followTarget != null && !surfaceClosed && WebsiteOutOfSight(); tries++) {
            if (tries > 0) await Task.Delay(TimeSpan.FromSeconds(1));
            await TryFollowWebsiteAsync();
        }
    }

    /// <summary>有新版且主人没在看、页面上没有要等的事时，先让网站存好草稿，再重新载入。开屏消失后窗口在眼前就不换。</summary>
    private async Task TryFollowWebsiteAsync()
    {
        bool Allowed() => CanFollowWebsite() && WebsiteOutOfSight();
        if (followBusy || followTarget is not { } target) return;
        followBusy = true;
        var generation = websiteGeneration;
        try {
            if (!Allowed() || await WebsiteFollowBlockerAsync() != "") return;
            // 与网站自己的「有新版本」按钮一样，先让各页把草稿存好；网站没确认就不载入。
            await WebsiteCallAsync("flushDrafts", null);
            if (generation != websiteGeneration || followTarget != target || !Allowed() ||
                await WebsiteFollowBlockerAsync() != "" || generation != websiteGeneration || !Allowed()) return;
            ReloadWebsiteForUpdate(target);
        } catch (Exception ex) when (ex is not OutOfMemoryException) {
            // 页面正在换或网站没确认：留到下次。
        } finally { followBusy = false; }
    }
}
#endif
