#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

/// <summary>
/// 阅读小窗的入口和去留。入口有三个：工作台书房里的「小窗」、托盘菜单、Ctrl+Alt+B。
/// 小窗和主窗口用同一个 WebView2 环境，登录和本机阅读进度本来就是同一份，不另存凭据。
/// </summary>
internal sealed partial class OriginalUiWindow
{
    private const int ReadingId = 0x41d4, ReadingFocusId = 0x41d5;
    private CoreWebView2Environment? websiteEnvironment;
    private ReadingWidgetWindow? readingWindow;
    // readingStale：小窗收起后，主窗口的书房又被打开过，小窗里的位置可能旧了。
    // readingKept：关主窗口时是小窗让程序留下来的，这段时间托盘图标一直在，不会找不到程序。
    private bool readingBusy, readingStale, readingKept, readingTaken;
    internal ReadingWidgetWindow? ReadingWidget => readingWindow;

    // 书房在工作台里是 dialog.reading-room 下面的 open shadowRoot。按钮放在它自己的两条工具栏里。
    private const string ReadingEntryScript = """
        if(self===top && location.origin==='https://haoduoyu.xyz'){
          const open=chrome.webview.postMessage.bind(chrome.webview,'reading-widget');
          const icon='<svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="4" width="18" height="16" rx="2"/><path d="M13 12h5v5h-5z"/></svg>';
          function add(shadow){
            for(const [bar,before] of [[shadow.querySelector('#reader .controls'),null],[shadow.querySelector('.mast .top'),'#import']]){
              if(!bar || bar.querySelector('[data-desktop-reading]'))continue;
              const button=document.createElement('button');
              button.type='button';button.className='control';button.dataset.desktopReading='';
              button.title='小窗阅读 · Ctrl+Alt+B';button.setAttribute('aria-label','小窗阅读');
              button.innerHTML=icon;
              button.onclick=e=>{if(e.isTrusted)open();};
              bar.insertBefore(button,before && bar.querySelector(':scope>'+before) || (before?null:bar.firstChild));
            }
          }
          let current=null;
          function look(){
            const room=document.querySelector('dialog.reading-room');
            if(room!==current){
              current=room;
              if(room)chrome.webview.postMessage('reading-room');
            }
            const shadow=room?.querySelector('.reading-host')?.shadowRoot;
            if(!shadow || shadow.desktopReading)return;
            shadow.desktopReading=true;
            // 多了一个钮，窄窗口里别把「Aa」挤成两行。
            const sheet=new CSSStyleSheet();
            sheet.replaceSync('#reader .controls>*{flex:none;white-space:nowrap}');
            shadow.adoptedStyleSheets.push(sheet);
            add(shadow);
            new MutationObserver(()=>add(shadow)).observe(shadow,{childList:true});
          }
          document.addEventListener('DOMContentLoaded',()=>{
            new MutationObserver(look).observe(document.body,{childList:true});
            // 书房本体晚一步才挂到弹层里。
            new MutationObserver(changes=>{if(changes.some(c=>c.target.matches?.('dialog.reading-room')))look();})
              .observe(document.body,{childList:true,subtree:true});
          },{once:true});
        }
        """;

    // 退出工作台里的书房：和按返回键走同一条路，让书房自己存好进度。
    // 返回 null 表示没开着；开着但有没写完的面板时不动它，只报 kept。
    private const string LeaveReadingRoom = """
        (async()=>{
          const room=()=>document.querySelector('dialog.reading-room');
          const first=room();
          if(!first)return null;
          const shadow=first.querySelector('.reading-host')?.shadowRoot;
          const reader=shadow?.querySelector('#reader');
          const title=reader && !reader.hidden?shadow.querySelector('#current')?.textContent||'':'';
          const typing=[...shadow?.querySelectorAll('.tutor:not([hidden]) textarea')||[]].some(box=>box.value.trim());
          if(typing || shadow?.querySelector('dialog[open]') || first.querySelector('dialog[open]'))return {title,kept:true};
          for(let i=0;i<30 && room()===first;i++){
            window.__haoduoyuBack?.();
            await new Promise(done=>setTimeout(done,70));
          }
          return {title,kept:room()===first};
        })()
        """;

