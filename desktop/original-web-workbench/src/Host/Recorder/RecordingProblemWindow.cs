#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Haoduoyu.OriginalUi.Recorder;

/// <summary>录音没开始时弹出：写全原因和下一步，一键打开对应的 Windows 设置页；错误码留着排查。</summary>
internal sealed class RecordingProblemWindow : RecordingDialog
{
    internal RecordingProblemWindow(RecordingStartProblem problem)
    {
        Title="录音没开始";Width=420;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;
        var panel=new StackPanel{Margin=new Thickness(24)};
        Content=panel;
        panel.Children.Add(new TextBlock{Text=problem.Short,FontSize=19,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(new TextBlock{Text=problem.Detail,FontSize=14,TextWrapping=TextWrapping.Wrap,LineHeight=22,Margin=new Thickness(0,10,0,0)});
        panel.Children.Add(new TextBlock{Text="错误码 "+problem.Code,FontSize=12,Opacity=.65,Margin=new Thickness(0,10,0,14)});
        if(problem.Settings is {} page){
            var open=new Button{Content=problem.SettingsLabel??"打开设置",Height=36,FontWeight=FontWeights.SemiBold,IsDefault=true,Margin=new Thickness(0,3,0,3)};
            open.Click+=(_,_)=>{
                try{Process.Start(new ProcessStartInfo(page){UseShellExecute=true});}
                catch(Exception ex) when(ex is Win32Exception or InvalidOperationException){/* 设置页打不开时，说明里写着去哪里找。 */}
                Close();
            };
            panel.Children.Add(open);
        }
        var done=new Button{Content="知道了",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,3,0,3)};
        done.Click+=(_,_)=>Close();
        panel.Children.Add(done);
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape)Close();};
    }
}
#endif
