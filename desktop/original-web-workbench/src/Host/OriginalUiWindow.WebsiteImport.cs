#if DESKTOP_PRODUCTION
using System.Text.Json;
using System.Windows;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed record WebsiteWorkbenchReceipt(int Rows, int Todos, int LegacyNotes, int Reminders, int MemoGroups,
    int Memos, int AiReports, int SkippedNoteEntries, int SkippedFutureTodos, int SkippedLabels,
    string CoverageFrom, string CoverageTo, bool Repeated);
internal sealed record WebsiteImportReceipt(WebsiteWorkbenchReceipt Workbench, WebsiteReviewReceipt Review);
internal sealed class ReviewImportException(WebsiteWorkbenchReceipt workbench, Exception cause)
    : Exception("REVIEW_IMPORT_INCOMPLETE", cause)
{
    internal WebsiteWorkbenchReceipt Workbench => workbench;
}

internal sealed partial class ReadOnlySyncTransport
{
    internal async Task<(WebsiteReviewSnapshot Review, JsonElement Window, List<JsonElement> AiReports)>
        ReadWebsiteImportAsync(CancellationToken cancellation)
    {
        var review = await DownloadReviewAsync(cancellation);
        var window = await GetDataAsync(Snapshot + "recent" + Version, cancellation);
        if (!window.TryGetProperty("index", out var index) || ReadText(index, "scope_id") != review.SourceScope)
            throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED");
        var reports = await DownloadAiReportsAsync(cancellation);
        if (review.SourceScope != await ReadReviewScopeAsync(cancellation))
            throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED");
        return (review, window, reports);
    }
}

internal sealed partial class OriginalUiWindow
{
    internal async Task<WebsiteImportReceipt> DownloadIntoWorkspaceAsync(ReadOnlySyncTransport transport, CancellationToken cancellation)
    {
        await Ready.WaitAsync(cancellation);
        if (SyntheticTrial.Enabled || !SupportsNativeData || recoveryWorkspace is not null || recoveryStaging ||
            failed || flushingClose || !RequestPolicy.IsDocumentNavigation(Core.Source))
            throw new WebsiteReadException("REVIEW_PRIMARY_ONLY");

        var epoch = importDocumentEpoch;
        var data = await transport.ReadWebsiteImportAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (failed || flushingClose || epoch != importDocumentEpoch)
            throw new WebsiteReadException("REVIEW_WORKSPACE_CHANGED");

        var bridge = GetDataBridge();
        var workbench = await bridge.ImportWebsiteWorkbenchAsync(data.Review.SourceScope, [data.Window], data.AiReports);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            var review = await bridge.CacheWebsiteReviewAsync(data.Review);
            return new WebsiteImportReceipt(workbench, review);
        }
        catch (Exception error)
        {
            // The business database and review cache have separate IndexedDB transactions.
            throw new ReviewImportException(workbench, error);
        }
    }

    internal async Task ImportWebsiteReviewAsync()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        void Cancel(object? sender, EventArgs args) => cancellation.Cancel();
        Closed += Cancel;
        try
        {
            using var transport = new ReadOnlySyncTransport();
            var result = await DownloadIntoWorkspaceAsync(transport, cancellation.Token);
            if (IsLoaded)
            {
                var work = result.Workbench;
                var summary = $"工作台已核对 {work.Rows} 条，V字内容复盘已核对 {result.Review.Rows} 条。"
                    + $"\n日期待办和笔记范围为 {work.CoverageFrom} 至 {work.CoverageTo}。";
                if (work.SkippedNoteEntries + work.SkippedFutureTodos + work.SkippedLabels > 0)
                    summary += $"\n当前投影未导入 {work.SkippedNoteEntries} 条笔记、{work.SkippedFutureTodos} 条未来待办和 {work.SkippedLabels} 个标签。";
                MessageBox.Show(this, summary,
                    "网站资料已导入", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception error)
        {
            if (!IsLoaded) return;
            var message = error switch
            {
                ReviewImportException e => $"工作台已核对 {e.Workbench.Rows} 条，V字复盘尚待核对。可重新运行导入。",
                WebsiteReadException { Status: 429 } => "网站暂时限流，请稍后重新导入。",
                WebsiteReadException { Message: "NETWORK_UNAVAILABLE" } => "暂时无法连接网站。请检查网络后重新导入。",
                WebsiteReadException { Message: "OFFLINE_SCOPE_CHANGED" } => "下载前后的工作区归属不一致，已停止本次导入。",
                TodoImportException { Code: "IMPORT_STATE_UNKNOWN" } => "本地保存结果尚待核对，请重开工作台后重试。",
                TodoImportException { Code: "IMPORT_CONFLICT" } => "此工作区已有本地资料或不同的导入记录，本次导入已停止。",
                OperationCanceledException => "读取超时，请稍后重新导入。",
                _ => "本次导入未完成。请检查网站连接及本机工作区后重试。"
            };
            MessageBox.Show(this, message, "网站资料导入", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { Closed -= Cancel; }
    }
}
#endif
