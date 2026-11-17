#if DESKTOP_PUBLIC_CONNECTION_CANDIDATE
using System.Windows;
using System.Windows.Controls;
using Haoduoyu.Api;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private void AddPublicConnectionCheck(ContextMenu menu)
    {
        var item = new MenuItem { Header = "核对网站连接" };
        menu.Items.Add(item);
        item.Click += async (_, _) =>
        {
            if (failed || flushingClose || !ready.Task.IsCompletedSuccessfully ||
                !RequestPolicy.IsSettingsDocument(Core.Source)) return;
            var epoch = importDocumentEpoch;
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            EventHandler cancelOnClose = (_, _) => cancellation.Cancel();
            Closed += cancelOnClose;
            item.IsEnabled = false;
            item.Header = "正在核对网站连接…";
            try
            {
                using var api = new WorkbenchApi();
                await api.ProbePublicWorkspaceAsync(cancellation.Token);
                if (CanPresentProbe(epoch))
                    MessageBox.Show(this,
                        "公开连接与工作区归属已核对。\n\n此入口仅核对连接，双向同步仍在开发中。",
                        "网站连接", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (ApiCallException error)
            {
                if (CanPresentProbe(epoch)) MessageBox.Show(this, error.Message, "网站连接", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (OperationCanceledException)
            {
                if (CanPresentProbe(epoch)) MessageBox.Show(this, "连接核对超时。", "网站连接", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception)
            {
                if (CanPresentProbe(epoch)) MessageBox.Show(this, "网站返回的连接资料无法核对。", "网站连接", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                Closed -= cancelOnClose;
                item.Header = "核对网站连接";
                item.IsEnabled = true;
            }
        };
    }

    private bool CanPresentProbe(int epoch) => IsVisible && !failed && !flushingClose &&
        importDocumentEpoch == epoch && RequestPolicy.IsSettingsDocument(Core.Source);
}
#endif
