#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed class RecordingKeysWindow : Window
{
    internal RecordingKeysWindow(RecordingKeys keys){
        Title="录音 API";Width=420;MaxHeight=580;SizeToContent=SizeToContent.Height;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Background=new SolidColorBrush(Color.FromRgb(255,249,245));
        var panel=new StackPanel{Margin=new Thickness(20)};
        Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var rows=new StackPanel();panel.Children.Add(rows);
        var notice=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
        void ActionButton(Panel target,string text,Action click){
            var button=new Button{Content=text,Background=Brushes.FloralWhite,Foreground=Brushes.Sienna,
                BorderThickness=new Thickness(0),Padding=new Thickness(8,5,8,5),Margin=new Thickness(2)};
            button.Click+=(_,_)=>{try{click();Draw();}catch(RecordingIssue e){notice.Text=e.Message;}catch(Exception){notice.Text="更改未完成，请检查 Windows 凭据和本机存储。";}};
            target.Children.Add(button);
        }
        string? deleting=null;
        void Draw(){
            rows.Children.Clear();
            var list=keys.List();
            foreach(var key in list.Keys){
                var row=new WrapPanel();rows.Children.Add(row);
                row.Children.Add(new TextBlock{VerticalAlignment=VerticalAlignment.Center,Text=key.Name+" ···"+key.Suffix});
                if(list.Current==key.Id)row.Children.Add(new TextBlock{Text="   当前 ✓   ",VerticalAlignment=VerticalAlignment.Center});
                else ActionButton(row,"使用",()=>keys.Select(key.Id));
                if(deleting==key.Id){
                    ActionButton(row,"确认删除",()=>{keys.Delete(key.Id);deleting=null;});
                    ActionButton(row,"取消",()=>deleting=null);
                }else ActionButton(row,"删除",()=>deleting=key.Id);
            }
            notice.Text=list.Notice;
        }
        panel.Children.Add(new TextBlock{Text="备注名",Margin=new Thickness(0,12,0,2)});
        var name=new TextBox();panel.Children.Add(name);
        panel.Children.Add(new TextBlock{Text="Gemini API 钥匙",Margin=new Thickness(0,8,0,2)});
        var secret=new PasswordBox();panel.Children.Add(secret);
        ActionButton(panel,"添加并使用",()=>{keys.Add(name.Text,secret.Password);name.Clear();secret.Clear();});
        panel.Children.Add(notice);Draw();
    }
}
#endif
