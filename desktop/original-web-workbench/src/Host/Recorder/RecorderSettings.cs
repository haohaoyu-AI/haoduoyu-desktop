#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed class RecorderSettings : Window
{
    internal bool Retry,Changed,StartRequested;
    internal RecorderSettings(string store,string status,Action ready)
    {
        Title="录音设置";Width=440;SizeToContent=SizeToContent.Height;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var cream=Brush("#FFF9F5");var ink=Brush("#382F2B");var accent=Brush("#994C36");
        Background=cream;Foreground=ink;
        var panel=new StackPanel{Margin=new Thickness(24)};
        Content=panel;
        TextBlock Label(Panel parent,string value,int size=14){
            var label=new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,FontSize=size,Margin=new Thickness(0,8,0,3)};
            parent.Children.Add(label);return label;
        }
        var notice=new TextBlock{Foreground=accent,TextWrapping=TextWrapping.Wrap};
        Button Command(Panel parent,string title,Action action,bool primary=false){
            var button=new Button{Content=title,Foreground=primary?Brushes.White:accent,
                Background=primary?accent:cream,BorderThickness=new Thickness(0),Padding=new Thickness(10,6,10,6),
                HorizontalAlignment=primary?HorizontalAlignment.Stretch:HorizontalAlignment.Left,Margin=new Thickness(0,3,0,3)};
            var border=new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty,new CornerRadius(8));
            border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
            var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
            border.AppendChild(presenter);button.Template=new ControlTemplate(typeof(Button)){VisualTree=border};
            button.Click+=(_,_)=>{try{notice.Text="";action();}catch(Exception){notice.Text="保存失败，请检查文件夹权限或 Windows 凭据后重试。";}};
            parent.Children.Add(button);return button;
        }
        string? folder=RecordingFolder.Find(store);
        var keys=new RecordingKeys(store);
        bool hasKey=keys.List().Current.Length>0,editing=!hasKey;
        TextBlock second=null!; StackPanel editor=null!; Button replace=null!,start=null!;
        var first=Label(panel,"",19);
        var location=Label(panel,"");
        Command(panel,folder==null?"选择文件夹":"更换文件夹",()=>{
            var picker=new OpenFolderDialog{Title="选择 Google Drive 同步文件夹"};
            if(picker.ShowDialog(this)!=true)return;
            RecordingFolder.Select(store,picker.FolderName);folder=RecordingFolder.Find(store);
            RecordingQueue.CredentialsChanged(store,"Drive");Changed=true;Draw();if(hasKey)ready();
        });
        second=Label(panel,"",19);
        editor=new StackPanel();panel.Children.Add(editor);
        Label(editor,"粘贴 Google AI Studio 的 Gemini API 密钥，用于转写和整理录音。");
        var key=new PasswordBox{Padding=new Thickness(8)};editor.Children.Add(key);
        Command(editor,"保存密钥",()=>{
            if(string.IsNullOrWhiteSpace(key.Password)){notice.Text="请先粘贴 Gemini 密钥。";return;}
            keys.Add("",key.Password);key.Clear();
            RecordingQueue.CredentialsChanged(store,"Gemini");hasKey=true;editing=false;Changed=true;Draw();if(folder!=null)ready();
        });
        replace=Command(panel,"更换",()=>{new RecordingKeysWindow(keys){Owner=this}.ShowDialog();hasKey=keys.List().Current.Length>0;editing=!hasKey;Draw();if(hasKey)ready();});
        start=Command(panel,"开始录音",()=>{StartRequested=true;Close();},true);
        panel.Children.Add(notice);
        var details=new StackPanel();
        panel.Children.Add(new Expander{Header="更多",Content=details,Margin=new Thickness(0,12,0,0)});
        var usage=RecordingGemini.ReadUsage(store);
        Label(details,$"本月估算  {usage.Requests} 次 · {usage.Minutes:F1} 分钟 · US${usage.Dollars:F3}");
        var rows=new RecordingLibrary(store).List();
        Label(details,$"待处理 {rows.Count(r=>!r.Archived)} 条 · {status}");
        Command(details,"打开本机录音",()=>Process.Start(new ProcessStartInfo(store){UseShellExecute=true}));
        Command(details,"重试待处理录音",()=>{
            if(rows.Any(r=>r.Status.Contains("结果未知")) && MessageBox.Show(this,"再次提交可能重复计费，继续？","重试录音",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            Retry=true;Close();
        });
        Command(details,"仅录到本机",()=>{StartRequested=true;Close();});
        Draw();
        void Draw(){
            first.Text="① 录音保存到哪"+(folder==null?"":"  ✓");
            location.Text=folder??"选择 Google Drive 桌面版的同步文件夹。";
            second.Text="② Gemini 钥匙"+(hasKey?(Changed?"   已保存 ✓":"   已就绪 ✓"):"");
            editor.Visibility=editing?Visibility.Visible:Visibility.Collapsed;
            replace.Visibility=editing?Visibility.Collapsed:Visibility.Visible;
            start.Visibility=hasKey && folder!=null && !editing?Visibility.Visible:Visibility.Collapsed;
        }
    }
    private static SolidColorBrush Brush(string hex)=>new((Color)ColorConverter.ConvertFromString(hex));
}
#endif