    private async Task InstallReadingEntryAsync(CoreWebView2 core, CoreWebView2Environment environment)
    {
        websiteEnvironment = environment;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(ReadingEntryScript);
        core.WebMessageReceived += (_, e) => {
            if (!IsWebsite(e.Source) || core.Source != e.Source) return;
            if (e.WebMessageAsJson == "\"reading-widget\"") _ = ShowReadingAsync(false);
            else if (e.WebMessageAsJson == "\"reading-room\"") {
                // 主窗口开始用书房了。收着的小窗把同一本书也开着，两边会互相抢进度，先放掉它。
                readingStale = true;
                if (readingWindow is { IsVisible: false }) CloseReading();
            }
        };
        IsVisibleChanged += (_, _) => UpdateTrayPresence();
        Closed += (_, _) => {
            foreach (var window in Application.Current.Windows.OfType<ReadingWidgetWindow>().ToArray()) window.CloseForGood();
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

    /// <summary>Ctrl+Alt+B 和托盘：开着就收起，收着就在原处打开。加 Shift 时把键盘也交给正文。</summary>
    internal Task ToggleReadingAsync(bool focus)
    {
        if (readingWindow is not { IsVisible: true } open) return ShowReadingAsync(focus);
        if (focus && !open.IsActive) open.TakeFocus(); else open.HideQuietly();
        return Task.CompletedTask;
    }

    internal async Task ShowReadingAsync(bool focus)
    {
        if (readingBusy || failed || surfaceClosed || flushingClose || websiteEnvironment is not { } environment) return;
        // 没登录，或页面还没准备好：回主窗口去登录。小窗不收集账号密码。
        if (loginPage || !websiteReady && readingWindow is null) { ShowWorkspace(); return; }
        readingBusy = true;
        try {
            var title = "";
            var left = false;
            // 工作台的书房还开着，或没问清楚：它可能接着往下读。小窗这一页只算临时的，下次打开重新接进度。
            var shared = true;
            if (websiteReady) {
                try {
                    if (await EvaluateWebsiteAsync(LeaveReadingRoom) is { ValueKind: JsonValueKind.Object } room) {
                        title = room.GetProperty("title").GetString() ?? "";
                        left = true;
                        shared = room.GetProperty("kept").GetBoolean();
                    } else shared = false;
                } catch (Exception ex) when (ex is InvalidOperationException or COMException or JsonException) { }
                if (surfaceClosed || loginPage || flushingClose) return;
            }
            if (readingWindow is { } old) {
                if (!left && !readingStale) {
                    old.ShowQuietly(focus);
                    if (await old.NeedsReloadAsync() && old == readingWindow) old.Reload();
                    return;
                }
                CloseReading();
            }
            readingStale = shared;
            var window = new ReadingWidgetWindow(Path.GetDirectoryName(profileDirectory)!, new WindowInteropHelper(this).Handle);
            window.WorkbenchRequested += () => {
                if (readingWindow != window) return;
                readingWindow = null;
                _ = window.RetireAsync();
                ShowWorkspace();
            };
            window.ExternalRequested += OpenExternal;
            window.IsVisibleChanged += (_, _) => UpdateTrayPresence();
            readingWindow = window;
            window.ShowQuietly(focus);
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

    /// <summary>退出程序前先收起小窗，给书房一点时间把最后的位置写完。</summary>
    private async Task SettleReadingAsync()
    {
        if (readingWindow is not { IsVisible: true } window) return;
        window.HideQuietly();
        await Task.Delay(400);
    }

    /// <summary>主窗口不在、只剩小窗时，托盘图标要在，否则收起小窗后就没有地方点开它了。</summary>
    private void UpdateTrayPresence()
    {
        if (tray is null || surfaceClosed) return;
        tray.Visible = preferences.Resident || !IsVisible && (readingWindow is not null || readingKept);
    }
}
#endif
