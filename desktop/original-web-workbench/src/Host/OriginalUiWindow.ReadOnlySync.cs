#if DESKTOP_READ_ONLY_SYNC_CANDIDATE
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    internal Func<ReadOnlySyncTransport> WebsiteTransportFactory { get; set; } = () => new ReadOnlySyncTransport();
    private void AddReadOnlySync(ContextMenu menu)
    {
        var item = new MenuItem { Header = "网站资料（只读下载）" };
        menu.Items.Add(item);
        item.Click += (_, _) =>
        {
            if (!SyntheticTrial.Enabled || failed || flushingClose || !ready.Task.IsCompletedSuccessfully ||
                !RequestPolicy.IsSettingsDocument(Core.Source)) return;
            try
            {
                RejectEnvironmentOverrides();
                var cache = Path.Combine(profileDirectory, "WebsiteReadOnly", "v1");
                FileSystemTrust.RejectLinksInExistingPath(cache);
                using var transport = WebsiteTransportFactory();
                var view = new WebView2CompositionControl { AllowExternalDrop = false, AllowDrop = false };
                var dialog = new Window { Owner = this, Title = "网站资料（只读下载）", Content = view,
                    Width = 590, Height = 530, MinWidth = 360, MinHeight = 360, ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner };
                using var closed = new CancellationTokenSource();
                ReadOnlySyncBrowser? controller = null;
                dialog.Closed += (_, _) => { closed.Cancel(); controller?.Dispose(); view.Dispose(); };
                dialog.Loaded += async (_, _) =>
                {
                    var token = closed.Token;
                    try
                    {
                        var environment = await CoreWebView2Environment.CreateAsync(null, cache, new CoreWebView2EnvironmentOptions(
                            "--disable-background-networking --disable-component-update --disable-sync --no-pings --host-resolver-rules=\"MAP * ~NOTFOUND\"")
                            { AllowSingleSignOnUsingOSPrimaryAccount = false, ExclusiveUserDataFolderAccess = true }).WaitAsync(token);
                        if (!string.Equals(Path.TrimEndingDirectorySeparator(environment.UserDataFolder), cache, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("网站只读资料目录不匹配。");
                        await view.EnsureCoreWebView2Async(environment).WaitAsync(token);
                        var epoch = importDocumentEpoch;
                        async Task<WebsiteReviewReceipt> DownloadReview(CancellationToken cancellation)
                        {
                            if (recoveryWorkspace is not null || recoveryStaging)
                                throw new WebsiteReadException("REVIEW_PRIMARY_ONLY");
                            var snapshot = await transport.DownloadReviewAsync(cancellation);
                            cancellation.ThrowIfCancellationRequested();
                            if (failed || flushingClose || epoch != importDocumentEpoch || !RequestPolicy.IsSettingsDocument(Core.Source))
                                throw new WebsiteReadException("REVIEW_WORKSPACE_CHANGED");
                            return await GetDataBridge().CacheWebsiteReviewAsync(snapshot);
                        }
                        controller = new ReadOnlySyncBrowser(view.CoreWebView2, environment, transport, DownloadReview);
                        controller.Start();
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                    catch (Exception)
                    {
                        if (!token.IsCancellationRequested)
                            dialog.Content = new TextBlock { Text = "网站只读资料窗口无法打开。已保存的资料仍保留。", Margin = new Thickness(24),
                                TextWrapping = TextWrapping.Wrap };
                    }
                };
                dialog.ShowDialog();
            }
            catch (Exception)
            {
                MessageBox.Show(this, "网站只读资料窗口无法打开。已保存的资料仍保留。", "网站资料",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
    }
}
#endif
