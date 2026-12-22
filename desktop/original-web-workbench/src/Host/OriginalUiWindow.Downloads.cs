#if DESKTOP_PRODUCTION
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Xml.Linq;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Windows.UI.Notifications;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    // 下载没结束前留着，不然进度事件会跟着被回收。
    private readonly List<CoreWebView2DownloadOperation> downloads = [];
    // 点链接下载时，网页会先当成换页再变成下载。记下是哪一次，页面其实还在，不当成打不开。
    private int downloadGeneration = -1;

    // 一段长录音会分成几个文件，一个一个问，不叠着弹。
    private readonly SemaphoreSlim savePrompt = new(1);

    /// <summary>网站自己的文件先问存到哪里，再下载；别的来源一律拦下。存好以后不自动打开。</summary>
    private void OnWebsiteDownload(object? sender, CoreWebView2DownloadStartingEventArgs args)
    {
        args.Handled = true;
        if (!websiteReady) { downloadGeneration = websiteGeneration; _ = StayOnPageAsync(websiteGeneration); }
        var core = Core;
        if (!DownloadPolicy.Allowed(core.Source, args.DownloadOperation.Uri))
        {
            args.Cancel = true; BlockedDownloads++;
            Dispatcher.InvokeAsync(() => MessageBox.Show(this, "这个文件不是好多鱼网站自己的，已拦下，没有下载。", "没有下载",
                MessageBoxButton.OK, MessageBoxImage.Information));
            return;
        }
        var waiting = args.GetDeferral();
        // 先让网页的事件处理完，再弹「另存为」。
        Dispatcher.InvokeAsync(async () =>
        {
            await savePrompt.WaitAsync();
            try
            {
                if (surfaceClosed || await core.ExecuteScriptAsync("navigator.userActivation?.hasBeenActive!==false") != "true")
                {
                    // 主人没点过页面，网页自己要存文件：不理。
                    args.Cancel = true; BlockedDownloads++; return;
                }
                var name = DownloadPolicy.FileName(args.ResultFilePath);
                var extension = Path.GetExtension(name);
                var dialog = new SaveFileDialog
                {
                    Title = "另存为", FileName = name, InitialDirectory = DownloadsFolder(), OverwritePrompt = true, AddToRecent = false,
                    Filter = extension.Length > 1 ? $"{extension[1..].ToUpperInvariant()} 文件|*{extension}|所有文件|*.*" : "所有文件|*.*",
                };
                if (dialog.ShowDialog(this) != true) { args.Cancel = true; return; }
                args.ResultFilePath = dialog.FileName;
                FollowDownload(args.DownloadOperation, dialog.FileName);
            }
            catch (Exception) { args.Cancel = true; DownloadNotice("没有下载成功", "请回到网页再点一次。"); }
            finally { savePrompt.Release(); waiting.Complete(); }
        });
    }

    /// <summary>链接变成下载以后页面没有换，重新核对一遍，挂件和录音接着用。</summary>
    private async Task StayOnPageAsync(int generation)
    {
        await Task.Delay(500);
        if (!surfaceClosed && !websiteReady && generation == websiteGeneration) await CheckWebsitePage();
    }

    private void FollowDownload(CoreWebView2DownloadOperation download, string path)
    {
        downloads.Add(download);
        download.StateChanged += (_, _) =>
        {
            if (download.State == CoreWebView2DownloadState.InProgress || !downloads.Remove(download)) return;
            if (download.State == CoreWebView2DownloadState.Completed)
                DownloadNotice("已下载 " + Path.GetFileName(path), "在 " + Path.GetDirectoryName(path));
            else DownloadNotice("没有下载完 " + Path.GetFileName(path), "请检查网络和电脑剩余空间，再点一次下载。");
        };
    }

    private void DownloadNotice(string title, string text)
    {
        try
        {
            var xml = new XElement("toast", new XElement("visual", new XElement("binding", new XAttribute("template", "ToastGeneric"),
                new XElement("text", title), new XElement("text", text))), new XElement("audio", new XAttribute("silent", "true")));
            var doc = new Windows.Data.Xml.Dom.XmlDocument();
            doc.LoadXml(xml.ToString());
            ToastNotificationManager.CreateToastNotifier(App.ProductionWorkspaceName).Show(new ToastNotification(doc));
        }
        catch (Exception) { SetWebsiteSyncStatus(title + "，" + text); }
    }

    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, IntPtr token, out IntPtr path);
    private static string DownloadsFolder()
    {
        var pointer = IntPtr.Zero;
        try
        {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out pointer) == 0 &&
                Marshal.PtrToStringUni(pointer) is { Length: > 0 } path && Directory.Exists(path)) return path;
        }
        finally { Marshal.FreeCoTaskMem(pointer); }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}
#endif
