#if DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Haoduoyu.NativeSticky;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private GlassTodoWindow? stickyWindow;
    private void EnableNativeStickyEntry(CoreWebView2 core)
    {
        core.Settings.IsWebMessageEnabled = true;
        core.WebMessageReceived += async (_, message) =>
        {
            if (RequestPolicy.IsNativeStickyOpenRequest(message.WebMessageAsJson, message.Source, core.Source))
                await ToggleWidgetAsync();
        };
    }

    private void AddNativeSticky(ContextMenu menu)
    {
        var item = new MenuItem { Header = "打开桌面便签" };
        menu.Items.Add(item);
        item.Click += async (_, _) =>
        {
            if (ready.Task.IsCompletedSuccessfully && !failed && RequestPolicy.IsSettingsDocument(Core.Source))
                await ToggleWidgetAsync();
        };
    }

    private Task ToggleWidgetAsync()
    {
        if (stickyWindow is null) return OpenNativeStickyAsync();
        stickyWindow.Close();
        return Task.CompletedTask;
    }

    private async Task OpenNativeStickyAsync()
    {
            if (!SupportsNativeData || recoveryStaging || failed || flushingClose || !ready.Task.IsCompletedSuccessfully ||
                !RequestPolicy.IsDocumentNavigation(Core.Source)) return;
        if (stickyWindow is not null) { stickyWindow.Activate(); return; }
        var epoch = importDocumentEpoch;
        var bridge = GetDataBridge();
        bool IsCurrent() => !failed && !flushingClose && importDocumentEpoch == epoch && RequestPolicy.IsDocumentNavigation(Core.Source);
        var transport = new StickyTransport(bridge, IsCurrent, profileDirectory, async () =>
        {
            if (!IsCurrent()) return;
#if DESKTOP_PRODUCTION
            WakeWebsiteSync();
#endif
            await Core.ExecuteScriptAsync("window.dispatchEvent(new Event('haoduoyu:native-todo-committed'))")
                .WaitAsync(TimeSpan.FromSeconds(2));
        });
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var model = new StickyViewModel(new LocalTodoClient(transport), today);
        var window = new GlassTodoWindow(model) { Title = "好多鱼 · 桌面便签" };
        window.OpenRequested += (_, _) => { Show(); if (WindowState==WindowState.Minimized) WindowState=WindowState.Normal; Activate(); };
        stickyWindow = window;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        var polling = false;
        string? observed = null;
        var date = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        timer.Tick += async (_, _) =>
        {
            if (polling || model.Busy || !IsCurrent() || !window.IsVisible || !window.CanRefreshFromHost) return;
            polling = true;
            try
            {
                var token = await bridge.TryReadStickyDayTokenAsync(date);
                if (token is null || token == observed || stickyWindow != window ||
                    !IsCurrent() || !window.CanRefreshFromHost) return;
                if (await model.RefreshAsync()) observed = token;
            }
            catch (Exception) { /* An unavailable read probe is retried on a later tick. */ }
            finally { polling = false; }
        };
        window.Closed += (_, _) => { timer.Stop(); stickyWindow = null; };
        try
        {
            window.Show();
        }
        catch (InvalidOperationException)
        {
            stickyWindow = null;
            MessageBox.Show(this, "暂时无法打开桌面便签。", "桌面便签", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        await model.RefreshAsync();
        if (stickyWindow == window) timer.Start();
    }

    private bool TryCloseNativeSticky()
    {
        stickyWindow?.Close();
        if (stickyWindow is null) return true;
        stickyWindow.Activate();
        return false;
    }

    private sealed class StickyTransport(TodoImportBridge bridge, Func<bool> isCurrent, string profile, Func<Task> notifyCommitted)
        : ILocalTodoTransport
    {
        private readonly string binding = profile + "|" + Guid.NewGuid().ToString("N");
        public string WorkspaceToken => isCurrent() ? binding : "";

        public async Task<JsonElement> CallAsync(string path, string method, JsonElement? body, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!isCurrent()) throw new LocalTodoApiException("WORKSPACE_CHANGED", true);
            try
            {
                var value = await bridge.CallStickyTodoAsync(path, method, body);
                if (method != "GET")
                {
                    try { await notifyCommitted(); }
                    catch { /* A paint notification cannot invalidate a committed transaction. */ }
                }
                return value;
            }
            catch (TodoImportException error) when (error.Code == "IDEMPOTENCY_CONFLICT")
            { throw new LocalTodoApiException("VERSION_CONFLICT", true); }
            catch (TodoImportException error) when (error.Code is "VERSION_CONFLICT" or "RECORD_DELETED" or
                "VALIDATION_ERROR" or "LOCAL_STORAGE_FAILURE" or "IMPORT_BAD_REQUEST" or "IMPORT_BUSY")
            { throw new LocalTodoApiException(error.Code, true); }
        }
    }
}
#endif
