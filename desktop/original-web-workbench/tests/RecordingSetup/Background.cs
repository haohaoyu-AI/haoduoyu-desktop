using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Recorder;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Windows.UI.Notifications;

/// <summary>
/// 3.11.4：暂停和继续写同一段录音，刷新页面不打断录音，换了账号才停；快捷键在后台录，归类在挂件里或点通知选；
/// 鼠标侧键、Alt+← 和 Esc 只返回一次；设置按网站留的位置摆放，快捷键被占用时在设置里说。用合成麦克风。
/// </summary>
internal static class Background
{
    private const BindingFlags Members=BindingFlags.NonPublic|BindingFlags.Instance;
    [DllImport("user32.dll",SetLastError=true)] private static extern bool RegisterHotKey(IntPtr window,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window,int id);

    private static object? Field(OriginalUiWindow owner,string name)=>typeof(OriginalUiWindow).GetField(name,Members)!.GetValue(owner);
    private static void Call(OriginalUiWindow owner,string name,params object?[] args)=>typeof(OriginalUiWindow).GetMethod(name,Members)!.Invoke(owner,args);
    private static CoreWebView2? Reader(OriginalUiWindow owner)=>(Field(owner,"recordingPage") as WebView2)?.CoreWebView2;
    private static async Task Until(CoreWebView2 core,string js,string what,int seconds=20)
    {
        for(int i=0;i<seconds*10;i++){
            try{if(await core.ExecuteScriptAsync("Boolean("+js+")")=="true")return;}
            catch(InvalidOperationException){/* 正在换页。 */}
            await Task.Delay(100);
        }
        throw new IOException(what);
    }

    internal static async Task Check(OriginalUiWindow owner,WidgetRecorder recorder,RecordingLibrary library,string evidence)
    {
        await PauseAndReload(owner,recorder,library,evidence);
        await Shortcut(owner,recorder,library,evidence);
        await BackInput(owner,evidence);
        await Settings(owner,evidence);
        owner.RecordingInFront=()=>true;
    }

    private static string[] Ids(RecordingLibrary library)=>library.List().Select(r=>r.Id).ToArray();
    private static async Task<RecordingJob> Saved(RecordingLibrary library,string[] before)
    {
        await Program.Wait(()=>library.List().Any(r=>!before.Contains(r.Id) && r.HasAudio),20,"录音没有存下来");
        return library.Read(library.List().Single(r=>!before.Contains(r.Id)).Id);
    }
    private static async Task Dismiss(OriginalUiWindow owner)
    {
        await Program.Wait(()=>Reader(owner)!=null,20,"归类没有在主窗口打开");
        await Until(Reader(owner)!,"document.querySelector('#modes')?.open","没有弹出归类");
        await Reader(owner)!.ExecuteScriptAsync("document.querySelector('#cancelModes').click();document.querySelector('#back').click()");
        await Program.Wait(()=>Field(owner,"recordingPage")==null,20,"录音库没有关上");
    }

