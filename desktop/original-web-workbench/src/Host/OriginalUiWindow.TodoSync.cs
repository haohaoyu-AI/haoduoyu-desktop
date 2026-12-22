#if DESKTOP_PRODUCTION
using System.Globalization;
using System.Web;
using System.Windows.Threading;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private ReadOnlySyncTransport? websiteSyncTransport;
    private readonly DispatcherTimer websiteSyncTimer = new();
    private readonly CancellationTokenSource websiteSyncLifetime = new();
    private bool syncing, syncAgain;
    private int syncFailures;
    private bool bootstrapChecked;
    private DateTime nextBootstrapAttempt;
    private DateTime syncNotBefore;
    private string? selectedTodoDay, lastExactDay;
    private bool selectedDayChanged;
    internal string WebsiteSyncStatus { get; private set; } = "等待首次同步";

    internal void EnableWebsiteSync(ReadOnlySyncTransport transport)
    {
        if (websiteSyncTransport is not null || SyntheticTrial.Enabled || !SupportsNativeData ||
            recoveryWorkspace is not null || recoveryStaging)
            throw new InvalidOperationException("Automatic sync requires the primary workbench.");
        websiteSyncTransport = transport;
        websiteSyncTimer.Tick += (_, _) => WakeWebsiteSync();
        Activated += (_, _) => WakeWebsiteSync();
        InstallNetworkMonitor(transport);
        Closed += (_, _) => {
            websiteSyncTimer.Stop();
            websiteSyncLifetime.Cancel();
            transport.Dispose();
        };
    }

    private void ConnectWebsiteSyncWake(CoreWebView2 core)
    {
        core.Settings.IsWebMessageEnabled = true;
        core.SourceChanged += (_, _) => {
            string? day = null;
            if (RequestPolicy.IsDocumentNavigation(core.Source))
            {
                var query = HttpUtility.ParseQueryString(new Uri(core.Source).Query);
                if (query["page"] == "todos" && DateOnly.TryParseExact(query["date"], "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) day = query["date"];
            }
            if (day == selectedTodoDay) return;
            selectedTodoDay = day;
            selectedDayChanged = true;
            if (day is not null) WakeWebsiteSync();
        };
        core.WebMessageReceived += (_, message) => OnProxyMessage(core, message);
        core.WebMessageReceived += (_, message) => {
            if (message.WebMessageAsJson == "\"haoduoyu:todo-local-change\"" &&
                RequestPolicy.IsDocumentNavigation(message.Source) && RequestPolicy.IsDocumentNavigation(core.Source) &&
                new Uri(message.Source).GetLeftPart(UriPartial.Path) == new Uri(core.Source).GetLeftPart(UriPartial.Path))
                WakeWebsiteSync();
        };
    }

    private void SetWebsiteSyncStatus(string text)
    {
        WebsiteSyncStatus = text;
        var line=text.ReplaceLineEndings(" ");
        if(tray is not null){var tip=line.Length==0?App.ProductTitle:App.ProductTitle+" · "+line;tray.Text=tip.Length<=63?tip:tip[..62]+"…";}
        PostDesktopSyncStatus();
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        // 网站版没有同步状态栏，托盘图标也多半没开：在设置里也写出来。
        if(LiveWebsite){systemNotice=text;PostDesktopOptions();}
#endif
    }

    private void PostDesktopSyncStatus()
    {
        if (ready.Task.IsCompletedSuccessfully && !failed && !flushingClose && RequestPolicy.IsDocumentNavigation(Core.Source))
            Core.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(new {kind="desktop-sync-status",text=WebsiteSyncStatus}));
    }

    private async void WakeWebsiteSync()
    {
        if (websiteSyncTransport is not {} transport || websiteSyncLifetime.IsCancellationRequested || failed) return;
        if (!ready.Task.IsCompletedSuccessfully || flushingClose || !RequestPolicy.IsDocumentNavigation(Core.Source)) return;
        if (DateTime.UtcNow < syncNotBefore) return;
        if (syncing) { syncAgain = true; return; }
        syncing = true;
        SyncStarted();
        websiteSyncTimer.Stop();
        var retrySoon = false;
        var retryAfter = TimeSpan.Zero;
        // One round may not hang the loop: a stalled request or page call ends the round, which is retried.
        using var round = CancellationTokenSource.CreateLinkedTokenSource(websiteSyncLifetime.Token);
        round.CancelAfter(TimeSpan.FromMinutes(2));
        var token = round.Token;
        var epoch = importDocumentEpoch;
        void RequireCurrent()
        {
            token.ThrowIfCancellationRequested();
            if (failed || flushingClose || epoch != importDocumentEpoch || !RequestPolicy.IsDocumentNavigation(Core.Source))
                throw new TodoImportException("IMPORT_DOCUMENT_CHANGED");
        }
        try
        {
            RequireCurrent();
            var bridge = GetDataBridge();
            var bootstrapWaiting = false;
            if (!bootstrapChecked && DateTime.UtcNow >= nextBootstrapAttempt)
            {
                if (!(await bridge.WebsiteBootstrapStateAsync()).Needed) bootstrapChecked = true;
                else
                {
                    try
                    {
                        await DownloadIntoWorkspaceAsync(transport, token);
                        bootstrapChecked = true;
                        await Core.ExecuteScriptAsync("window.dispatchEvent(new Event('haoduoyu:native-todo-committed'))");
                        await Core.ExecuteScriptAsync("window.dispatchEvent(new Event('haoduoyu:website-read-refreshed'))");
                        nextWebsiteMirror = DateTime.UtcNow.AddMinutes(5);
#if DESKTOP_NATIVE_STICKY_CANDIDATE
                        refreshWidget?.Invoke();
#endif
                    }
                    catch (Exception) when (!token.IsCancellationRequested)
                    {
                        // A separate review/report endpoint can be offline while the todo feed is healthy.
                        // A returning connection retries at once (see OnConnectionRestored).
                        nextBootstrapAttempt = DateTime.UtcNow.AddMinutes(2);
                        bootstrapWaiting = true;
                    }
                }
            }
            var conflict = false;
            var waiting = false;
            var confirming = false;
            var textWaiting = false;
            async Task<DesktopTodoPlan> Reconcile(WebsiteTodoWindow window)
            {
                RequireCurrent();
                var plan = await bridge.PrepareDesktopTodoSyncAsync(window);
                RequireCurrent();
                transport.RememberVerifiedTodoWindow(window);
                if (plan.Changed > 0)
                {
                    await Core.ExecuteScriptAsync("window.dispatchEvent(new Event('haoduoyu:native-todo-committed'))");
#if DESKTOP_NATIVE_STICKY_CANDIDATE
                    // Website changes reach the widget now instead of on its next slow check.
                    refreshWidget?.Invoke();
#endif
                }
                conflict |= plan.Conflicts > 0;
                textWaiting |= plan.TextPending > 0;
                waiting |= !window.CanWrite && plan.Pending > plan.TextPending;
                confirming |= window.CanWrite && plan.Pending > plan.TextPending && plan.PendingDates.Length == 0;
                var next = 0;
                try
                {
                    while (next < plan.Operations.Length)
                    {
                        RequireCurrent();
                        var item = plan.Operations[next++];
                        DesktopWriteResult result;
                        try { result = await transport.WriteTodoAsync(window, item, token); }
                        catch (WebsiteReadException error) when (error.Status is 412 or 429 || error.Message=="OFFLINE_SCOPE_CHANGED")
                        {
                            RequireCurrent();
                            await bridge.FinishDesktopTodoSyncAsync(window.Scope, item.OperationId, "retry");
                            throw;
                        }
                        RequireCurrent();
                        var outcome=result.Outcome;
                        await bridge.FinishDesktopTodoSyncAsync(window.Scope, item.OperationId, outcome,result.Current);
                        conflict |= outcome == "conflict";
                        retrySoon |= outcome == "accepted";
                        if (outcome is "retry" or "unknown") { waiting = true; break; }
                    }
                }
                finally
                {
                    // Claims for commands never sent can be released immediately. A closed
                    // or replaced renderer recovers its outstanding leases after restart.
                    while (next < plan.Operations.Length && !token.IsCancellationRequested &&
                        !flushingClose && !failed && epoch == importDocumentEpoch)
                        await bridge.FinishDesktopTodoSyncAsync(window.Scope, plan.Operations[next++].OperationId, "retry");
                }
                return plan;
            }
            var recent = await transport.ReadTodoWindowAsync(token);
            var recentPlan = await Reconcile(recent);
            var days = new SortedSet<string>(recentPlan.PendingDates, StringComparer.Ordinal);
            var coverage = recent.Window.GetProperty("coverage");
            var latestDate = coverage.GetProperty("to").GetString();
            if (selectedTodoDay is {} viewed && (string.CompareOrdinal(viewed,coverage.GetProperty("from").GetString()) < 0 ||
                string.CompareOrdinal(viewed,latestDate) > 0)) days.Add(viewed);
            if (days.Count > 0)
            {
                var day = selectedDayChanged && selectedTodoDay is {} selected && days.Contains(selected) ? selected :
                    days.FirstOrDefault(d => string.CompareOrdinal(d,lastExactDay) > 0) ?? days.Min!;
                selectedDayChanged = false;
                lastExactDay = day;
                var exact = await transport.ReadTodoWindowAsync(token,day);
                if (exact.Scope != recent.Scope) throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED");
                await Reconcile(exact);
            }
            SetWebsiteSyncStatus(conflict ? "待办有冲突，本机与网站的更改均已保留。" :
                waiting ? "待办已保存在本机，正在等待网站同步。" :
                confirming ? "正在核对待办是否已同步。" :
                textWaiting ? "待办文字已保存在本机，网站更新后会自动同步。" :
                bootstrapWaiting ? "部分网站资料仍待下载，将在后台重试。" : "");
            await Core.ExecuteScriptAsync("window.dispatchEvent(new Event('haoduoyu:desktop-status'))");
            if (bootstrapChecked && !retrySoon)
                _ = RefreshWebsiteReadMirrorAsync(transport, recent, latestDate, epoch, websiteSyncLifetime.Token);
            syncFailures = waiting ? Math.Min(syncFailures + 1, 8) : 0;
        }
        catch (OperationCanceledException) when (websiteSyncLifetime.IsCancellationRequested) { }
        catch (TodoImportException error) when (error.Code == "IMPORT_DOCUMENT_CHANGED") { }
        catch (Exception error)
        {
            if (error is WebsiteReadException { Status: 429 } limit)
            {
                retryAfter = TimeSpan.FromMilliseconds(Math.Min(TimeSpan.FromDays(1).TotalMilliseconds, limit.RetryAfterMs));
                syncNotBefore = DateTime.UtcNow + retryAfter;
            }
            if (!websiteSyncLifetime.IsCancellationRequested && !failed && !flushingClose)
                SetWebsiteSyncStatus(error is WebsiteReadException { Message: "OFFLINE_SCOPE_CHANGED" } or
                    TodoImportException { Code: "OFFLINE_SCOPE_CHANGED" }
                    ? "网站工作区与本机绑定不一致，待办同步已暂停，将自动重新核对。"
                    : "待办暂未同步，资料已保存在本机，将自动重试。");
            syncFailures = Math.Min(syncFailures + 1, 8);
        }
        finally
        {
            syncing = false;
            SyncFinished();
            if (!websiteSyncLifetime.IsCancellationRequested && !failed)
            {
                // 2 s, 5 s, 15 s, 30 s, then every minute until the website answers again.
                var delay = syncFailures > 0 ? RetrySchedule.After(syncFailures) :
                    TimeSpan.FromSeconds(syncAgain || retrySoon ? 2 : IsActive ? 60 : 300);
                websiteSyncTimer.Interval = retryAfter > delay ? retryAfter : delay;
                syncAgain = false;
                websiteSyncTimer.Start();
            }
        }
    }
}
#endif
