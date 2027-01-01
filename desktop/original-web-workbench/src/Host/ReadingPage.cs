#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Haoduoyu.OriginalUi;

/// <summary>开着书房页的窗口：书房大窗口和阅读小窗。</summary>
internal interface IReadingPane
{
    WebView2 Browser { get; }
    /// <summary>同一本书在另一个窗口里读过去了，这里的位置旧了。</summary>
    bool Behind { get; set; }
    void Reload(string title);
    /// <summary>共享每窗进行中的关窗落盘任务，避免重复触发并防止退出竞态提前中断。</summary>
    Task<bool> ClosePageAsync(int timeoutMs = 1500);
}

/// <summary>书房页在两种窗口里都要守的规矩：只停在书房，站内别处算回工作台，站外交给系统浏览器。</summary>
internal static class ReadingPage
{
    internal const string Address = "https://haoduoyu.xyz/reading/";
    internal static readonly int[] ZoomLevels = [75, 85, 100, 110, 125, 150, 175, 200];

    internal static bool IsSite(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.IdnHost == "haoduoyu.xyz" && uri.IsDefaultPort && uri.UserInfo.Length == 0;
    internal static bool IsReading(string? address) =>
        IsSite(address) && new Uri(address!).AbsolutePath is "/reading/" or "/reading/index.html";

    internal static int NextZoom(int now, int step) =>
        step == 0 ? 100 : ZoomLevels[Math.Clamp(Math.Max(0, Array.IndexOf(ZoomLevels, now)) + step, 0, ZoomLevels.Length - 1)];

    /// <summary>两份脚本合在一个函数里跑：前一份是两种窗口共用的，后一份是这种窗口自己的。</summary>
    internal static async Task<string> ScriptAsync(string own)
    {
        static async Task<string> Read(string name)
        {
            using var stream = typeof(ReadingPage).Assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync();
        }
        return "if(self===top && location.origin==='https://haoduoyu.xyz' && location.pathname.startsWith('/reading/')){(()=>{\n" +
            await Read("ReadingSharedJs") + "\n" + await Read(own) + "\n})()}";
    }

    internal static void Guard(CoreWebView2 core, bool microphone, Action workbench, Action<string> external)
    {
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
        core.NavigationStarting += (_, e) => {
            if (IsReading(e.Uri)) return;
            e.Cancel = true;
            if (IsSite(e.Uri)) workbench();
            else if (e.IsUserInitiated) external(e.Uri);
        };
        core.NewWindowRequested += (_, e) => {
            e.Handled = true;
            if (!e.IsUserInitiated) return;
            if (!IsSite(e.Uri)) external(e.Uri);
            else if (!IsReading(e.Uri)) workbench();
        };
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) => {
            e.SavesInProfile = false;
            e.State = microphone && e.PermissionKind == CoreWebView2PermissionKind.Microphone && IsSite(e.Uri) && IsReading(core.Source)
                ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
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
    }

    /// <summary>页面发来的短消息。别的页面、太长的、不是文字的都不理。</summary>
    internal static void Listen(CoreWebView2 core, Action<string> heard) => core.WebMessageReceived += (_, e) => {
        if (!IsReading(e.Source) || core.Source != e.Source || e.WebMessageAsJson.Length > 60) return;
        string message;
        try { message = e.TryGetWebMessageAsString(); }
        catch (ArgumentException) { return; }
        heard(message);
    };

    internal static void Tell(CoreWebView2? core, object message)
    {
        try { if (core is not null && IsReading(core.Source)) core.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
        catch (Exception ex) when (ex is InvalidOperationException or COMException) { }
    }

    /// <summary>转给网页的短消息，和网页自己发出来的一样是一段文字。</summary>
    internal static void Pass(CoreWebView2? core, string message)
    {
        try { if (core is not null && IsSite(core.Source)) core.PostWebMessageAsString(message); }
        catch (Exception ex) when (ex is InvalidOperationException or COMException) { }
    }

    internal static void Reload(CoreWebView2 core)
    {
        // 地址只差 #read 时，再次导航到同一页不会真的重载。
        if (IsReading(core.Source)) core.Reload(); else core.Navigate(Address);
    }

    /// <summary>正开着的书名，没开着书就是空的。只在程序里用来认是不是同一本，不写进文件和标题。</summary>
    internal static Task<string> TitleAsync(WebView2 browser) => AskAsync(browser,
        "(()=>{const r=document.querySelector('#reader');return r&&!r.hidden?document.querySelector('#current')?.textContent||'':''})()", "");
    /// <summary>有没写完的字、开着的面板或正在问书童。这时不去动它。</summary>
    internal static Task<bool> BusyAsync(WebView2 browser) => AskAsync(browser, "window.__readingBusy?.()===true", true);

    /// <summary>关窗前触发网页 reading-close 事件并等待 window.readingClose() 返回 Promise&lt;string&gt;（finished/idle/pending，含 ExecuteScriptAsync 全程超时控制）。</summary>
    internal static async Task<bool> CloseAsync(CoreWebView2? core, int timeoutMs = 1500)
    {
        if (core is null || !IsReading(core.Source)) return false;
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (!IsReading(e.Source) || core.Source != e.Source || e.WebMessageAsJson.Length > 60) return;
            try {
                var msg = e.TryGetWebMessageAsString();
                if (msg is "reading:closed:finished" or "reading:closed:idle" or "reading:closed:pending" or "reading:closed:plain") done.TrySetResult(msg);
            } catch (ArgumentException) { }
        }
        core.WebMessageReceived += OnMessage;
        try {
            const string script = """
                (()=>{
                  if(window.__haoduoyuClosingSent){
                    try{chrome.webview?.postMessage('reading:closed:plain');}catch{}
                    return;
                  }
                  window.__haoduoyuClosingSent=true;
                  try{window.dispatchEvent(new Event('reading-close'));}catch{}
                  if(typeof window.readingClose!=='function'){
                    try{chrome.webview?.postMessage('reading:closed:plain');}catch{}
                    return;
                  }
                  Promise.resolve()
                    .then(()=>window.readingClose())
                    .then(
                      res=>{
                        const tag=res==='finished'?'reading:closed:finished':res==='idle'?'reading:closed:idle':'reading:closed:pending';
                        try{chrome.webview?.postMessage(tag);}catch{}
                      },
                      ()=>{try{chrome.webview?.postMessage('reading:closed:pending');}catch{}}
                    );
                })()
                """;
            var deadline = Task.Delay(timeoutMs);
            var exec = core.ExecuteScriptAsync(script);
            if (await Task.WhenAny(exec, deadline) != exec) return false;
            await exec;
            var completed = await Task.WhenAny(done.Task, deadline);
            return completed == done.Task && done.Task.Result is "reading:closed:finished" or "reading:closed:idle";
        } catch (Exception ex) when (ex is InvalidOperationException or COMException) {
            return false;
        } finally {
            core.WebMessageReceived -= OnMessage;
        }
    }

    private static async Task<T> AskAsync<T>(WebView2 browser, string script, T otherwise)
    {
        try {
            return browser.CoreWebView2 is { } core && IsReading(core.Source)
                ? JsonSerializer.Deserialize<T>(await core.ExecuteScriptAsync(script)) ?? otherwise : otherwise;
        } catch (Exception ex) when (ex is InvalidOperationException or COMException or JsonException) { return otherwise; }
    }
}
#endif
