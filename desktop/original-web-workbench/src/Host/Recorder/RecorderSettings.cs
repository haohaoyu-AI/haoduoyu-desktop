#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed class RecorderSettings : RecordingDialog
{
    internal bool Retry,Changed,StartRequested;
    internal RecorderSettings(string store,string status,Action ready,RecordingKeys keys)
    {
        Title="录音设置";Width=440;SizeToContent=SizeToContent.Height;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var accent=(Brush)Resources["RecorderAccent"];
        var panel=new StackPanel{Margin=new Thickness(24)};
        Content=panel;
        TextBlock Label(Panel parent,string value,int size=14){
            var label=new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,FontSize=size,Margin=new Thickness(0,8,0,3)};
            parent.Children.Add(label);return label;
        }
        var notice=new TextBlock{Foreground=accent,TextWrapping=TextWrapping.Wrap};
        Button Command(Panel parent,string title,Action action,bool primary=false){
            var button=new Button{Content=title,
                HorizontalAlignment=primary?HorizontalAlignment.Stretch:HorizontalAlignment.Left,Margin=new Thickness(0,3,0,3)};
            if(primary){button.Height=36;button.FontWeight=FontWeights.SemiBold;}
            button.Click+=(_,_)=>{try{notice.Text="";action();}catch(RecordingIssue e){notice.Text=e.Message;}catch(Exception){notice.Text="保存失败，请检查文件夹权限或 Windows 凭据后重试。";}};
            parent.Children.Add(button);return button;
        }
        string? folder=RecordingFolder.Find(store);

        Button start=null!;
        var first=Label(panel,"",19);
        var location=Label(panel,"");
        Command(panel,folder==null?"选择文件夹":"更换文件夹",()=>{
            var picker=new OpenFolderDialog{Title="选择 Google 云端硬盘的同步文件夹"};
            if(picker.ShowDialog(this)!=true)return;
            RecordingFolder.Select(store,picker.FolderName);folder=RecordingFolder.Find(store);
            RecordingQueue.CredentialsChanged(store,"Drive");Changed=true;Draw();ready();
        });
        Label(panel,"② 由网站转写和整理",19);
        Command(panel,"录音 API",()=>new RecordingKeysWindow(keys){Owner=this}.ShowDialog());
        start=Command(panel,"开始录音",()=>{StartRequested=true;Close();},true);
        panel.Children.Add(notice);
        var details=new StackPanel();
        panel.Children.Add(new Expander{Header=new TextBlock{Text="更多",Foreground=Foreground},Foreground=Foreground,Content=details,Margin=new Thickness(0,12,0,0)});
        try{var usage=RecordingUsage.ReadUsage(store);
            Label(details,$"本月本机 Gemini 历史用量约 {usage.Minutes:F1} 分钟 · 约 {usage.Dollars:F3} 美元");}
        catch(System.Text.Json.JsonException){Label(details,"本月用量暂时读不出来，原记录已保留。");}
        var rows=new RecordingLibrary(store).List();
        Label(details,$"待处理 {rows.Count(r=>!r.Archived)} 条 · {status}");
        Command(details,"打开本机录音",()=>Process.Start(new ProcessStartInfo(store){UseShellExecute=true}));
        Command(details,"重试待处理录音",()=>{
            if(rows.Any(r=>r.Status.Contains("计费")) && MessageBox.Show(this,"再次提交可能重复计费，继续？","重试录音",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            Retry=true;Close();
        });
        Command(details,"仅录到本机",()=>{StartRequested=true;Close();});
        Draw();
        void Draw(){
            first.Text="① 录音保存到哪"+(folder==null?"":"  ✓");
            location.Text=folder??"没找到 Google 云端硬盘。点击「选择文件夹」，选电脑上的「我的云端硬盘」。没安装的话，也可以选其他文件夹。";
            start.Visibility=folder!=null?Visibility.Visible:Visibility.Collapsed;
        }
    }

}
#endif
