using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Win32;

namespace Haoduoyu.OriginalUi;

internal sealed class TodoImportWindow : Window
{
    private readonly TodoImportBridge bridge;
    private readonly TextBox sourceOwner = new() { IsReadOnly = true, Margin = new Thickness(0, 4, 0, 12) };
    private readonly TextBox sourceNamespace = new() { IsReadOnly = true, Margin = new Thickness(0, 4, 0, 12) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 4) };
    private readonly Button choose = MakeButton("选择待办导出并预览");
    private readonly Button save = MakeButton("保存并校验本机备份");
    private readonly Button confirm = MakeButton("确认导入");
    private readonly Button dismiss = MakeButton("关闭");
    private TodoImportPreview? review;
    private string? sourcePath;
    private (string Path, string Sha256)? savedBackup;
    private bool busy, bridgeUsed, allowClose, stateUnknown;

    internal TodoImportWindow(Window owner, TodoImportBridge bridge)
    {
        this.bridge = bridge;
        Owner = owner;
        Title = "本机数据 · 导入待办";
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var area = SystemParameters.WorkArea;
        var fit = StartupWindowBounds.Fit(area.Left, area.Top, area.Width, area.Height);
        Width = Math.Min(650, fit.Width);
        Height = Math.Min(590, fit.Height);
        MinWidth = Math.Min(340, Width);
        MinHeight = Math.Min(260, Height);

        var layout = new StackPanel { Margin = new Thickness(18) };
        layout.Children.Add(new TextBlock {
            Text = "仅支持待办专用 JSON 导出（haoduoyu-business-todos-v1）。选中文件后自动显示来源，请从可信来源核对所属人和命名空间。全量网站备份应使用单独的只读检查。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14)
        });
        AddInput(layout, "源数据所属人 UUID（小写）", sourceOwner);
        AddInput(layout, "源数据命名空间（由导出方提供）", sourceNamespace);
        layout.Children.Add(choose);
        layout.Children.Add(save);
        layout.Children.Add(confirm);
        layout.Children.Add(status);
        layout.Children.Add(dismiss);
        Content = new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        choose.Click += async (_, _) => await ChooseAsync();
        save.Click += async (_, _) => await SaveAsync();
        confirm.Click += async (_, _) => await PromptAndApplyAsync();
        dismiss.Click += (_, _) => Close();
        Closing += OnClosing;
        SetBusy(false);
    }

    private static Button MakeButton(string label) => new() {
        Content = label, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 132,
        Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, 8)
    };

    private static void AddInput(Panel panel, string label, TextBox box)
    {
        panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        AutomationProperties.SetName(box, label);
        panel.Children.Add(box);
    }

    private bool CanSave => !busy && !stateUnknown && review is { NewCount: > 0, ConflictCount: 0 } && sourcePath is not null;
    internal bool CanConfirm => CanSave && savedBackup is not null;

    private void SetBusy(bool value)
    {
        busy = value;
        sourceOwner.IsEnabled = sourceNamespace.IsEnabled = choose.IsEnabled = !busy && !stateUnknown;
        save.IsEnabled = CanSave;
        confirm.IsEnabled = CanConfirm;
        dismiss.IsEnabled = !busy;
    }

    private void ClearReview()
    {
        review = null;
        sourcePath = null;
        savedBackup = null;
    }

    private async Task ChooseAsync()
    {
        if (busy || stateUnknown) return;
        var picker = new OpenFileDialog {
            Title = "选择本地待办导出", Filter = "待办 JSON 导出 (*.json)|*.json",
            InitialDirectory = SyntheticTrial.FileDialogDirectory, ClientGuid = SyntheticTrial.FileDialogClientGuid,
            DereferenceLinks = !SyntheticTrial.Enabled,
            CheckFileExists = true, CheckPathExists = true, ValidateNames = true, Multiselect = false, AddToRecent = false
        };
        if (picker.ShowDialog(this) == true)
            await PreviewFileAsync(picker.FileName);
    }

    internal async Task<TodoImportPreview?> PreviewFileAsync(string path)
    {
        if (busy || stateUnknown) return null;
        ClearReview();
        sourceOwner.Clear();
        sourceNamespace.Clear();
        SetBusy(true);
        status.Text = "正在只读校验来源并比较现有待办。";
        try
        {
            var source = await TodoImportFiles.ReadSourceAsync(path);
            bridgeUsed = true;
            var result = await bridge.PreviewAsync(source.Json, source.OwnerId, source.Namespace);
            if (result.SourceOwnerId != source.OwnerId || result.SourceNamespace != source.Namespace
                || string.IsNullOrEmpty(result.PreviewId) || result.PreviewId.Length > 80
                || result.NewCount < 0 || result.DuplicateCount < 0 || result.ConflictCount < 0
                || (long)result.NewCount + result.DuplicateCount + result.ConflictCount > 500)
                throw new TodoImportException("IMPORT_CONTROLLER_ERROR");
            review = result;
            sourcePath = path;
            sourceOwner.Text = source.OwnerId;
            sourceNamespace.Text = source.Namespace;
            var next = result.ConflictCount > 0 ? "有冲突。请核对导出和本机记录，本批不能导入。"
                : result.NewCount == 0 ? "没有需要导入的新记录。"
                : "请先保存并校验独立的本机备份，再确认导入。";
            status.Text = $"仅预览，本次尚未导入待办。\n来源：{source.Namespace}\n所属人：{source.OwnerId}\n新增：{result.NewCount}    完全重复：{result.DuplicateCount}    冲突：{result.ConflictCount}\n\n{next}";
            return result;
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
            status.Text = "无法安全读取或校验所选文件。请确认文件含规范的来源命名空间和所属人 UUID，是小于等于 1 MiB 的 UTF-8 待办专用 JSON，且位于本机受支持的磁盘。";
            return null;
        }
        finally { SetBusy(false); }
    }

    private async Task SaveAsync()
    {
        if (!CanSave) return;
        var picker = new SaveFileDialog {
            Title = "将导入前备份保存到独立的本地位置", Filter = "本机 JSON 备份 (*.json)|*.json",
            InitialDirectory = SyntheticTrial.FileDialogDirectory, ClientGuid = SyntheticTrial.FileDialogClientGuid,
            DereferenceLinks = !SyntheticTrial.Enabled,
            FileName = $"Haoduoyu-import-backup-{DateTime.Now:yyyyMMdd-HHmmss}.json", DefaultExt = ".json",
            AddExtension = true, CheckPathExists = true, ValidateNames = true, OverwritePrompt = false, AddToRecent = false
        };
        if (picker.ShowDialog(this) == true)
        {
            await SaveBackupToAsync(picker.FileName);
            return;
        }
        status.Text = savedBackup is { } previous
            ? $"已取消保存导入前备份。本次未导入待办。\n此前已校验的备份仍可使用：{previous.Path}\nSHA-256：{previous.Sha256}"
            : "已取消保存导入前备份。本次未导入待办。当前预览仍保留，请先保存并校验备份。";
    }

    internal async Task<string?> SaveBackupToAsync(string path)
    {
        if (!CanSave || review is not { } current || sourcePath is not { } input) return null;
        savedBackup = null;
        SetBusy(true);
        status.Text = "正在生成导入前备份并校验保存的文件。";
        try
        {
            var backup = await bridge.CreateBackupAsync(current.PreviewId);
            await TodoImportFiles.SaveNewBackupAsync(path, input, backup);
            savedBackup = (path, backup.Sha256);
            status.Text = $"已校验备份：{path}\nSHA-256：{backup.Sha256}\n待办尚未导入。核对后可确认导入 {current.NewCount} 条新记录。\n备份包含本机内容，请妥善保管。";
            return backup.Sha256;
        }
        catch (TodoImportException error)
        {
            if (error.Code == "IMPORT_STATE_UNKNOWN") stateUnknown = true;
            if (error.Code is "IMPORT_STALE" or "IMPORT_BACKUP_STALE" or "IMPORT_REVIEW_REQUIRED") ClearReview();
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
            status.Text = "备份未通过安全保存和校验。请另选尚不存在的本地 JSON 文件。已有文件保留，导入尚未提交。";
            return null;
        }
        finally { SetBusy(false); }
    }

    private async Task PromptAndApplyAsync()
    {
        if (!CanConfirm || review is not { } current) return;
        var answer = MessageBox.Show(this,
            $"将从 {current.SourceNamespace}（所属人 {current.SourceOwnerId}）导入 {current.NewCount} 条新待办，跳过 {current.DuplicateCount} 条完全重复记录。\n\n请确认来源可信、备份已保存，并同意写入当前本机工作台。",
            "确认写入本机待办", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) await ApplyConfirmedAsync();
        else if (savedBackup is { } backup)
            status.Text = $"已取消导入。本次未写入待办，预览和已校验的备份仍保留。\n备份：{backup.Path}\nSHA-256：{backup.Sha256}";
    }

    // Normal UI reaches this method after the native confirmation prompt.
    internal async Task<TodoImportResult?> ApplyConfirmedAsync()
    {
        if (!CanConfirm || review is not { } current || savedBackup is not { } backup) return null;
        SetBusy(true);
        status.Text = "正在再次核验备份并提交本批待办，请等待结果。";
        var dispatched = false;
        try
        {
            await using var verified = await TodoImportFiles.OpenVerifiedBackupAsync(backup.Path, backup.Sha256);
            dispatched = true;
            var result = await bridge.CommitAsync(current.PreviewId, backup.Sha256);
            if (result.Inserted != current.NewCount || result.ExactDuplicates != current.DuplicateCount
                || !Guid.TryParseExact(result.ReceiptId, "D", out _)) throw new TodoImportException("IMPORT_CONTROLLER_ERROR");
            ClearReview();
            status.Text = $"已提交：新增 {result.Inserted} 条，跳过 {result.ExactDuplicates} 条完全重复记录。\n收据：{result.ReceiptId}\n\n请妥善保管含本机内容的备份。关闭并重新打开本机工作台后，可查看新待办。";
            return result;
        }
        catch (TodoImportException error) when (error.Code == "IMPORT_BUSY")
        {
            status.Text = ErrorText(error.Code);
            return null;
        }
        catch (TodoImportException error) when (error.Code is "IMPORT_STALE" or "IMPORT_BACKUP_STALE"
            or "IMPORT_CONFLICT" or "IMPORT_REVIEW_REQUIRED" or "IMPORT_BACKUP_REQUIRED" or "IMPORT_DOCUMENT_CHANGED")
        {
            ClearReview();
            status.Text = ErrorText(error.Code);
            return null;
        }
        catch
        {
            if (dispatched)
            {
                stateUnknown = true;
                ClearReview();
                status.Text = "未收到可确认的导入结果。请保留备份，关闭并重新打开工作台核对待办和收据。请勿直接重试。";
            }
            else
            {
                savedBackup = null;
                status.Text = "保存的备份已变化、移走或无法验证。导入尚未提交，请另存并校验新的备份。";
            }
            return null;
        }
        finally { SetBusy(false); }
    }

    private async void OnClosing(object? sender, CancelEventArgs args)
    {
        if (busy) { args.Cancel = true; return; }
        if (allowClose || stateUnknown || !bridgeUsed) return;
        args.Cancel = true;
        SetBusy(true);
        await Task.Yield();
        try { await bridge.CancelAsync(); }
        catch { /* Discarding a review cannot authorize a database write. */ }
        finally
        {
            allowClose = true;
            SetBusy(false);
            Close();
        }
    }

    private static string ErrorText(string code) => code switch
    {
        "IMPORT_BUSY" => "本机数据正在处理其他操作，请稍后重试。",
        "IMPORT_READ_UNAVAILABLE" => "这次未能完成读取，请重试。",
        "IMPORT_STATE_UNKNOWN" => "操作状态暂不可确认。请关闭并重新打开工作台核对后再操作。",
        "IMPORT_STALE" or "IMPORT_BACKUP_STALE" => "本机资料在预览或备份后已变化。请重新预览并保存备份。",
        "IMPORT_CONFLICT" => "本批存在冲突，现有本机记录保留。请核对来源与本机记录。",
        "IMPORT_REVIEW_REQUIRED" or "IMPORT_BACKUP_REQUIRED" => "预览或备份已失效。请重新预览并保存备份。",
        "IMPORT_DOCUMENT_CHANGED" or "IMPORT_UNAVAILABLE" => "当前工作台暂不能导入。请关闭并重新打开本机工作台。",
        "IMPORT_BATCH_LIMIT" => "单批最多 500 条待办。请使用较小的待办导出重新预览。",
        "SOURCE_BINDING_MISMATCH" or "IMPORT_SOURCE_BINDING_MISMATCH" => "所选文件的来源或所属人校验不一致。请重新选择可信的待办导出。",
        _ => "操作未通过校验。请核对待办导出格式、来源、所属人和当前本机资料。",
    };
}
