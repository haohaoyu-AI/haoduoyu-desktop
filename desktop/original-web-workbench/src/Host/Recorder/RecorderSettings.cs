#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed class RecorderSettings : Window
{
    internal bool Retry,Changed,StartRequested;
    internal RecorderSettings(string store,string status,bool onboarding=false)
    {
        Title="录音设置";SizeToContent=SizeToContent.Height;Width=420;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ResizeMode=ResizeMode.NoResize;
        var panel=new StackPanel{Margin=new Thickness(20)};Content=panel;
        var usage=RecordingGemini.ReadUsage(store);
        void Label(string text)=>panel.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,5)});
        Label($"本月估算  {usage.Requests} 次请求 · {usage.Minutes:F1} 分钟 · US${usage.Dollars:F3}");
        Label(status);Label("首次使用先连接 Drive，再填写 Gemini 密钥。设置好后，新旧待处理录音会自动整理。每条最多 60 分钟。");Label("原音上传到已授权 Google 账号的「好多鱼录音」，并发送给 Gemini 转写和整理。");
        var notice=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,0)};
        var token=new CancellationTokenSource();
        Closed+=(_,_)=>token.Cancel();
        void Add(string title,Func<Task> action)
        {
            var btn=new Button{Content=title,Margin=new Thickness(0,3,0,3),Padding=new Thickness(6)};
            btn.Click+=async (_,_)=>{
                panel.IsEnabled=false;
                try{await action();}
                catch(RecordingIssue ex){notice.Text=ex.Message;}
                catch(Exception){notice.Text="操作未完成，请检查设置或网络";}
                finally{panel.IsEnabled=true;}
            };
            panel.Children.Add(btn);
        }
        Add(RecorderOAuth.Grant()==null?"选择桌面 OAuth JSON 并连接 Drive":"重新连接 Drive",async ()=>{
            var file=new OpenFileDialog{Filter="Google 桌面客户端 (*.json)|*.json"};
            if(file.ShowDialog(this)!=true)return;
            await RecorderOAuth.Connect(file.FileName,token.Token);RecordingQueue.CredentialsChanged(store,"Drive");Changed=true;notice.Text="已连接 Drive";
        });
        Add("断开 Drive",async ()=>{await RecorderOAuth.Disconnect(token.Token);notice.Text="Drive 授权已移除";});
        Label("在 Google AI Studio 创建 Gemini API 密钥，粘贴后点保存。");
        Label(RecorderSecrets.Read("Gemini").Length==0?"Gemini API 密钥":"Gemini API 密钥已保存，可输入新钥匙替换");
        var key=new PasswordBox();panel.Children.Add(key);
        Add("保存 Gemini 密钥",()=>{
            if(string.IsNullOrWhiteSpace(key.Password))return Task.CompletedTask;
            RecorderSecrets.Write("Gemini",key.Password.Trim());key.Clear();RecordingQueue.CredentialsChanged(store,"Gemini");Changed=true;notice.Text="已保存到 Windows 凭据管理器";return Task.CompletedTask;
        });
        var latest=Directory.EnumerateDirectories(store).Select(dir=>Path.Combine(dir,"job.json"))
            .Where(File.Exists).Select(path=>{
                try {return JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(path));}
                catch(Exception){return null;}
            }).Where(item=>item!=null).OrderByDescending(item=>item!.Started).ToList();
        if(latest.FirstOrDefault(item=>!string.IsNullOrEmpty(item!.RootId)) is {} saved &&
            System.Text.RegularExpressions.Regex.IsMatch(saved.RootId,@"^[A-Za-z0-9_-]+$"))
            Add("打开好多鱼录音云盘",()=>{
                Process.Start(new ProcessStartInfo("https://drive.google.com/drive/folders/"+saved.RootId){UseShellExecute=true});
                return Task.CompletedTask;
            });
        if(latest.FirstOrDefault(item=>item!.Phase!="done") is {} pending)
            Label($"待处理 {latest.Count(item=>item!.Phase!="done")} 条 · {pending.Status}");
        Add("打开本机录音",()=>{Process.Start(new ProcessStartInfo(store){UseShellExecute=true});return Task.CompletedTask;});
        if(latest.Any(item=>item is {Paused:true,Blocked:false,Phase:"audio"} && item.Status.Contains("结果未知")))
            Label("有 AI 请求未收到回执。手动重试这些录音可能再次产生费用。");
        Add("手动重试待处理录音",()=>{Retry=true;Close();return Task.CompletedTask;});
        if(onboarding){
            Add("设置完成，开始录音",()=>{
                if(RecorderOAuth.Grant()==null || RecorderSecrets.Read("Gemini").Length==0){notice.Text="请先连接 Drive 并保存 Gemini 密钥。";return Task.CompletedTask;}
                StartRequested=true;Close();return Task.CompletedTask;
            });
            Add("仅录到本机，稍后再整理",()=>{StartRequested=true;Close();return Task.CompletedTask;});
        }
        panel.Children.Add(notice);
    }
}
#endif
