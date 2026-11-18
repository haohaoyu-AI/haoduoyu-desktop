using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Win32;

namespace Haoduoyu.OriginalUi;

internal sealed class TodoRestoreWindow : Window
{
    private readonly Func<string, Task<TodoRestorePreview>> previewBackup;
    private readonly Func<string, string, Task<TodoRestoreResult>> restoreBackup;
    private readonly Button choose = MakeButton("选择本机逻辑备份", "RecoveryChoose");
    private readonly Button confirm = MakeButton("确认恢复到独立工作区", "RecoveryConfirm");
    private readonly Button dismiss = MakeButton("关闭", "RecoveryClose");
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) };
    private (string Path, TodoRestorePreview Preview)? review;
    private bool busy, stateUnknown;

    internal TodoRestoreWindow(Window owner, Func<string, Task<TodoRestorePreview>> preview, Func<string, string, Task<TodoRestoreResult>> restore)
    {
        previewBackup = preview;
        restoreBackup = restore;
        Owner = owner;
        Title = "本机数据 · 备份恢复";
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var area = SystemParameters.WorkArea;
        var fit = StartupWindowBounds.Fit(area.Left, area.Top, area.Width, area.Height);
        Width = Math.Min(660, fit.Width);
        Height = Math.Min(560, fit.Height);
        MinWidth = Math.Min(340, Width);
        MinHeight = Math.Min(260, Height);

        var layout = new StackPanel { Margin = new Thickness(18) };
        layout.Children.Add(new TextBlock {
            Text = "选择工作台生成的本机逻辑备份。恢复使用独立工作区，保留当前工作台和原备份。相同文件对应同一恢复工作区。已有工作区内容变化或正在使用时，恢复会停止。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        layout.Children.Add(new TextBlock {
            Text = "备份的格式、名称与校验值用于核对文件，不能证明文件来自可信来源。请选择您确认可信的备份。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14)
        });
        AutomationProperties.SetAutomationId(status, "RecoveryStatus");
        layout.Children.Add(choose);
        layout.Children.Add(confirm);
        layout.Children.Add(status);
        layout.Children.Add(dismiss);
        Content = new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        choose.Click += async (_, _) => await ChooseAsync();
        confirm.Click += async (_, _) => await PromptAndRestoreAsync();
        dismiss.Click += (_, _) => Close();
        Closing += (_, args) => { if (busy) args.Cancel = true; };
        UpdateControls();
    }

    internal bool CanConfirm => !busy && !stateUnknown && review is not null;
    internal string StatusText => status.Text;
    internal Exception? LastFailure { get; private set; }

    private static Button MakeButton(string label, string automationId)
    {
        var button = new Button {
            Content = label, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 146,
            Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, 8)
        };
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }

    private void UpdateControls()
    {
        choose.IsEnabled = !busy && !stateUnknown;
        confirm.IsEnabled = CanConfirm;
        dismiss.IsEnabled = !busy;
    }

    private async Task ChooseAsync()
    {
        if (busy || stateUnknown) return;
        var picker = new OpenFileDialog {
            Title = "选择可信的本机逻辑备份", Filter = "本机逻辑备份 (*.json)|*.json",
            InitialDirectory = SyntheticTrial.FileDialogDirectory, ClientGuid = SyntheticTrial.FileDialogClientGuid,
            DereferenceLinks = !SyntheticTrial.Enabled,
            CheckFileExists = true, CheckPathExists = true, ValidateNames = true, Multiselect = false, AddToRecent = false
        };
        if (picker.ShowDialog(this) == true) await PreviewFileAsync(picker.FileName);
    }

    internal async Task<TodoRestorePreview?> PreviewFileAsync(string path)
    {
        if (busy || stateUnknown) return null;
        review = null;
        LastFailure = null;
        busy = true;
        UpdateControls();
        status.Text = "正在只读校验备份文件。";
        try
        {
            await using var file = await TodoRestoreFiles.OpenAsync(path);
            var summary = await previewBackup(file.Json);
            if (summary.Format != TodoRestoreFiles.Format || summary.Name != TodoRestoreFiles.DatabaseName
                || summary.Sha256 != file.Sha256 || !ValidCounts(summary.Entities, summary.Outbox, summary.Conflicts, summary.Meta))
                throw new TodoImportException("BACKUP_INVALID");
            review = (file.Path, summary);
            status.Text = $"已通过备份预览。本次尚未恢复，也未创建新的工作区。\n格式：{summary.Format}\n来源工作台：{summary.Name}\n" +
                $"SHA-256：{summary.Sha256}\n{CountText(summary.Entities, summary.Outbox, summary.Conflicts, summary.Meta)}\n\n" +
                "确认后可恢复到独立工作区。重新选择完全相同的备份可继续中断的恢复，或核对已经完成的恢复。";
            return summary;
        }
        catch (TodoImportException error)
        {
            if (error.Code == "IMPORT_STATE_UNKNOWN") stateUnknown = true;
            status.Text = ErrorText(error.Code);
            return null;
        }
        catch (SyntheticTrialFileException error)
        {
            status.Text = error.Message;
            return null;
        }
        catch
        {
            status.Text = "无法安全读取所选文件。请选择不超过 16 MiB 的本机逻辑备份 JSON，文件须为有效 UTF-8。";
            return null;
        }
        finally { busy = false; UpdateControls(); }
    }

    private async Task PromptAndRestoreAsync()
    {
        if (!CanConfirm || review is not { } selected) return;
        var answer = MessageBox.Show(this,
            "即将把备份恢复到独立工作区，保留当前工作台、原备份和其他已有工作区。\n\n" +
            $"SHA-256：{selected.Preview.Sha256}\n请核对校验值，并确认您信任此备份。",
            "确认恢复到独立工作区", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) await RestoreConfirmedAsync();
        else
            status.Text = $"已取消恢复。本次未创建新的恢复工作区，当前预览仍保留。\nSHA-256：{selected.Preview.Sha256}\n" +
                CountText(selected.Preview.Entities, selected.Preview.Outbox, selected.Preview.Conflicts, selected.Preview.Meta);
    }

    // The visible action calls this method only after the native confirmation.
    internal async Task<TodoRestoreResult?> RestoreConfirmedAsync()
    {
        if (!CanConfirm || review is not { } selected) return null;
        review = null;
        busy = true;
        UpdateControls();
        status.Text = "正在核对备份校验值并恢复到独立工作区。";
        var requested = false;
        try
        {
            var expected = selected.Preview;
            await using var file = await TodoRestoreFiles.OpenAsync(selected.Path, expected.Sha256);
            requested = true;
            var result = await restoreBackup(file.Json, file.Sha256);
            if (result.Status is not ("restored" or "already-restored") || result.Sha256 != expected.Sha256
                || result.WorkspaceId != expected.Sha256[..20] || result.Entities != expected.Entities
                || result.Outbox != expected.Outbox || result.Conflicts != expected.Conflicts || result.Meta != expected.Meta)
                throw new TodoImportException("IMPORT_STATE_UNKNOWN");
            var title = result.Status == "restored" ? "已恢复到独立工作区。" : "此备份对应的工作区已经恢复，核对通过。";
            status.Text = $"{title}\n工作区编号：{result.WorkspaceId}\n" +
                $"{CountText(result.Entities, result.Outbox, result.Conflicts, result.Meta)}\n\n" +
                "可从本机数据入口选择恢复工作区。原备份包含本机内容，请妥善保管。";
            return result;
        }
        catch (TodoImportException error) when (error.Code is "BACKUP_INVALID" or "BACKUP_TARGET_CONFLICT"
            or "BACKUP_WORKSPACE_ACTIVE" or "RESTORE_WORKSPACE_INVALID" or "RESTORE_WORKSPACE_INCOMPLETE"
            or "IMPORT_DOCUMENT_CHANGED" or "IMPORT_UNAVAILABLE")
        {
            status.Text = ErrorText(error.Code);
            return null;
        }
        catch (Exception error)
        {
            LastFailure = error;
            if (requested)
            {
                stateUnknown = true;
                status.Text = "未能确认恢复结果。请保留原备份，关闭并重新打开工作台，再选择完全相同的文件核对恢复状态。";
            }
            else status.Text = "备份已变化、移走或无法验证。尚未发起恢复，请重新选择并预览。";
            return null;
        }
        finally { busy = false; UpdateControls(); }
    }

    private static bool ValidCounts(int entities, int outbox, int conflicts, int meta) =>
        entities >= 0 && outbox >= 0 && conflicts >= 0 && meta >= 0 && (long)entities + outbox + conflicts + meta <= 10000;

    private static string CountText(int entities, int outbox, int conflicts, int meta) =>
        $"业务记录：{entities}    待发记录：{outbox}    冲突：{conflicts}    元数据：{meta}";

    private static string ErrorText(string code) => code switch
    {
        "IMPORT_BUSY" => "本机数据正在处理其他操作，请稍后重新选择备份。",
        "IMPORT_READ_UNAVAILABLE" => "这次未能读取备份预览，请重新选择备份。",
        "BACKUP_INVALID" => "备份未通过格式、内容或校验值检查。请选择可信的本机逻辑备份。",
        "BACKUP_TARGET_CONFLICT" => "此备份对应的工作区已有不同内容。已有工作区保留，请核对后重新选择备份。",
        "BACKUP_WORKSPACE_ACTIVE" => "此备份对应的工作区正在使用。关闭该工作区后，可重新选择备份。",
        "RESTORE_WORKSPACE_INVALID" or "RESTORE_WORKSPACE_INCOMPLETE" => "无法核对该工作区的恢复标记。请保留工作区和原备份。",
        "IMPORT_DOCUMENT_CHANGED" or "IMPORT_UNAVAILABLE" => "当前工作台暂不能恢复。请关闭并重新打开工作台。",
        "IMPORT_STATE_UNKNOWN" => "暂不能确认预览结果。请关闭并重新打开工作台，再选择同一备份核对。",
        _ => "无法完成备份校验。请重新选择可信的本机逻辑备份。",
    };
}