    private static async Task PauseAndReload(OriginalUiWindow owner,WidgetRecorder recorder,RecordingLibrary library,string evidence)
    {
        var account=recorder.Reporter.Identity;
        var before=Ids(library);
        await Program.Sidebar(owner);
        await Program.Wait(()=>recorder.IsRecording && recorder.Elapsed.TotalSeconds>=1.2,20,"没有开始录音");
        await Until(owner.Core,"document.querySelector('[data-desktop-record]').hasAttribute('data-desktop-level')","侧栏没有音量条");
        await Program.Press(owner,"[data-desktop-record-pause]");
        await Program.Wait(()=>recorder.IsPaused && !recorder.Changing,10,"没有暂停");
        await Until(owner.Core,"document.querySelector('[data-desktop-record-pause]').textContent==='继续录音' && !document.querySelector('[data-desktop-record]').hasAttribute('data-desktop-level')","侧栏没有显示暂停");
        await PageShot(owner.Core,evidence,"60-暂停录音");
        var held=recorder.Elapsed;
        await Task.Delay(1500);
        if(recorder.Elapsed!=held || !recorder.IsRecording)throw new IOException("暂停时计时还在走，或录音已经结束");
        await Program.Press(owner,"[data-desktop-record-pause]");
        await Program.Wait(()=>recorder.IsRecording && !recorder.IsPaused && recorder.Elapsed>held+TimeSpan.FromMilliseconds(700),10,"没有继续录音");
        var tone=Program.Tone.Last!;
        if(!tone.Calls.SequenceEqual(new[]{"start","pause","resume"}))throw new IOException("暂停和继续必须在同一次录音里："+string.Join(",",tone.Calls));

        // 刷新页面：本机接着录，核对是同一个账号后照常停止和归类。
        var running=recorder.Elapsed;
        owner.Core.Reload();
        await Program.Wait(()=>recorder.Reporter.Identity==RecordingIdentity.Locked,20,"刷新时没有先锁住录音库");
        if(!recorder.IsRecording)throw new IOException("刷新页面打断了录音");
        await Program.Wait(()=>recorder.Reporter.Identity==account && owner.Caption.Widget.IsEnabled,40,"刷新后没有重新核实账号");
        if(!recorder.IsRecording || recorder.Elapsed<=running || !ReferenceEquals(tone,Program.Tone.Last) || tone.Calls.Contains("stop"))
            throw new IOException("刷新后录音没有接着录");
        await Until(owner.Core,"document.querySelector('[data-desktop-record]')?.dataset.active==='true'","刷新后侧栏没有显示正在录音");
        await PageShot(owner.Core,evidence,"61-刷新后还在录");
        await Program.Sidebar(owner);
        var job=await Saved(library,before);
        if(job.RecordingScope!=account.Owner || job.Phase!="unclassified" || job.Seconds<1.5)throw new IOException("刷新后存下的录音不对："+JsonSerializer.Serialize(job));
        await Dismiss(owner);

        // 核对出来是另一个账号：停下，原音归开录时的账号，不算到新账号名下。
        before=Ids(library);
        await Program.Sidebar(owner);
        await Program.Wait(()=>recorder.IsRecording,20,"没有开始录音");
        recorder.PauseForLogin(keepRecording:true);
        if(!recorder.IsRecording)throw new IOException("账号核实之前不该停");
        recorder.Unlock(new RecordingIdentity(new string('b',64),"other"));
        job=await Saved(library,before);
        await Program.Wait(()=>!recorder.IsRecording,10,"换了账号还在录");
        if(job.RecordingScope!=account.Owner)throw new IOException("录音算到了别的账号名下");
        recorder.Unlock(account);
        recorder.ResumeAfterLogin();
        await Dismiss(owner);
        Console.WriteLine("暂停、继续、刷新页面和换账号：录音只有一段，归开录时的账号。");
    }

