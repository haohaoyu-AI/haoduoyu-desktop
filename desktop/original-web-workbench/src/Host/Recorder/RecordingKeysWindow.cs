#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed class RecordingKeysWindow : RecordingDialog
{
    internal RecordingKeysWindow(RecordingKeys keys){
        Title="录音 API";Width=420;MaxHeight=580;SizeToContent=SizeToContent.Height;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new StackPanel{Margin=new Thickness(20)};
        Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var rows=new TextBlock{TextWrapping=TextWrapping.Wrap};
        var notice=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
        var migrate=new Button{Content="一键搬到网站",Visibility=Visibility.Collapsed};
        panel.Children.Add(rows);panel.Children.Add(notice);panel.Children.Add(migrate);
        var manage=new Button{Content="去网站管理"};panel.Children.Add(manage);
        manage.Click+=(_,_)=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://haoduoyu.xyz/?page=settings&tab=ai#ai-key-settings"){UseShellExecute=true});
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(30)};
        bool busy=false;
        async Task Refresh(bool import){
            if(busy)return;
            busy=true;migrate.IsEnabled=false;
            try{
                var local=keys.List().Keys.Count;
                migrate.Visibility=local>0?Visibility.Visible:Visibility.Collapsed;
                notice.Text=local>0?$"这台电脑有 {local} 把钥匙待搬到网站。":"";
                var list=import?await keys.Import(DialogLifetime.Token):await keys.Fetch(DialogLifetime.Token);
                rows.Text=list.Rows.Length>0?string.Join("\n",list.Rows):list.Default?"当前使用网站默认钥匙":"网站还没有添加钥匙";
                if(import){
                    notice.Text="已搬到网站，本机对应副本已删除。";
                    migrate.Visibility=keys.List().Keys.Count>0?Visibility.Visible:Visibility.Collapsed;
                }
                timer.Stop();
            }catch(Exception e){
                rows.Text="暂未连上网站，联网后自动同步";
                if(import)notice.Text=e is RecordingIssue && e.Message.Contains("变动")?e.Message:"搬迁未完成，本机钥匙已保留，请稍后重试。";
                if(!DialogLifetime.IsCancellationRequested)timer.Start();
            }finally{busy=false;migrate.IsEnabled=true;}
        }
        timer.Tick+=async (_,_)=>await Refresh(false);
        Loaded+=async (_,_)=>await Refresh(false);
        Closed+=(_,_)=>timer.Stop();
        migrate.Click+=async (_,_)=>await Refresh(true);
    }
}
#endif
