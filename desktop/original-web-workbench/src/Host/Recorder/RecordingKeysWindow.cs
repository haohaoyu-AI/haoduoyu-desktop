#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed class RecordingKeysWindow : RecordingDialog
{
    internal RecordingKeysWindow(RecordingKeys keys){
        Title="录音 API";Width=420;MaxHeight=580;SizeToContent=SizeToContent.Height;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;

        var panel=new StackPanel{Margin=new Thickness(20)};
        Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        panel.Children.Add(new TextBlock{Text="录音 API",FontSize=22,FontWeight=FontWeights.SemiBold});
        panel.Children.Add(new TextBlock{Text="可以存好几把钥匙，一把额度用完会自动换下一把。钥匙只存在这台电脑上。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)});
        var rows=new StackPanel();
        var notice=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
        panel.Children.Add(notice);panel.Children.Add(rows);
        void ActionButton(Panel target,string text,Action click){
            var button=new Button{Content=text,
                BorderThickness=new Thickness(0),Padding=new Thickness(8,5,8,5),Margin=new Thickness(2)};
            button.Click+=(_,_)=>{try{click();Draw();}catch(RecordingIssue e){notice.Text=e.Message;}catch(Exception){notice.Text="更改未完成，请检查 Windows 凭据和本机存储。";}};
            target.Children.Add(button);
        }
        string? deleting=null,renaming=null;
        void Draw(){
            rows.Children.Clear();
            RecordingKeyList list;
            try{list=keys.List();}
            catch(RecordingIssue issue){notice.Text=issue.Message;return;}
            catch(Exception){notice.Text="读不到这台电脑上的钥匙，原记录已保留。";return;}
            foreach(var key in list.Keys){
                var row=new WrapPanel();rows.Children.Add(row);
                row.Children.Add(new TextBlock{VerticalAlignment=VerticalAlignment.Center,Text=key.Name+" · 尾号 "+key.Suffix+" · "+keys.Status(key)});
                if(list.Current==key.Id)row.Children.Add(new TextBlock{Text="   当前 ✓   ",VerticalAlignment=VerticalAlignment.Center});
                else ActionButton(row,"使用",()=>keys.Select(key.Id));
                if(renaming==key.Id){
                    var text=new TextBox{Text=key.Name,MaxLength=30,MinWidth=80};row.Children.Add(text);
                    ActionButton(row,"保存备注",()=>{keys.Rename(key.Id,text.Text);renaming=null;});
                }else ActionButton(row,"改名",()=>renaming=key.Id);
                if(deleting==key.Id){
                    row.Children.Clear();
                    row.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Text="删掉「"+key.Name+"」？"+(list.Keys.Count==1?"删掉后就没有钥匙了，录音只能先存在电脑上。":"")});
                    ActionButton(row,"确认删除",()=>{keys.Delete(key.Id);deleting=null;});
                    ActionButton(row,"取消",()=>deleting=null);
                }else ActionButton(row,"删除",()=>deleting=key.Id);
            }
            notice.Text=list.Notice;
        }
        panel.Children.Add(new TextBlock{Text="备注名",Margin=new Thickness(0,12,0,2)});
        var name=new TextBox{MaxLength=30};panel.Children.Add(name);
        panel.Children.Add(new TextBlock{Text="Gemini 钥匙",Margin=new Thickness(0,8,0,2)});
        var secret=new PasswordBox();panel.Children.Add(secret);
        var add=new Button{Content="添加并使用",IsEnabled=false};panel.Children.Add(add);
        secret.PasswordChanged+=(_,_)=>add.IsEnabled=!string.IsNullOrWhiteSpace(secret.Password);
        add.Click+=async (_,_)=>{
            add.IsEnabled=false;secret.IsEnabled=false;add.Content="检查中…";
            try{await keys.AddChecked(name.Text,secret.Password,DialogLifetime.Token);secret.Clear();name.Clear();Draw();}
            catch(OperationCanceledException) when(DialogLifetime.IsCancellationRequested){}
            catch(RecordingIssue e){notice.Text=e.Message;}
            catch(Exception){notice.Text="钥匙没能保存，请再试一次。";}
            finally{secret.IsEnabled=true;add.Content="添加并使用";add.IsEnabled=secret.Password.Length>0;}
        };
        void Alert(string message)=>Dispatcher.InvokeAsync(Draw);
        keys.Alert+=Alert;Closed+=(_,_)=>keys.Alert-=Alert;
        Draw();
    }
}
#endif