    private static async Task Shortcut(OriginalUiWindow owner,WidgetRecorder recorder,RecordingLibrary library,string evidence)
    {
        owner.RecordingInFront=()=>false;
        var history=ToastNotificationManager.History;
        bool Notified(string text)=>history.GetHistory(App.ProductionWorkspaceName)
            .Any(t=>t.Tag=="desktop-recording" && t.Content.GetXml().Contains(text));
        owner.WindowState=WindowState.Minimized;
        // 后台录：主窗口一直收着，暂停中也能直接停。
        var before=Ids(library);
        Program.RecordHotKey(owner);
        await Program.Wait(()=>recorder.IsRecording && recorder.Elapsed.TotalSeconds>=1,20,"快捷键没有开始录音");
        await recorder.TogglePause();
        if(!recorder.IsPaused || owner.WindowState!=WindowState.Minimized)throw new IOException("快捷键录音打开了主窗口，或没有暂停");
        Program.RecordHotKey(owner);
        var job=await Saved(library,before);
        if(!Program.Tone.Last!.Calls.SequenceEqual(new[]{"start","pause","stop"}) || job.Phase!="unclassified")throw new IOException("暂停中停止没有存好");
        await Program.Wait(()=>Notified(job.Id),15,"没有「选分类」通知");
        await Task.Delay(500);
        if(owner.WindowState!=WindowState.Minimized || Field(owner,"recordingPage")!=null)throw new IOException("停止录音打开了主窗口");

        // 暂停中设备断开：前面录到的照样存下来，并且说清楚。
        before=Ids(library);
        Program.RecordHotKey(owner);
        await Program.Wait(()=>recorder.IsRecording,20,"快捷键没有开始录音");
        await recorder.TogglePause();
        Program.Tone.Last!.Interrupt();
        await Program.Wait(()=>!recorder.IsRecording,10,"设备断开后没有停");
        job=await Saved(library,before);
        await Program.Wait(()=>Notified(job.Id) && Notified("麦克风断开"),15,"停下的原因被归类通知盖掉了");
        // 继续时设备打不开：不假装还在录。
        before=Ids(library);
        Program.RecordHotKey(owner);
        await Program.Wait(()=>recorder.IsRecording,20,"快捷键没有开始录音");
        await recorder.TogglePause();
        Program.Tone.Last!.RefuseResume=true;
        await recorder.TogglePause();
        if(recorder.IsRecording)throw new IOException("没能继续，却还显示在录");
        await Saved(library,before);
        owner.WindowState=WindowState.Normal;

        // 挂件开着：状态和归类都在挂件里。
        owner.Caption.Widget.IsChecked=true;
        Window? Widget()=>Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.GetType().Name=="GlassTodoWindow" && w.IsVisible);
        await Program.Wait(()=>Widget()!=null,30,"挂件没有打开");
        var widget=Widget()!;
        var view=(FrameworkElement)widget.Content;
        T Find<T>(string name) where T:FrameworkElement=>(T)view.FindName(name);
        try{
            before=Ids(library);
            Program.RecordHotKey(owner);
            await Program.Wait(()=>Find<Button>("PauseRecording").IsVisible && Find<Border>("RecordingMeter").IsVisible,20,"挂件没有暂停按钮或音量条");
            await Task.Delay(300);
            Program.Shot(widget,evidence,"62-挂件录音中");
            Program.RecordHotKey(owner);
            await Program.Wait(()=>Find<StackPanel>("RecordingChoice").IsVisible,20,"挂件里没有归类");
            job=await Saved(library,before);
            await Task.Delay(300);
            Program.Shot(widget,evidence,"63-挂件里归类");
            Find<Button>("ChooseLong").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Program.Wait(()=>library.Read(job.Id).Mode=="long",20,"挂件里选的分类没有存");
            await Program.Wait(()=>!Find<StackPanel>("RecordingChoice").IsVisible,10,"归类后没有收起");
            if(Field(owner,"recordingPage")!=null)throw new IOException("在挂件里归类不该打开录音库");
        }finally{widget.Close();}
        Console.WriteLine("快捷键在后台录音，通知和挂件都能归类，主窗口没有被打开。");
    }

    private static async Task BackInput(OriginalUiWindow owner,string evidence)
    {
        owner.RecordingInFront=()=>true;
        owner.Activate();
        var core=owner.Core;
        // 测试机的网页不一定有焦点，按键照样要送到。
        await core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled","{\"enabled\":true}");
        await core.ExecuteScriptAsync("window.backs=0;window.__haoduoyuBack=()=>{window.backs++;return true}");
        async Task Count(int expected,string what){
            await Task.Delay(700);
            var count=await core.ExecuteScriptAsync("window.backs");
            if(count!=expected.ToString())throw new IOException($"{what}：返回了 {count} 次，应该是 {expected} 次");
        }
        void Mouse_(RoutedEvent kind)=>owner.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.XButton1){RoutedEvent=kind});
        void Command()=>typeof(OriginalUiWindow).GetMethod("CaptureHook",Members)!.Invoke(owner,[IntPtr.Zero,0x0319,IntPtr.Zero,(IntPtr)(1<<16),false]);
        async Task Key(string key,int code,int modifiers=0){
            foreach(var type in new[]{"rawKeyDown","keyUp"})
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
                    JsonSerializer.Serialize(new{type,key,code=key,windowsVirtualKeyCode=code,modifiers}));
        }
        // 侧键松开后，Windows 会再补一条返回命令，只算一次。
        Mouse_(UIElement.PreviewMouseDownEvent);Mouse_(UIElement.PreviewMouseUpEvent);Command();
        await Count(1,"鼠标侧键");
        Command();
        await Count(2,"键盘返回键");
        await Key("ArrowLeft",37,1);
        await Count(3,"Alt+←");
        await Key("Escape",27);
        await Count(3,"页面上没有打开的层时按 Esc");
        // 录音库盖在上面：返回键始终在，返回只关录音库。
        Call(owner,"ShowRecordings",[null]);
        await Program.Wait(()=>Reader(owner)!=null,20,"录音库没有打开");
        await Until(Reader(owner)!,"document.querySelector('#back')?.offsetWidth>0 && document.readyState==='complete'","录音库没有返回按钮");
        await Program.Wait(()=>(bool)Field(owner,"recordingPageReady")!,20,"录音库没有画好");
        await PageShot(Reader(owner)!,evidence,"64-录音库返回按钮");
        // 独立子窗口不经过 WPF PreviewMouseUp。把侧键送进浏览器，再补一条系统命令。
        var reader=Reader(owner)!;
        await reader.ExecuteScriptAsync("document.querySelector('#confirmDelete').showModal()");
        foreach(var type in new[]{"mousePressed","mouseReleased"})
            await reader.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                JsonSerializer.Serialize(new{type,x=20,y=20,button="back",buttons=type=="mousePressed"?8:0,clickCount=1}));
        await Until(reader,"!document.querySelector('dialog[open]')","录音库侧键没有关掉弹窗");
        Command();
        await Count(3,"录音库侧键只关弹窗");
        if(Reader(owner)!=reader)throw new IOException("一次侧键连录音库也关了");
        Mouse_(UIElement.PreviewMouseUpEvent);Command();
        await Program.Wait(()=>Field(owner,"recordingPage")==null,10,"侧键没有关上录音库");
        await Count(3,"关录音库");
        await core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled","{\"enabled\":false}");
        Console.WriteLine("鼠标侧键、返回命令、Alt+← 各返回一次，Esc 不换页，录音库先关自己。");
    }

    private static async Task Settings(OriginalUiWindow owner,string evidence)
    {
        var core=owner.Core;
        await core.ExecuteScriptAsync("document.querySelector('[data-nav=settings]').click()");
        await Until(core,"document.querySelector('[data-action=settings-tab][data-tab=todo]')","设置没有打开");
        await core.ExecuteScriptAsync("document.querySelector('[data-action=settings-tab][data-tab=todo]').click()");
        await Until(core,"document.querySelector('#desktop-widget-tags-settings #desktop-capture-key')?.value==='Space'","旧版网站的设置里没有快速记录快捷键");
        // 新版网站在各个标签页里留了位置。
        await core.ExecuteScriptAsync("""
            for(const name of ['general','todo','recording','about']){
              const slot=document.createElement('div');slot.dataset.clientSlot=name;document.querySelector('#main').append(slot);
            }
            """);
        await Until(core,"document.querySelector('[data-client-slot=general]>#desktop-general-settings #desktop-record-key')?.value && "+
            "document.querySelector('[data-client-slot=recording]>#desktop-ai-settings [data-desktop-recording-settings]') && "+
            "document.querySelector('[data-client-slot=about]>#desktop-update-settings') && document.querySelector('[data-client-slot=about]>#desktop-local-data') && "+
            "document.querySelector('[data-client-slot=general] #desktop-zoom')?.value==='100'","桌面设置没有放进网站留的位置");
        Call(owner,"DesktopSetting","capture/J");
        await Until(core,"document.querySelector('[data-client-slot=general] #desktop-capture-key').value==='J'","快速记录快捷键没有改");
        using(var other=new HwndSource(new HwndSourceParameters("shortcut-owner"){Width=1,Height=1,WindowStyle=0})){
            if(!RegisterHotKey(other.Handle,1,0x4003,0x4b))throw new IOException("合成占用没有注册上");
            try{
                Call(owner,"DesktopSetting","capture/K");
                await Until(core,"document.querySelector('[data-client-slot=general] #desktop-shortcut-status').textContent.includes('Ctrl+Alt+K 已被占用') && "+
                    "document.querySelector('[data-client-slot=general] #desktop-capture-key').value==='J'","设置里没有说快捷键被占用");
                await core.ExecuteScriptAsync("document.querySelector('[data-client-slot=general]').scrollIntoView({block:'center'})");
                await PageShot(core,evidence,"65-设置-快捷键被占用");
            }finally{UnregisterHotKey(other.Handle,1);}
        }
        Call(owner,"DesktopSetting","capture/Space");
        await Until(core,"document.querySelector('[data-client-slot=general] #desktop-capture-key').value==='Space'","快速记录快捷键没有改回");
        Console.WriteLine("桌面设置放进网站留的位置，两个快捷键能改，占用时在设置里说。");
    }

    private static async Task PageShot(CoreWebView2 core,string evidence,string name)
    {
        await Task.Delay(250);
        using var file=File.Create(Path.Combine(evidence,name+".png"));
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
    }
}
