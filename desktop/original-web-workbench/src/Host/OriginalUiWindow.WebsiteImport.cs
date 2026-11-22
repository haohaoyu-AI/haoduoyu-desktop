#if DESKTOP_PRODUCTION
using System.Text.Json;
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
    private bool websiteMirrorRunning;
    private DateTime nextWebsiteMirror;
    private long? lastWebsiteMirrorRevision;
    private string? lastWebsiteMirrorDay;

    private async Task RefreshWebsiteReadMirrorAsync(ReadOnlySyncTransport transport,
        WebsiteTodoWindow verifiedRecent, string? day, int epoch, CancellationToken token)
    {
        if (websiteMirrorRunning || DateTime.UtcNow < nextWebsiteMirror || verifiedRecent.Revision is null ||
            lastWebsiteMirrorRevision == verifiedRecent.Revision && lastWebsiteMirrorDay == day) return;
        websiteMirrorRunning = true;
        nextWebsiteMirror = DateTime.UtcNow.AddMinutes(5);
        try
        {
            var (review, reports) = await transport.ReadWebsiteMirrorAsync(verifiedRecent, token);
            token.ThrowIfCancellationRequested();
            if (failed || flushingClose || epoch != importDocumentEpoch || !RequestPolicy.IsDocumentNavigation(Core.Source)) return;
            var bridge = GetDataBridge();
            await bridge.ImportWebsiteWorkbenchAsync(verifiedRecent.Scope, [verifiedRecent.Window], reports);
            token.ThrowIfCancellationRequested();
            if (failed || flushingClose || epoch != importDocumentEpoch || !RequestPolicy.IsDocumentNavigation(Core.Source)) return;
            await bridge.CacheWebsiteReviewAsync(review);
            lastWebsiteMirrorRevision = verifiedRecent.Revision;
            lastWebsiteMirrorDay = day;
            if (!token.IsCancellationRequested && !failed && !flushingClose && epoch == importDocumentEpoch)
                await Core.ExecuteScriptAsync("window.dispatchEvent(new Event('haoduoyu:website-read-refreshed'))");
        }
        catch (WebsiteReadException error) when (error.Status == 429)
        {
            nextWebsiteMirror = DateTime.UtcNow.AddMilliseconds(
                Math.Clamp(error.RetryAfterMs, TimeSpan.FromMinutes(5).TotalMilliseconds, TimeSpan.FromDays(1).TotalMilliseconds));
        }
        catch (WebsiteReadException error) when (error.Status == 409)
        {
            nextWebsiteMirror = DateTime.UtcNow.AddMinutes(1);
        }
        catch (Exception)
        {
            // A failed refresh leaves the prior local read views available and
            // never stops the independent todo queue from making progress.
        }
        finally { websiteMirrorRunning = false; }
    }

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
}
#endif
