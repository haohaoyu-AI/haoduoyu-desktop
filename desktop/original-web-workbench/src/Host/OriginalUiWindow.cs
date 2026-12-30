using System.ComponentModel;
using System.Text.Json;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow : Window
{
    private readonly AssetCatalog assets;
    private readonly string profileDirectory;
    // HWND-backed views paint and close independently of WPF's composition capture.
    // A hidden (not collapsed) browser keeps its layout while WPF shows the splash.
    private readonly WebView2 browser = new() { AllowExternalDrop = false, AllowDrop = false, Visibility = Visibility.Hidden };
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Ready => ready.Task;
    internal CoreWebView2 Core => browser.CoreWebView2;
    internal string? LastFailure { get; private set; }
    internal int BlockedRequests { get; private set; }
    internal int BlockedNavigations { get; private set; }
    internal int BlockedPopups { get; private set; }
    internal int BlockedPermissions { get; private set; }
    internal int BlockedDownloads { get; private set; }
    internal bool LiveWebsite { get; init; }
    private bool failed;
    private bool closeAuthorized;
    private bool flushingClose;
    private int importDocumentEpoch;
    private TodoImportBridge? importBridge;
    private readonly Border? localDataTools;
    private readonly ContextMenu? localDataMenu;
    internal string? CloseFailure { get; private set; }
    // Observable to the integration harness; it does not authorize or trigger a close.
    internal bool CloseInProgress => flushingClose;


    internal OriginalUiWindow(AssetCatalog assets, string profileDirectory, string? recoveryRoot = null)
        : this(assets, profileDirectory, recoveryRoot, SyntheticTrial.Enabled) { }

    internal OriginalUiWindow(AssetCatalog assets, string profileDirectory, string? recoveryRoot, bool showLocalDataTools)
        : this(assets, profileDirectory, recoveryRoot, null, false, showLocalDataTools) { }

    private OriginalUiWindow(AssetCatalog assets, string profileDirectory, string? recoveryRoot,
        RecoveryWorkspace? recoveryWorkspace, bool staging, bool showLocalDataTools)
    {
        this.assets = assets; this.profileDirectory = profileDirectory;
        this.recoveryRoot = recoveryRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Haoduoyu", "Recovery", "v1");
        this.recoveryWorkspace = recoveryWorkspace;
        recoveryStaging = staging;
        Title = recoveryWorkspace is null ? "好多鱼 · 本机网页工作台" : "好多鱼 · 恢复工作区 " + recoveryWorkspace.Id;
        if (SyntheticTrial.Enabled) Title += SyntheticTrial.CaptionSuffix;
        // Let the native frame lay out the client area at each monitor DPI.
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanResize;
        WindowState = WindowState.Normal;
        ShowInTaskbar = true;
        SizeToContent = SizeToContent.Manual;
        var workArea = SystemParameters.WorkArea;
        var bounds = StartupWindowBounds.Fit(workArea.Left, workArea.Top, workArea.Width, workArea.Height);
        Width = bounds.Width; Height = bounds.Height;
        MinWidth = bounds.MinWidth; MinHeight = bounds.MinHeight;
        Left = bounds.Left; Top = bounds.Top;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var layout = new DockPanel();
        if (showLocalDataTools)
        {
            localDataMenu = new ContextMenu();
            localDataTools = CreateLocalDataTools(localDataMenu);
            DockPanel.SetDock(localDataTools, Dock.Bottom);
            layout.Children.Add(localDataTools);
        }
        layout.Children.Add(browser);
        InitializeWindowSurface(layout);
        Loaded += async (_, _) => await InitializeAsync();
        Closing += OnClosing;
        Closed += (_, _) =>
        {
#if DESKTOP_PRODUCTION
            StopDesktopVoice();
#endif
            browser.Dispose();
        };
    }

    private Border CreateLocalDataTools(ContextMenu dataMenu)
    {
#if DESKTOP_PUBLIC_CONNECTION_CANDIDATE
        if (!recoveryStaging && recoveryWorkspace is null) AddPublicConnectionCheck(dataMenu);
#endif
#if DESKTOP_READ_ONLY_SYNC_CANDIDATE
        if (!recoveryStaging && recoveryWorkspace is null) AddReadOnlySync(dataMenu);
#endif
        var inspect = new MenuItem { Header="检查网站备份（只读，不导入）" };
        inspect.Click += (_, _) => new BackupPreviewWindow(this).ShowDialog();
        dataMenu.Items.Add(inspect);
        if (SupportsNativeData)
        {
            var backup = new MenuItem { Header = "备份本机数据" };
            backup.Click += (_, _) =>
            {
                if (OpenTodoBackup() is { } dialog) dialog.ShowDialog();
                else MessageBox.Show(this, "本机页面尚未准备好。请等待页面加载后再试。", "备份本机数据");
            };
            dataMenu.Items.Add(backup);
            var import = new MenuItem { Header = "导入待办（先预览和备份）" };
            import.Click += (_, _) =>
            {
                if (OpenTodoImport() is { } dialog) dialog.ShowDialog();
                else MessageBox.Show(this, "本机页面尚未准备好。请等待页面加载后再试。", "导入待办");
            };
            dataMenu.Items.Add(import);
            if (recoveryWorkspace is null) AddRecoveryMenu(dataMenu);
        }
        var dataButton = new Button { Content = "导入、备份与恢复", ContextMenu = dataMenu,
            HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(12, 6, 12, 6) };
        dataMenu.PlacementTarget = dataButton;
        dataButton.Click += (_, _) =>
        {
            UpdateLocalDataTools(Core.Source);
            if (localDataTools?.Visibility == Visibility.Visible) dataMenu.IsOpen = true;
        };
        return new Border { Child = dataButton, Background = SystemColors.ControlBrush, Visibility = Visibility.Collapsed };
    }
    private bool IsWorkbenchBundle =>
        assets.BundleId.StartsWith("original-ui-", StringComparison.Ordinal) &&
        assets.Paths.Count == AssetCatalog.AllowedAssetTypes.Count;
    private bool SupportsNativeData => TodoImportBridge.IsAvailable && IsWorkbenchBundle;

    private void UpdateLocalDataTools(string? source)
    {
        if (localDataTools is null || localDataMenu is null) return;
        var visible = !failed && !flushingClose && !recoveryStaging && ready.Task.IsCompletedSuccessfully &&
            RequestPolicy.IsSettingsDocument(source);
        localDataTools.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) localDataMenu.IsOpen = false;
    }

    internal TodoBackupWindow? OpenTodoBackup()
    {
        if (failed || flushingClose || !ready.Task.IsCompletedSuccessfully || !SupportsNativeData || recoveryStaging) return null;
        return new TodoBackupWindow(this, () => GetDataBridge().ExportBackupAsync());
    }

    internal TodoImportWindow? OpenTodoImport()
    {
        if (failed || flushingClose || !ready.Task.IsCompletedSuccessfully || !SupportsNativeData || recoveryStaging) return null;
        return new TodoImportWindow(this, GetDataBridge());
    }

    private TodoImportBridge GetDataBridge()
    {
        var epoch = importDocumentEpoch;
        return importBridge ??= new TodoImportBridge(Core,
            () => !failed && !flushingClose && importDocumentEpoch == epoch, recoveryStaging
#if DESKTOP_NATIVE_STICKY_CANDIDATE
            , allowSticky: !recoveryStaging
#endif
#if DESKTOP_READ_ONLY_SYNC_CANDIDATE
            , allowWebsiteReview: SyntheticTrial.Enabled && recoveryWorkspace is null && !recoveryStaging
#elif DESKTOP_PRODUCTION
            , allowWebsiteReview: recoveryWorkspace is null && !recoveryStaging
#endif
            );
    }
    private async Task InitializeAsync()
    {
        try
        {
            RejectEnvironmentOverrides();
            FileSystemTrust.RejectLinksInExistingPath(profileDirectory);
#if DESKTOP_PRODUCTION
            if (LiveWebsite)
            {
                await InitializeWebsiteAsync();
                return;
            }
#endif
            // These flags reduce runtime background activity, but are not a process-level firewall.
            var options = new CoreWebView2EnvironmentOptions(
                "--disable-background-networking --disable-component-update --disable-sync --no-pings --host-resolver-rules=\"MAP * ~NOTFOUND\"")
            { AllowSingleSignOnUsingOSPrimaryAccount = false, ExclusiveUserDataFolderAccess = true, EnableTrackingPrevention = true };
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString(); // No auto-install fallback.
            var environment = await CoreWebView2Environment.CreateAsync(null, profileDirectory, options);
            if (SyntheticTrial.Enabled && !StringComparer.OrdinalIgnoreCase.Equals(
                Path.TrimEndingDirectorySeparator(environment.UserDataFolder), Path.TrimEndingDirectorySeparator(profileDirectory)))
                throw new InvalidOperationException("WebView2 未采用指定的合成试用资料目录。");
            await browser.EnsureCoreWebView2Async(environment);
            var core = Core;
            var settings = core.Settings;
            settings.AreHostObjectsAllowed = false; settings.IsWebMessageEnabled = false;
#if DESKTOP_PRODUCTION
            if (websiteSyncTransport is not null)
            {
                ConnectWebsiteSyncWake(core);
                InstallCapture();
                InstallSystemTray();
                core.WebMessageReceived += OnWorkspaceRequest;
                core.WebMessageReceived += (_, args) => {
                    if (args.Source != core.Source || !RequestPolicy.IsDocumentNavigation(core.Source)) return;
                    var message = args.WebMessageAsJson;
                    if (message.StartsWith("\"haoduoyu:system:",StringComparison.Ordinal) && message.Length < 80)
                        SystemSetting(JsonSerializer.Deserialize<string>(message)!);
                    else if (message == "\"haoduoyu:quick-capture\"") OpenCapture();
                    else if (message == "\"haoduoyu:sync-status:get\"") PostDesktopSyncStatus();
                    else if (message.StartsWith("\"haoduoyu:capture-key:", StringComparison.Ordinal)) {
                        var requested = QuickCaptureWindow.Keys.FirstOrDefault(k => message == $"\"haoduoyu:capture-key:{k}\"");
                        var result = "";
                        if (requested != System.Windows.Input.Key.None)
                            result = ChangeCaptureKey(requested) ? "快捷键已保存" : "快捷键不可用，原设置已保留";
                        core.PostWebMessageAsJson(JsonSerializer.Serialize(new {kind="capture-key", key=captureKey.ToString(), message=result}));
                    }
                };
                // A UI capability hint. All privileged operations remain in the isolated controller.
                var origin = new Uri(RequestPolicy.StartUrl).GetLeftPart(UriPartial.Authority);
                await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    $"if(self===top && location.origin==={JsonSerializer.Serialize(origin)}) " +
                    "Object.defineProperty(globalThis,'__haoduoyuDesktopTodoSync',{value:true});");
                if (NoteSuggestionsEnabled) await ConnectNoteSuggestionsAsync(core);
            }
            if (VoiceEnabled) await ConnectDesktopVoiceAsync(core);
#endif
#if DESKTOP_NATIVE_STICKY_CANDIDATE
            if (SupportsNativeData && !recoveryStaging) EnableNativeStickyEntry(core);
#endif
            #if DEBUG
            settings.AreDevToolsEnabled = true;
#else
            settings.AreDevToolsEnabled = false;
#endif
            settings.AreDefaultContextMenusEnabled = IsWorkbenchBundle;
            ConnectWindowSurface(core);
            settings.AreBrowserAcceleratorKeysEnabled = false; settings.IsStatusBarEnabled = false;
            settings.IsPasswordAutosaveEnabled = false; settings.IsGeneralAutofillEnabled = false;
            settings.IsBuiltInErrorPageEnabled = false; settings.IsSwipeNavigationEnabled = false;
            // Preserve the existing web app's explicit deletion confirmations.
            settings.AreDefaultScriptDialogsEnabled = true;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, args) =>
            {
                // Always respond. Neither missing files nor unexpected requests ever fall through to networking.
                try
                {
                    if (RequestPolicy.TryAssetRequest(args.Request.Uri, args.Request.Method, assets, out var asset))
                    {
                        var headers = RequestPolicy.SecurityHeaders;
#if DESKTOP_PRODUCTION
                        if (VoiceEnabled && RequestPolicy.IsDocumentNavigation(args.Request.Uri)) headers = VoiceDocumentHeaders;
#endif
                        args.Response = environment.CreateWebResourceResponse(new MemoryStream(asset!.Bytes.ToArray(), false), 200, "OK",
                            "Content-Type: " + asset.MimeType + "\r\n" + headers);
                    }
                    else { BlockedRequests++; args.Response = Denied(environment); }
                }
                catch { BlockedRequests++; args.Response = Denied(environment); }
            };
            core.NavigationStarting += (_, args) => { if (!RequestPolicy.IsDocumentNavigation(args.Uri)) { args.Cancel = true; BlockedNavigations++; if(args.IsUserInitiated && IsWorkbenchBundle)OpenExternal(args.Uri); } };
            core.SourceChanged += (_, args) =>
            {
                // SourceChanged also covers history.pushState/replaceState in the frozen SPA.
                UpdateLocalDataTools(core.Source);
                if (!args.IsNewDocument) return;
                importDocumentEpoch++;
                importBridge = null;
            };
            core.FrameNavigationStarting += (_, args) => { args.Cancel = true; BlockedNavigations++; };
            core.NewWindowRequested += (_, args) => { args.Handled = true; BlockedPopups++; if(args.IsUserInitiated && IsWorkbenchBundle)OpenExternal(args.Uri); };
            core.LaunchingExternalUriScheme += (_, args) => { args.Cancel = true; BlockedNavigations++; };
            core.PermissionRequested += (_, args) =>
            {
                args.SavesInProfile = false;
                args.Handled = true;
#if DESKTOP_PRODUCTION
                if (CanRequestVoicePermission(core, args))
                {
                    args.State = CoreWebView2PermissionState.Default;
                    return;
                }
#endif
                args.State = CoreWebView2PermissionState.Deny;
                BlockedPermissions++;
            };
            core.ServerCertificateErrorDetected += (_, args) => args.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
            core.BasicAuthenticationRequested += (_, args) => args.Cancel = true;
            core.ClientCertificateRequested += (_, args) => { args.Cancel = true; args.Handled = true; };
            core.DownloadStarting += OnDownloadStarting;
            core.ProcessFailed += (_, _) => Fail("网页运行进程已停止。请关闭后重新打开此应用；已提交的本机数据会保留。没有自动重置或清除缓存。未完成保存的编辑可能需要恢复。");
            core.NavigationCompleted += (_, args) =>
            {
                if (args.IsSuccess && RequestPolicy.IsDocumentNavigation(core.Source))
                {
                    var firstReady=ready.TrySetResult();
#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
                    if(firstReady) _=OpenWidgetWhenReadyAsync();
#endif
                    if (!IsWorkbenchBundle) RevealContent();
                    else if (!revealed) _ = RevealLoadedPageAfterTimeoutAsync();
                    UpdateLocalDataTools(core.Source);
#if DESKTOP_PRODUCTION
                    WakeWebsiteSync();
#endif
                }
                else if (!ready.Task.IsCompleted) Fail("离线页面加载失败。请保留此安装与本机数据目录，重新打开或使用完整离线构建包。此应用不会改为连接线上网站。");
                else UpdateLocalDataTools(null);
            };
            if (IsWorkbenchBundle) await RegisterWorkbenchStylesAsync(core);
            core.Navigate(RequestPolicy.StartUrl);
        }
        catch (WebView2RuntimeNotFoundException)
        { Fail("缺少 Microsoft Edge WebView2 Runtime。请手动从 Microsoft 官方网站安装 Evergreen WebView2 Runtime 后重开。本程序不会自动下载或安装运行时，也未清除已有数据。官方地址：https://developer.microsoft.com/microsoft-edge/webview2/"); }
        catch (Exception ex) { Fail("无法初始化离线网页运行环境。已有数据未清除。\n" + ex.Message); }
    }
    private static async Task RegisterWorkbenchStylesAsync(CoreWebView2 core)
    {
        using var stream = typeof(OriginalUiWindow).Assembly.GetManifestResourceStream("DesktopWorkbenchCss")
            ?? throw new InvalidDataException("此版本缺少桌面工作台样式。");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var css = await reader.ReadToEndAsync();
        await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
            (() => {
                if (window !== window.top || location.origin !== {{JsonSerializer.Serialize(RequestPolicy.Origin)}} ||
                    (location.pathname !== "/" && location.pathname !== "/index.html")) return;
                const sheet = new CSSStyleSheet();
                sheet.replaceSync({{JsonSerializer.Serialize(css)}});
                document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
                const observeCaption = () => {
                    let last;
                    const update = () => {
                        const match = /^rgb\((\d+), (\d+), (\d+)\)$/.exec(getComputedStyle(document.body).backgroundColor);
                        if (!match) return;
                        const rgb = Number(match[1])*65536 + Number(match[2])*256 + Number(match[3]);
                        if (rgb !== last) { last = rgb; chrome.webview.postMessage("app-caption:"+rgb); }
                    };
                    const observer = new MutationObserver(update);
                    for (const el of [document.documentElement,document.body])
                        observer.observe(el,{attributes:true,attributeFilter:["class","style","data-theme"]});
                    matchMedia("(prefers-color-scheme: dark)").addEventListener("change",update);
                    update();
                };
                document.addEventListener("DOMContentLoaded",observeCaption,{once:true});
                const ready = () => {
                    if (!document.querySelector("#main .page-head,#main #page-header,#app [role=alert]")) return false;
                    // A hidden WebView can pause animation frames until it is shown.
                    if(document.hidden)chrome.webview.postMessage("app-ready");
                    else requestAnimationFrame(()=>requestAnimationFrame(()=>chrome.webview.postMessage("app-ready")));
                    return true;
                };
                if(!ready()){const observer=new MutationObserver(()=>{if(ready())observer.disconnect();});
                    observer.observe(document,{subtree:true,childList:true});}
            })();
            """);
    }

    private static CoreWebView2WebResourceResponse Denied(CoreWebView2Environment environment) =>
        environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes("This offline application blocks this request.")), 403, "Blocked",
            "Content-Type: text/plain; charset=utf-8\r\n" + RequestPolicy.SecurityHeaders);

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs args)
    {
        args.Cancel = true; args.Handled = true; BlockedDownloads++;
        MessageBox.Show(this,
            "离线页面不能把文件存到电脑上，这次没有保存。页面里的记录都还在，请不要因此删除。\n\n需要导出时，请联网打开网站版再下载。",
            "没有保存文件", MessageBoxButton.OK, MessageBoxImage.Information);
    }
    private async void OnClosing(object? sender, CancelEventArgs args)
    {
#if DESKTOP_PRODUCTION
        if (LiveWebsite && offlineDraftUnsaved && !closeAuthorized && MessageBox.Show(this,
            "断网草稿写入失败。请先复制需要保留的文字。仍要放弃这次输入并关闭吗？","断网草稿尚未保存",
            MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) {args.Cancel=true;return;}
        if (tray is not null && preferences.Resident && !exiting && !failed && !closeAuthorized) { args.Cancel=true; Hide(); return; }
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        // 书房还开着：主窗口先收起，书房接着读。等书房也关了，再照平时那样关。
        if (roomWindow is not null && tray is not null && !closeAuthorized && !failed && !exiting) {
            args.Cancel=true; closeWhenRoomCloses=readingKept=true; Hide(); return;
        }
        // The tray's 「退出」 sets exiting and always exits, even when the widget is kept.
        // 阅读小窗开着时也算挂件：主窗口收起，托盘图标在，小窗接着读。
        bool keepReading=readingWindow is {IsVisible:true} && tray is not null;
        if(preferences.KeepWidget && (stickyWindow!=null || keepReading) && !closeAuthorized && !failed && !exiting) {
            args.Cancel=true; closeWhenWidgetCloses=stickyWindow!=null; readingKept=keepReading; Hide(); return;
        }
#endif
        StopDesktopVoice(VoiceEnabled && !failed && ready.Task.IsCompletedSuccessfully ? Core : null);
#endif
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        if (!TryCloseNativeSticky()) {
#if DESKTOP_PRODUCTION
            exiting = false; // the widget kept the program open: a later × follows the tray/keep-widget settings again
#endif
            args.Cancel = true; return;
        }
#endif
        if (closeAuthorized) return;
        if (IsWorkbenchBundle) {
            if ((failed || !ready.Task.IsCompletedSuccessfully) && lastEdits.Length == 0) {
#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
                if(widgetRecorder!=null){
                    args.Cancel=true;
                    if(!flushingClose){flushingClose=true;await AuthorizeWindowClose();}
                }
#endif
                return;
            }
            args.Cancel = true;
            await CloseWorkbenchAsync();
            return;
        }
        if (failed || !ready.Task.IsCompletedSuccessfully) return;
        args.Cancel = true;
        if (flushingClose) return;
        flushingClose = true;
        var id = Guid.NewGuid().ToString("N");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var accepted = await Core.ExecuteScriptAsync("Boolean(window.haoduoyuLocalLifecycle && window.haoduoyuLocalLifecycle.requestFlush('" + id + "'))").WaitAsync(deadline.Token);
            if (accepted != "true") throw new InvalidOperationException("页面没有确认保存请求。");
            for (var n = 0; n < 100; n++)
            {
                await Task.Delay(100, deadline.Token);
                if (failed) throw new InvalidOperationException("页面进程已中断。");
                var reply = await Core.ExecuteScriptAsync("window.haoduoyuLocalLifecycle.status('" + id + "')").WaitAsync(deadline.Token);
                using var state = JsonDocument.Parse(reply);
                var value = state.RootElement.ValueKind == JsonValueKind.String ? state.RootElement.GetString()
                    : state.RootElement.ValueKind == JsonValueKind.Object && state.RootElement.TryGetProperty("state", out var field) ? field.GetString() : null;
                if (value == "complete") { closeAuthorized = true; Close(); return; }
                if (value != "pending") throw new InvalidOperationException("页面未能确认全部编辑已保存。");
            }
            throw new TimeoutException("等待本机保存超过 10 秒。");
        }
        catch (Exception ex)
        {
            CloseFailure = ex.Message;
#if DESKTOP_PRODUCTION
            exiting = false;
#endif
            // Resume is narrowly scoped to this request token. Queue it even after a renderer timeout.
            try { await Core.ExecuteScriptAsync("window.haoduoyuLocalLifecycle?.resume('" + id + "')").WaitAsync(TimeSpan.FromSeconds(2)); }
            catch { /* A failed renderer may be unreachable. Never clear its profile to recover. */ }
            // The window stays open: make sure it is on screen, not hidden behind a closed widget.
            RevealForCloseQuestion();
            MessageBox.Show(this, "尚未确认全部编辑已保存，窗口已保留。请检查页面保存提示后重试关闭。不会清除或重置任何本机数据。\n\n" + ex.Message,
                "暂未关闭", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            flushingClose = false;
            // A rejected close keeps this window alive. Restore settings tools that may
            // have been hidden while the save handshake was still running.
            if (!closeAuthorized && !failed) UpdateLocalDataTools(Core.Source);
        }
    }
    private void Fail(string message)
    {
        if (failed) return;
        failed = true; LastFailure = message;
#if DESKTOP_PRODUCTION
        StopDesktopVoice();
#endif
#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
        if (loadingOffscreen) Dispatcher.InvokeAsync(ShowWorkspace); // never fail unseen
#endif
        UpdateLocalDataTools(null);
        ready.TrySetException(new InvalidOperationException(message));
        browser.Visibility = Visibility.Collapsed;
        ShowChromeFailureContent(new TextBox { Text = message, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(32),
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontSize = 16, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        browser.Dispose();
    }
    private static void RejectEnvironmentOverrides()
    {
        foreach (var key in new[] { "WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", "WEBVIEW2_USER_DATA_FOLDER", "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
            "WEBVIEW2_PIPE_FOR_SCRIPT_DEBUGGER", "WEBVIEW2_WAIT_FOR_SCRIPT_DEBUGGER", "WEBVIEW2_RELEASE_CHANNEL_PREFERENCE" })
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key))) throw new InvalidOperationException("WebView2 环境覆盖设置不受此隔离版本支持：" + key);
    }
}
