using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Win32;

namespace Haoduoyu.OriginalUi;

internal sealed class TodoBackupWindow : Window
{
    private readonly Func<Task<TodoImportBackup>> exportBackup;
    private readonly Button save = MakeButton("另存本机逻辑备份", "BackupSave");
    private readonly Button dismiss = MakeButton("关闭", "BackupClose");
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) };
    private bool busy, stateUnknown;

    internal TodoBackupWindow(Window owner, Func<Task<TodoImportBackup>> exportBackup)
    {
        this.exportBackup = exportBackup;
        Owner = owner;
        Title = "本机数据 · 创建备份";
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var area = SystemParameters.WorkArea;
        var fit = StartupWindowBounds.Fit(area.Left, area.Top, area.Width, area.Height);
        Width = Math.Min(630, fit.Width);
        Height = Math.Min(460, fit.Height);
        MinWidth = Math.Min(340, Width);
        MinHeight = Math.Min(250, Height);

        var layout = new StackPanel { Margin = new Thickness(18) };
        layout.Children.Add(new TextBlock {
            Text = "本机逻辑备份 v1 包含本机数据库中已保存的四类内容：业务记录、待发记录、冲突和元数据。请先在工作台保存需要保留的编辑。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        layout.Children.Add(new TextBlock {
            Text = "请选择一个尚不存在的本地 JSON 文件，备份上限为 16 MiB。备份含本机数据，请妥善保管。可从本机数据入口将备份恢复到独立工作区。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14)
        });
        AutomationProperties.SetAutomationId(status, "BackupStatus");
        layout.Children.Add(save);
        layout.Children.Add(status);
        layout.Children.Add(dismiss);
        Content = new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        save.Click += async (_, _) => await ChooseAsync();
        dismiss.Click += (_, _) => Close();
        Closing += (_, args) => { if (busy) args.Cancel = true; };
    }

    internal string StatusText => status.Text;

    private static Button MakeButton(string label, string automationId)
    {
        var button = new Button {
            Content = label, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 146,
            Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, 8)
        };
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }

    private void SetBusy(bool value)
    {
        busy = value;
        save.IsEnabled = !value && !stateUnknown;
        dismiss.IsEnabled = !value;
    }

    private async Task ChooseAsync()
    {
        if (busy || stateUnknown) return;
        var picker = new SaveFileDialog {
            Title = "另存本机逻辑备份", Filter = "本机逻辑备份 (*.json)|*.json",
            InitialDirectory = SyntheticTrial.FileDialogDirectory, ClientGuid = SyntheticTrial.FileDialogClientGuid,
            DereferenceLinks = !SyntheticTrial.Enabled,
            FileName = $"Haoduoyu-local-backup-{DateTime.Now:yyyyMMdd-HHmmss}.json", DefaultExt = ".json",
            AddExtension = true, CheckPathExists = true, ValidateNames = true, OverwritePrompt = false, AddToRecent = false
        };
        if (picker.ShowDialog(this) != true)
        {
            status.Text = "已取消保存本机备份。本次未生成备份文件。";
            return;
        }

        string path;
        try { path = TodoImportFiles.ValidateNewBackupPath(picker.FileName); }
        catch (SyntheticTrialFileException error)
        {
            status.Text = error.Message;
            return;
        }
        catch
        {
            status.Text = "无法使用所选位置。请选择一个受支持的本地磁盘和尚不存在的 JSON 文件名。";
            return;
        }

        SetBusy(true);
        status.Text = "正在读取已保存的本机数据并创建备份。";
        var saving = false;
        try
        {
            var backup = await exportBackup();
            saving = true;
            await TodoImportFiles.SaveNewBackupAsync(path, backup);
            status.Text = $"已保存并校验本机逻辑备份。\n位置：{path}\nSHA-256：{backup.Sha256}\n\n请妥善保管此文件。";
        }
        catch (TodoImportException error) when (error.Code is "IMPORT_BUSY" or "IMPORT_READ_UNAVAILABLE")
        {
            status.Text = "这次未能完成读取，请稍后重新保存备份。";
        }
        catch (TodoImportException error) when (error.Code is "IMPORT_STATE_UNKNOWN" or "IMPORT_DOCUMENT_CHANGED" or "IMPORT_UNAVAILABLE")
        {
            stateUnknown = true;
            status.Text = "未取得可保存的备份。请关闭并重新打开本机工作台，再重新选择保存位置。";
        }
        catch
        {
            status.Text = saving
                ? "未能确认文件已安全保存并通过校验。请核对所选路径，重新操作时请使用一个新文件名。已有文件保留。"
                : "本机数据未通过备份校验或超出备份上限。本次没有保存文件。";
        }
        finally { SetBusy(false); }
    }
}
