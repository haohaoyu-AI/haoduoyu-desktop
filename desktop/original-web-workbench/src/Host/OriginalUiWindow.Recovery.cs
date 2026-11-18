using System.IO;
using System.Windows;
using System.Windows.Controls;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private readonly string recoveryRoot;
    private readonly RecoveryWorkspace? recoveryWorkspace;
    private readonly Dictionary<string, OriginalUiWindow> openRecoveries = new(StringComparer.Ordinal);
    private bool recoveryStaging;

    private void AddRecoveryMenu(ItemsControl menu)
    {
        var restore = new MenuItem { Header = "从本机备份恢复到独立工作区" };
        restore.Click += (_, _) =>
        {
            if (OpenTodoRestore() is { } dialog) dialog.ShowDialog();
            else MessageBox.Show(this, "请等待本机页面加载后再试。", "恢复备份");
        };
        var open = new MenuItem { Header = "打开已恢复的工作区" };
        open.Click += async (_, _) => await SelectRecoveredWorkspaceAsync();
        menu.Items.Add(new Separator());
        menu.Items.Add(restore);
        menu.Items.Add(open);
    }

    internal TodoRestoreWindow? OpenTodoRestore()
    {
        if (failed || flushingClose || recoveryWorkspace is not null || !ready.Task.IsCompletedSuccessfully || !SupportsNativeData)
            return null;
        return new TodoRestoreWindow(this, json => GetDataBridge().PreviewRestoreAsync(json), RestoreWorkspaceAsync);
    }

    private async Task<TodoRestoreResult> RestoreWorkspaceAsync(string backupJson, string sha256)
    {
        if (IsAtOrInside(recoveryRoot, profileDirectory)) throw new TodoImportException("RESTORE_WORKSPACE_INVALID");
        var workspace = RecoveryWorkspace.Begin(recoveryRoot, sha256);
        if (openRecoveries.ContainsKey(workspace.Id)) throw new TodoImportException("BACKUP_WORKSPACE_ACTIVE");
        var target = CreateRecoveryWindow(workspace, staging: true);
        try
        {
            target.Show();
            await target.Ready.WaitAsync(TimeSpan.FromSeconds(30));
            var result = await target.GetDataBridge().RestoreAsync(backupJson, sha256, workspace.Completed);
            if (result.Sha256 != workspace.Sha256 || result.Status is not ("restored" or "already-restored"))
                throw new TodoImportException("IMPORT_STATE_UNKNOWN");
            if (result.Status == "restored")
            {
                var readback = await target.GetDataBridge().RestoreAsync(backupJson, sha256, verifyOnly: true);
                if (readback != result with { Status = "already-restored" })
                    throw new TodoImportException("IMPORT_STATE_UNKNOWN");
            }
            workspace.MarkComplete();
            await target.ShowRecoveredContentsAsync();
            return new TodoRestoreResult(result.Status, workspace.Id, result.Sha256,
                result.Entities, result.Outbox, result.Conflicts, result.Meta);
        }
        catch
        {
            // Staging was never enabled for user edits. The intent/profile remain for reconciliation.
            target.closeAuthorized = true;
            target.Close();
            throw;
        }
    }

    internal async Task<OriginalUiWindow> OpenRecoveredWorkspaceAsync(string id)
    {
        if (recoveryWorkspace is not null || !SupportsNativeData) throw new TodoImportException("RESTORE_DISABLED");
        if (openRecoveries.TryGetValue(id, out var existing)) { existing.Activate(); return existing; }
        var workspace = RecoveryWorkspace.Open(recoveryRoot, id);
        var target = CreateRecoveryWindow(workspace, staging: false);
        try
        {
            target.Show();
            await target.Ready.WaitAsync(TimeSpan.FromSeconds(30));
            return target;
        }
        catch
        {
            target.closeAuthorized = true;
            target.Close();
            throw;
        }
    }

    private OriginalUiWindow CreateRecoveryWindow(RecoveryWorkspace workspace, bool staging)
    {
        // No restore path is derived from the selected file or document. It is always a child of the
        // native recovery root, and must be physically separate from this window's daily profile.
        if (IsAtOrInside(workspace.Profile, profileDirectory) || IsAtOrInside(profileDirectory, workspace.Profile))
            throw new TodoImportException("RESTORE_WORKSPACE_INVALID");
        FileSystemTrust.RejectLinksInExistingPath(workspace.Profile);
        Directory.CreateDirectory(workspace.Profile);
        RecoveryWorkspace.ValidateProfile(workspace.Profile);
        var target = new OriginalUiWindow(assets, workspace.Profile, recoveryRoot, workspace, staging,
            showLocalDataTools: localDataTools is not null);
        if (staging)
        {
            target.ShowActivated = false;
            target.ShowInTaskbar = false;
            target.Opacity = 0;
            target.IsEnabled = false;
        }
        openRecoveries.Add(workspace.Id, target);
        target.Closed += (_, _) => openRecoveries.Remove(workspace.Id);
        return target;
    }

    private static bool IsAtOrInside(string path, string parent)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(parent), Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private async Task ShowRecoveredContentsAsync()
    {
        // The staging page was never interactive. Reload it once to show the now-committed state.
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnNavigation(object? sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            if (args.IsSuccess && RequestPolicy.IsDocumentNavigation(Core.Source)) loaded.TrySetResult();
            else loaded.TrySetException(new TodoImportException("IMPORT_DOCUMENT_CHANGED"));
        }
        Core.NavigationCompleted += OnNavigation;
        try
        {
            Core.Reload();
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally { Core.NavigationCompleted -= OnNavigation; }
        recoveryStaging = false;
        importDocumentEpoch++;
        importBridge = null;
        ShowInTaskbar = true;
        Opacity = 1;
        IsEnabled = true;
        Activate();
    }

    private async Task SelectRecoveredWorkspaceAsync()
    {
        try
        {
            var ids = RecoveryWorkspace.CompletedIds(recoveryRoot);
            if (ids.Length == 0)
            {
                MessageBox.Show(this, "没有已完成的恢复工作区。如果上次恢复中断，请重新选择同一份备份。", "打开恢复工作区");
                return;
            }
            var list = new ListBox { ItemsSource = ids, SelectedIndex = 0, Margin = new Thickness(0, 8, 0, 8) };
            var button = new Button { Content = "打开独立工作区", Padding = new Thickness(8, 5, 8, 5), IsDefault = true };
            var layout = new DockPanel { Margin = new Thickness(16) };
            var help = new TextBlock { Text = "选择恢复完成时显示的工作区编号。", TextWrapping = TextWrapping.Wrap };
            DockPanel.SetDock(help, Dock.Top);
            DockPanel.SetDock(button, Dock.Bottom);
            layout.Children.Add(help);
            layout.Children.Add(button);
            layout.Children.Add(list);
            var picker = new Window { Owner = this, Title = "已恢复的工作区", ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 390, Height = 300, Content = layout };
            button.Click += (_, _) => { if (list.SelectedItem is string) picker.DialogResult = true; };
            if (picker.ShowDialog() == true && list.SelectedItem is string id) await OpenRecoveredWorkspaceAsync(id);
        }
        catch
        {
            MessageBox.Show(this, "无法打开所选恢复工作区。请确认没有在另一个窗口中打开，并保留原备份。", "打开恢复工作区");
        }
    }
}
