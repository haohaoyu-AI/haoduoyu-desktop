#if DESKTOP_PRODUCTION
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private const string WebsiteHome = "https://haoduoyu.xyz/";
    private bool websiteReady;
    private bool cachedOnly;
    private int websiteGeneration;
    private Border? websiteError;
    private string WebsiteDraft => Path.Combine(Path.GetDirectoryName(profileDirectory)!, "断网草稿.json");
    private sealed record OfflineDraft(Guid Id, string Date, string Text);

    private static bool IsWebsite(string? source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.IdnHost == "haoduoyu.xyz" && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    private async Task InitializeWebsiteAsync()
    {
        var environment = await CoreWebView2Environment.CreateAsync(null, profileDirectory,
            new CoreWebView2EnvironmentOptions { ExclusiveUserDataFolderAccess = true, AllowSingleSignOnUsingOSPrimaryAccount = false });
        await browser.EnsureCoreWebView2Async(environment);
        var core = Core;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsBuiltInErrorPageEnabled = false;
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        await BackupLegacyAsync(core, environment);
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        CarryLegacyWidgetDrafts();
#endif
        caption.AddDesktopCommand("桌面设置", ShowWebsiteSettings);
        caption.AddDesktopCommand("Windows 听写", BeginWebsiteDictation);
        core.NavigationStarting += (_, e) => {
            if (!IsWebsite(e.Uri)) { e.Cancel = true; return; }
            websiteReady = false;
            _ = WatchWebsiteAsync(++websiteGeneration);
        };
        core.NewWindowRequested += (_, e) => { e.Handled = true; if (e.IsUserInitiated) OpenExternal(e.Uri); };
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.DownloadStarting += OnDownloadStarting;
        core.PermissionRequested += (_, e) => {
            e.SavesInProfile = false;
            e.State = CoreWebView2PermissionState.Deny;
            e.Handled = true;
        };
        core.ServerCertificateErrorDetected += (_, e) => e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        core.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        core.ClientCertificateRequested += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.WebMessageReceived += (_, e) => {
            if (!IsWebsite(e.Source) || core.Source != e.Source) return;
            var raw = e.WebMessageAsJson;
            if (raw.Length > 1024 * 1024 || !raw.StartsWith("[\"app-edit-state\",", StringComparison.Ordinal)) return;
            try {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.GetArrayLength() == 2) ReadEditedFields(doc.RootElement[1]);
            } catch (JsonException) { }
        };
        core.NavigationCompleted += async (_, e) => {
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            if (!e.IsSuccess) { ShowWebsiteRecovery(); return; }
            var generation = websiteGeneration;
            for (var n = 0; n < 50 && generation == websiteGeneration && !surfaceClosed; n++) {
                try {
                    if (await core.ExecuteScriptAsync("!!document.querySelector('.shell[data-user] #main') && !!document.querySelector('meta[name=haoduoyu-shell-version]')") == "true")
                    {
                        if (generation != websiteGeneration || surfaceClosed) return;
                        websiteReady = true;
                        if (cachedOnly) await SetCacheOnlyAsync(false);
                        if (websiteError != null) windowSurface.Children.Remove(websiteError);
                        websiteError = null;
                        RevealContent();
#if DESKTOP_NATIVE_STICKY_CANDIDATE
                        if (ready.TrySetResult()) _ = OpenWidgetWhenReadyAsync();
#else
                        ready.TrySetResult();
#endif
                        _ = CarryPendingTodosAsync();
                        await OfferWebsiteDraftAsync();
                        return;
                    }
                } catch (InvalidOperationException) { return; }
                await Task.Delay(200);
            }
        };
        core.ProcessFailed += (_, e) => {
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) ShowWebsiteRecovery();
        };
        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            "if(self===top && location.origin==='https://haoduoyu.xyz')Object.defineProperty(window,'__haoduoyuDesktopVersion',{value:1})");
        InstallSystemTray();
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        EnableNativeStickyEntry(core);
#endif
        core.Navigate(WebsiteHome);
    }
    private async Task WatchWebsiteAsync(int generation)
    {
        await Task.Delay(TimeSpan.FromSeconds(12));
        if (!surfaceClosed && !websiteReady && generation == websiteGeneration) ShowWebsiteRecovery();
    }
    private async Task<JsonElement> WebsiteCallAsync(string method, object? input)
    {
        if (!IsWebsite(Core.Source) || !websiteReady) throw new InvalidOperationException("网站尚未就绪");
        var generation = websiteGeneration;
        var expression = "location.origin==='https://haoduoyu.xyz' && self===top && window.haoduoyuDesktop[" +
            JsonSerializer.Serialize(method) + "](" + JsonSerializer.Serialize(input) + ")";
        var result = await Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            JsonSerializer.Serialize(new { expression, awaitPromise = true, returnByValue = true }));
        using var doc = JsonDocument.Parse(result);
        if (generation != websiteGeneration || doc.RootElement.TryGetProperty("exceptionDetails", out _))
            throw new InvalidOperationException("网站未确认操作，请核对原记录。");
        return doc.RootElement.GetProperty("result").TryGetProperty("value", out var value) ? value.Clone() : default;
    }
    private async Task SetCacheOnlyAsync(bool value)
    {
        await Core.CallDevToolsProtocolMethodAsync("Network.emulateNetworkConditions",
            JsonSerializer.Serialize(new { offline = value, latency = 0, downloadThroughput = -1, uploadThroughput = -1 }));
        cachedOnly = value;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    private void BeginWebsiteDictation()
    {
        if (!IsActive || !websiteReady || !IsWebsite(Core.Source)) return;
        browser.Focus();
        // The Windows voice typing panel targets the editor that already owns the caret.
        keybd_event(0x5B, 0, 0, UIntPtr.Zero);
        keybd_event(0x48, 0, 0, UIntPtr.Zero);
        keybd_event(0x48, 0, 2, UIntPtr.Zero);
        keybd_event(0x5B, 0, 2, UIntPtr.Zero);
    }

    private OfflineDraft? ReadOfflineDraft()
    {
        FileSystemTrust.RejectLinksInExistingPath(WebsiteDraft);
        return File.Exists(WebsiteDraft) ? JsonSerializer.Deserialize<OfflineDraft>(File.ReadAllText(WebsiteDraft)) : null;
    }
    private bool offeringDraft;
    private async Task OfferWebsiteDraftAsync()
    {
        if (offeringDraft || !IsVisible || loadingOffscreen) return;
        offeringDraft = true;
        try {
            var draft = ReadOfflineDraft();
            if (draft == null || string.IsNullOrWhiteSpace(draft.Text)) return;
            if (MessageBox.Show(this, draft.Text, "将断网草稿交给网站，添加为待办？",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var result = await WebsiteCallAsync("createTodo", new {id = draft.Id, date = draft.Date, text = draft.Text});
            if (result.GetProperty("id").GetGuid() == draft.Id && result.GetProperty("text").GetString() == draft.Text)
                File.Delete(WebsiteDraft);
        } catch (Exception ex) { MessageBox.Show(this, "断网草稿仍在本机。\n" + ex.Message); }
        finally { offeringDraft = false; }
    }
    private void ShowWebsiteRecovery()
    {
        if (surfaceClosed || websiteError != null) return;
        websiteReady = false;
        RevealContent();
        var panel = new StackPanel { Margin = new Thickness(32), MaxWidth = 600 };
        panel.Children.Add(new TextBlock { Text = "网站暂时打不开", FontSize = 24 });
        panel.Children.Add(new TextBlock { Text = "可以先记一条待办，联网后确认提交。", Margin = new Thickness(0,12,0,8) });
        var draft = ReadOfflineDraft() ?? new(Guid.NewGuid(), DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd"), "");
        var editor = new TextBox { Text = draft.Text, MaxLength = 500, MinHeight = 96, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock();
        editor.TextChanged += (_, _) => {
            try {
                var tmp = WebsiteDraft + ".tmp";
                FileSystemTrust.RejectLinksInExistingPath(tmp);
                File.WriteAllText(tmp, JsonSerializer.Serialize(draft with { Text = editor.Text }));
                File.Move(tmp, WebsiteDraft, true);
                status.Text = "已保存到本机";
            } catch (Exception e) { status.Text = "草稿保存失败：" + e.Message; }
        };
        panel.Children.Add(editor);
        panel.Children.Add(status);
        var retry = new Button { Content = "重试", Margin = new Thickness(0,12,0,4) };
        retry.Click += async (_, _) => {
            await SetCacheOnlyAsync(false);
            Core.Navigate(WebsiteHome);
        };
        var cache = new Button { Content = "用上次缓存" };
        cache.Click += async (_, _) => {
            await SetCacheOnlyAsync(true);
            Core.Navigate(WebsiteHome);
            status.Text = "正在打开网站保留的缓存；没有缓存时可继续写草稿。";
        };
        panel.Children.Add(retry);
        panel.Children.Add(cache);
        websiteError = new Border { Margin = new Thickness(0,WorkbenchCaption.RowHeight,0,0), Background = SystemColors.WindowBrush, Child = panel };
        windowSurface.Children.Add(websiteError);
    }
}
#endif
