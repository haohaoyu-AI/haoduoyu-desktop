#if DESKTOP_PRODUCTION
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private async void ShowWebsiteSettings()
    {
        string version="未读取";
        if(websiteReady && IsWebsite(Core.Source)) {
            try { version=await Core.ExecuteScriptAsync("document.querySelector('meta[name=haoduoyu-shell-version]')?.content"); }
            catch(Exception) { version="页面暂不可用"; }
        }
        var panel = new StackPanel { Margin = new Thickness(22), MaxWidth = 480 };
        panel.Children.Add(new TextBlock { Text = "安装包 " + WorkbenchCaption.VersionLabel });
        panel.Children.Add(new TextBlock { Text = "当前网站版本 " + version.Trim('"'), TextWrapping = TextWrapping.Wrap });
        void Choice(string label, string setting, bool enabled) {
            var option = new CheckBox { Content = label, IsChecked = enabled, Margin = new Thickness(0,8,0,2) };
            option.Click += (_, _) => SystemSetting("haoduoyu:system:" + setting + ":" + (option.IsChecked == true));
            panel.Children.Add(option);
        }
        Choice("登录 Windows 时启动主窗口", "startup", AutoStarts());
        Choice("北京时间 09:00 后提醒今日工作和待办", "alerts", preferences.Alerts);
        Choice("关闭主窗口时保留托盘", "resident", preferences.Resident);
        Choice("登录 Windows 时只显示挂件", "widgetStartup", preferences.WidgetStartup);
        Choice("关闭主窗口时保留挂件", "keepWidget", preferences.KeepWidget);
        panel.Children.Add(new TextBlock { Margin = new Thickness(0,12,0,4), TextWrapping = TextWrapping.Wrap,
            Text = "旧记录按原日期保存在本机。挂件跨天碎碎念会自动补记；结果未确认的写入保留原文与队列。" });
        if (legacyWarning != null) panel.Children.Add(new TextBlock {Text = legacyWarning, TextWrapping = TextWrapping.Wrap});
        var backup = new Button {Content = "查看 3.5 / 3.6 本机旧记录", IsEnabled = legacyWarning == null};
        backup.Click += (_, _) => ShowLegacyReview();
        panel.Children.Add(backup);
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        panel.Children.Add(new TextBlock {Text="录音快捷键 · Ctrl+Alt 加以下按键"});
        var keys=new ComboBox {ItemsSource=new[]{System.Windows.Input.Key.R,System.Windows.Input.Key.M,System.Windows.Input.Key.F9},SelectedItem=recordKey};
        keys.SelectionChanged+=(_,_)=>{
            if(keys.SelectedItem is System.Windows.Input.Key key && key!=recordKey && !SetRecordKey(key)){
                keys.SelectedItem=recordKey;MessageBox.Show(this,"快捷键不可用，请换一个。");
            }
        };
        panel.Children.Add(keys);
        var api=new Button{Content="录音 API"};
        var keyError=new TextBlock{TextWrapping=TextWrapping.Wrap};
        api.Click+=(_,_)=>{
            try{if(widgetRecorder!=null){new Recorder.RecordingKeysWindow(widgetRecorder.Keys){Owner=Window.GetWindow(api)}.ShowDialog();widgetRecorder.Resume();}keyError.Text="";}
            catch(Exception ex){keyError.Text=ex is Recorder.RecordingIssue?ex.Message:"钥匙设置暂时读不出来，原文件已保留。";}
        };
        panel.Children.Add(keyError);
        panel.Children.Add(api);
        if(widgetFailures.Count>0 && Directory.Exists(WidgetDraftsFolder)){
            var drafts=new Button{Content="查看未同步原文"};
            drafts.Click+=(_,_)=>{Haoduoyu.OriginalUi.Policy.FileSystemTrust.RejectLinksInExistingPath(WidgetDraftsFolder);Process.Start(new ProcessStartInfo(WidgetDraftsFolder){UseShellExecute=true});};
            panel.Children.Add(drafts);
        }
#endif
        var folder = new Button {Content="打开迁移前的本机备份", IsEnabled = legacyWarning == null};
        folder.Click += (_, _) => Process.Start(new ProcessStartInfo(LegacyFolder) { UseShellExecute = true });
        panel.Children.Add(folder);
        var closeDrafts = new Button {Content="打开关窗草稿"};
        closeDrafts.Click += (_, _) => {
            Haoduoyu.OriginalUi.Policy.FileSystemTrust.RejectLinksInExistingPath(DraftFolder);
            Directory.CreateDirectory(DraftFolder);
            Process.Start(new ProcessStartInfo(DraftFolder) {UseShellExecute=true});
        };
        panel.Children.Add(closeDrafts);
        var dialog = new Window { Owner = this, Content = panel, Title = "桌面设置", SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        dialog.ShowDialog();
    }
}
#endif
