using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Recorder;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using Windows.Devices.Enumeration;

/// <summary>
/// 用真麦克风点录音。Actions 的 Windows 机器没有麦克风，正好复现主人电脑上「一点录音就失败」：
/// 先直接调系统录音接口，记下 Windows 报的错误码（照原样、三个麦克风隐私开关都打开、关掉「让桌面应用访问你的麦克风」、
/// 关掉整台电脑的「麦克风访问权限」各试一次），然后像主人那样在挂件上点录音，截下顶栏的提示；最后从主窗口录音页点「开始录音」。
/// 每次没录成都要弹出说明窗口，原因和同样设置下 Windows 报的错对得上；挂件顶栏的短话和窗口标题一致、不被截断，
/// 原始报错记进 last-start-error.txt。
/// </summary>
internal static class RealMicrophone
{
    private const string Consent=@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    private const string Opening="正在打开麦克风";
    private const string OldNotice="无法录音，请检查默认麦克风、隐私权限及媒体功能包";
    /// <summary>整台电脑的「麦克风访问权限」、「让应用访问你的麦克风」、「让桌面应用访问你的麦克风」。</summary>
    private static readonly (RegistryKey Hive,string Path)[] Switches=
        [(Registry.LocalMachine,Consent),(Registry.CurrentUser,Consent),(Registry.CurrentUser,Consent+@"\NonPackaged")];
    /// <summary>最近一次 Probe 时 Windows 报的错；开始录音了、超时或跳过时为空。</summary>
    private static Exception? probed;

    internal static async Task Run(OriginalUiWindow owner,WidgetRecorder recorder,string evidence)
    {
        var notes=new List<string>();
        void Save()=>File.WriteAllLines(Path.Combine(evidence,"40-真麦克风-系统报错.txt"),notes);
        var devices=await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture);
        notes.Add($"这台 Windows 的录音设备：{devices.Count} 个，可用 {devices.Count(d=>d.IsEnabled)} 个"+
            string.Concat(devices.Select(d=>"\n  · "+d.Name+(d.IsEnabled?"":"（已停用）"))));
        notes.Add("麦克风隐私开关原来的值："+Consents());
        probed=null;notes.Add("直接调系统录音接口："+await Probe());
        var plain=probed;
        probed=null;notes.Add("三个麦克风开关都打开后："+await Switch(Switches,"Allow",Probe));
        var allowed=probed;
        probed=null;notes.Add("关掉「让桌面应用访问你的麦克风」后："+await Denied(Registry.CurrentUser,Consent+@"\NonPackaged",Probe));
        var desktopDenied=probed;
        probed=null;notes.Add("关掉整台电脑的「麦克风访问权限」后："+await Denied(Registry.LocalMachine,Consent,Probe));
        Save();
        // 同样设置下点录音，说明窗口该写的原因。Windows 先查隐私开关：有一个关着就是「拒绝访问」，该说没有麦克风权限；
        // 三个都开着、一个录音设备都没有时报「没有录音设备」，该说没找到麦克风。
        static string? Expected(Exception? error)=>error==null?null:RecordingStartProblem.From(error,true).Short;
        if(desktopDenied!=null && Expected(desktopDenied)!="没有麦克风权限")
            throw new IOException("关掉「让桌面应用访问你的麦克风」后没有说成没有麦克风权限："+Describe(desktopDenied));
        if(allowed!=null && devices.All(d=>!d.IsEnabled) && Expected(allowed)!="没找到麦克风")
            throw new IOException("三个开关都开着、没有录音设备时没有说成没找到麦克风："+Describe(allowed));

        // 走查前面打开过资源管理器看存档，先关掉，免得挡住挂件和说明窗口。
        await CloseExplorer();
        owner.Activate();
        owner.Caption.Widget.IsChecked=true;
        await Wait(()=>Widget()!=null,30,"挂件没有打开");
        var widget=Widget()!;
        var view=(FrameworkElement)widget.Content;
        T Find<T>(string id) where T:FrameworkElement=>(T)view.FindName(id);
        var record=Find<Button>("RecordButton");
        var clock=Find<TextBlock>("RecordingClock");
        var appearance=widget.GetType().GetMethod("SetAppearance")!;
        void Appearance(string mode){
            appearance.Invoke(widget,[Enum.Parse(appearance.GetParameters()[0].ParameterType,mode)]);
            widget.UpdateLayout();
        }
        Appearance("Dark");
        await Task.Delay(450);

        // 录音器每次刷新都会报一次状态。点下去先是「正在打开麦克风」，打不开时紧跟着报原因。
        var seen=new List<string>();
        recorder.StateChanged+=(_,notice)=>seen.Add(notice);
        async Task Settle(Action start,string what){
            seen.Clear();
            start();
            await Wait(()=>recorder.IsRecording || Problem()!=null ||
                seen.Contains(Opening) && seen[^1]!=Opening && record.IsEnabled,90,what);
            await Task.Delay(1500);
        }
        async Task<bool> Stopped(string name){
            if(!recorder.IsRecording)return false;
            notes.Add(name+"：开始录音了（这台机器有可用的麦克风），没有复现");
            record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(()=>!recorder.IsRecording && record.IsEnabled,30,"真麦克风录音没能停下");
            return true;
        }
        // 说明窗口弹出后提到最前面再截屏。
        async Task Front(){
            if(Problem() is not {} shown)return;
            shown.Topmost=true;shown.Activate();
            await Task.Delay(300);
        }
        var explained=0;
        async Task Explained(string name,string? expected){
            if(seen.Contains(OldNotice))throw new IOException(name+"：挂件还在报原来那句笼统的「无法录音…」");
            if(Problem() is not {} dialog)throw new IOException(name+"：录音没开始，却没有弹出说明窗口");
            var texts=Texts(dialog).ToList();
            notes.Add(name+" 说明窗口："+string.Join(" / ",texts));
            Screen(Path.Combine(evidence,name+"-说明窗口.png"),dialog);
            if(expected!=null && texts[0]!=expected)throw new IOException($"{name}：说明窗口写「{texts[0]}」，同样设置下 Windows 报的错该说「{expected}」");
            // 说明窗口第一行是原因的短话，挂件顶栏报的也该是这句，而且整句放得下。
            if(!seen.Contains(texts[0]))throw new IOException($"{name}：挂件报的「{string.Join("、",seen.Distinct())}」里没有说明窗口的「{texts[0]}」");
            if(Trimmed(clock,texts[0]))throw new IOException($"{name}：挂件顶栏放不下「{texts[0]}」");
            dialog.Close();
            await Wait(()=>Problem()==null,10,"说明窗口没有关上");
            explained++;
        }

        // 像主人那样点挂件上的麦克风：截整屏、说明窗口（新版才有）和挂件顶栏（深色、浅色）。
        async Task Attempt(string name,string? expected){
            await Settle(()=>record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),"挂件点录音后一直没有结果");
            if(await Stopped(name))return;
            await Front();
            Screen(Path.Combine(evidence,name+"-整屏.png"),null);
            await Explained(name,expected);
            widget.Activate();
            notes.Add($"{name} 挂件顶栏：「{clock.Text}」，{(Trimmed(clock)?"放不下，后半句成了省略号":"完整显示")}；鼠标悬停：「{clock.ToolTip}」");
            foreach(var mode in new[]{"Dark","Light"}){
                Appearance(mode);
                await Task.Delay(450);
                Screen(Path.Combine(evidence,$"{name}-挂件顶栏-{mode.ToLowerInvariant()}.png"),widget,top:56);
                Screen(Path.Combine(evidence,$"{name}-挂件-{mode.ToLowerInvariant()}.png"),widget);
            }
            Appearance("Dark");
        }
        try{
            await Attempt("41-真麦克风",Expected(plain));
            var skipped=await Switch(Switches,"Allow",async ()=>{await Attempt("42-三个麦克风开关都打开",Expected(allowed));return "";});
            if(skipped.Length>0)notes.Add("42-三个麦克风开关都打开："+skipped);
            skipped=await Denied(Registry.CurrentUser,Consent+@"\NonPackaged",async ()=>{await Attempt("43-关掉桌面应用麦克风权限",Expected(desktopDenied));return "";});
            if(skipped.Length>0)notes.Add("43-关掉桌面应用麦克风权限："+skipped);

            // 主窗口录音页：选好随手记点「开始录音」，看页面上有没有说明。
            owner.Activate();
            typeof(OriginalUiWindow).GetMethod("ShowRecordings",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(owner,[null]);
            CoreWebView2? Reader()=>Children<WebView2CompositionControl>(owner)
                .FirstOrDefault(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true)?.CoreWebView2;
            await Wait(()=>Reader()!=null,30,"录音页没有打开");
            var page=Reader()!;
            async Task Until(string js){
                for(int i=0;i<300;i++){if(await page.ExecuteScriptAsync(js)=="true")return;await Task.Delay(100);}
                throw new IOException("录音页没有到达："+js);
            }
            await Until("document.readyState==='complete' && !document.getElementById('record').disabled");
            await page.ExecuteScriptAsync("document.getElementById('record').click()");
            await Until("document.getElementById('modes').open");
            await page.ExecuteScriptAsync("document.querySelector('.mode-card[data-mode=note]').click()");
            const string pageShot="44-录音页点开始录音";
            await Settle(()=>_=page.ExecuteScriptAsync("document.getElementById('startModes').click()"),"录音页点开始后一直没有结果");
            if(!await Stopped(pageShot)){
                await Front();
                Screen(Path.Combine(evidence,pageShot+"-整屏.png"),null);
                var text=await page.ExecuteScriptAsync("[document.getElementById('record').textContent,document.getElementById('listNotice').textContent,document.getElementById('notice').textContent].join(' | ')");
                notes.Add(pageShot+" 页面上：「"+System.Text.Json.JsonSerializer.Deserialize<string>(text)+"」");
                await Explained(pageShot,Expected(plain));
            }
            await page.ExecuteScriptAsync("document.getElementById('back').click()");

            // 最近一次没录成的原因和 Windows 原本的报错留在录音文件夹里，排查时让主人发这个文件。
            var log=Path.Combine(recorder.Store,"last-start-error.txt");
            if(File.Exists(log))File.Copy(log,Path.Combine(evidence,"45-last-start-error.txt"),true);
            else if(explained>0)throw new IOException("录音没开始，却没有记下 last-start-error.txt");
        }
        finally{
            Save();
            widget.Close();
        }
    }

    internal static async Task CheckModeSwitch(OriginalUiWindow owner,WidgetRecorder recorder,RecordingLibrary library,string evidence)
    {
        await CloseExplorer();
        owner.Activate();
        owner.Caption.Widget.IsChecked=true;
        await Wait(()=>Widget()!=null,30,"挂件没有打开");
        var widget=Widget()!;
        var view=(FrameworkElement)widget.Content;
        var mode=(Button)view.FindName("RecordingModeButton");
        var record=(Button)view.FindName("RecordButton");
        var timer=(TextBlock)view.FindName("RecordingClock");
        var caption=(Button)typeof(OriginalUiWindow).GetField("recordingsButton",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(owner)!;
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Label(string expected){
            await Wait(()=>mode.IsVisible && Equals(mode.Content,expected) &&
                caption.ToolTip?.ToString()?.StartsWith("开始录音（"+expected+"）")==true,45,"挂件与主窗口未同步到"+expected);
        }
        async Task Snap(string name){
            widget.Activate();widget.UpdateLayout();await Task.Delay(300);
            Screen(Path.Combine(evidence,name+".png"),widget);
        }
        try{
            var appearance=widget.GetType().GetMethod("SetAppearance")!;
            foreach(var skin in new[]{"Light","Dark"}){
                appearance.Invoke(widget,[Enum.Parse(appearance.GetParameters()[0].ParameterType,skin)]);
                foreach(var label in new[]{"随手记","日记","长录音"}){
                    await Label(label);
                    if(!mode.Focusable || !Equals(mode.ToolTip,"点一下切换录音模式"))throw new IOException("模式标签不能聚焦或缺少切换提示");
                    await Snap("50-"+skin+"-"+label);
                    Click(mode);
                }
            }
            await Label("随手记");
            await owner.Core.ExecuteScriptAsync("document.querySelector('[data-desktop-recordings]').click()");
            CoreWebView2? Reader()=>Children<WebView2CompositionControl>(owner)
                .FirstOrDefault(b=>b.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true)?.CoreWebView2;
            await Wait(()=>Reader()!=null,30,"录音页没打开");
            var page=Reader()!;
            async Task Until(string js){
                for(int i=0;i<300;i++){if(await page.ExecuteScriptAsync(js)=="true")return;await Task.Delay(100);}
                throw new IOException("录音页未显示："+js);
            }
            await Until("document.readyState==='complete' && !!document.getElementById('record').onclick");
            await page.ExecuteScriptAsync("document.getElementById('record').click()");
            await Until("document.querySelector('.mode-card[data-mode=note]').getAttribute('aria-checked')==='true'");
            Click(mode);
            await Label("日记");
            await Until("document.querySelector('.mode-card[data-mode=diary]').getAttribute('aria-checked')==='true'");
            await page.ExecuteScriptAsync("document.getElementById('dayYesterday').click()");
            await Snap("51-挂件切到日记");
            var before=library.List().Select(r=>r.Id).ToHashSet();
            Click(record);
            await Wait(()=>timer.IsVisible && timer.Text.StartsWith("● 00:0") && recorder.Elapsed.TotalSeconds>=1.5,20,"未见录音计时");
            if(mode.IsVisible || recorder.RecordingMode!="diary")throw new IOException("录音时还可切换模式或模式错误");
            await Snap("52-日记录音中");
            Click(record);
            await Wait(()=>library.List().Any(r=>!before.Contains(r.Id) && r.HasAudio),30,"日记未存入录音库");
            var id=library.List().Single(r=>!before.Contains(r.Id)).Id;
            var job=library.Read(id);
            if(job.Mode!="diary" || job.BusinessDay!=job.Started.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd") || job.DayBasis!="recording")
                throw new IOException("挂件日记没有算进录音当天");
            await Until("document.querySelector('#list button .chip.diary')?.textContent==='日记'");
            await page.ExecuteScriptAsync("document.querySelector('#list button .chip.diary').closest('button').click()");
            await Until("document.getElementById('modeChip').textContent==='日记' && document.querySelector('audio').src.includes('"+id+"')");
            async Task PageShot(string name){
                await Task.Delay(200);
                using var image=File.Create(Path.Combine(evidence,name+".png"));
                await page.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,image);
            }
            await PageShot("53-录音列表-今天的日记");
            await Label("日记");
            await page.ExecuteScriptAsync("document.getElementById('record').click();document.querySelector('.mode-card[data-mode=long]').click()");
            await Label("长录音");
            await PageShot("54-录音页选长录音");
            await Snap("55-挂件同步长录音");
            await page.ExecuteScriptAsync("document.getElementById('cancelModes').click();document.getElementById('back').click()");
        }finally{widget.Close();}
    }

    private static async Task CloseExplorer()
    {
        await Task.Run(()=>{
            foreach(AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ClassNameProperty,"CabinetWClass")))
                try{((WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern)).Close();}
                catch(Exception){/* 关不掉就算了：截图会被挡住一部分，不影响检查结果。 */}
        });
        await Task.Delay(800);
    }

    private static Window? Widget()=>Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.GetType().Name=="GlassTodoWindow" && w.IsVisible);
    private static Window? Problem()=>Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.GetType().Name=="RecordingProblemWindow" && w.IsVisible);

    /// <summary>直接打开一次系统录音接口（和桌面端录音用的同一个），返回 Windows 报的错。</summary>
    private static async Task<string> Probe()
    {
        var dir=Directory.CreateTempSubdirectory("real-microphone-").FullName;
        MicrophoneCapture? microphone=null;
        try{
            microphone=new MicrophoneCapture(()=>{});
            await microphone.Start(dir).WaitAsync(TimeSpan.FromSeconds(60));
            await microphone.Stop();
            return "开始录音了（这台机器有可用的麦克风）";
        }
        catch(TimeoutException){return "60 秒没有结果";}
        catch(Exception e){probed=e;return Describe(e);}
        finally{
            try{microphone?.Dispose();}catch(Exception e){Console.Error.WriteLine("Dispose: "+Describe(e));}
            try{Directory.Delete(dir,true);}catch(IOException){}
        }
    }

    private static string Describe(Exception e)=>
        $"{e.GetType().FullName} 0x{e.HResult:X8}「{e.Message.Trim()}」"+(e.InnerException is {} inner?" ← "+Describe(inner):"");

    /// <summary>把 Windows 隐私设置里的这个麦克风开关临时关掉（和在设置里点「关」写的是同一个值），做完再恢复。</summary>
    private static Task<string> Denied(RegistryKey hive,string path,Func<Task<string>> run)=>Switch([(hive,path)],"Deny",run);

    /// <summary>临时把这些麦克风开关设成 Allow 或 Deny，做完恢复原值。</summary>
    private static async Task<string> Switch((RegistryKey Hive,string Path)[] switches,string value,Func<Task<string>> run)
    {
        var changed=new List<(RegistryKey Key,object? Before)>();
        try{
            foreach(var (hive,path) in switches){
                RegistryKey key;
                try{key=hive.CreateSubKey(path);}
                catch(Exception e) when(e is UnauthorizedAccessException or System.Security.SecurityException){return "没有权限改这个开关，跳过";}
                changed.Add((key,key.GetValue("Value")));
                key.SetValue("Value",value);
            }
            await Task.Delay(1000);
            return await run();
        }
        finally{
            foreach(var (key,before) in changed){
                if(before is null)key.DeleteValue("Value",false);
                else key.SetValue("Value",before);
                key.Dispose();
            }
        }
    }

    /// <summary>整台电脑的「麦克风访问权限」、这个用户的应用开关、「让桌面应用访问你的麦克风」现在各是什么。</summary>
    private static string Consents()=>string.Join("，",new[]{
        ("整台电脑",Registry.LocalMachine,Consent),("这个用户",Registry.CurrentUser,Consent),("桌面应用",Registry.CurrentUser,Consent+@"\NonPackaged")}
        .Select(c=>{using var key=c.Item2.OpenSubKey(c.Item3);return c.Item1+" "+(key?.GetValue("Value")??"（没设）");}));

    private static async Task Wait(Func<bool> ready,int seconds,string what)
    {
        for(int i=0;i<seconds*20;i++){if(ready())return;await Task.Delay(50);}
        throw new IOException(what);
    }

    /// <summary>这句话放进挂件顶栏会不会被截成省略号。顶栏有提示时最宽 110。</summary>
    private static bool Trimmed(TextBlock text,string? value=null)
    {
        value??=text.Text;
        if(value.Length==0)return false;
        var formatted=new FormattedText(value,System.Globalization.CultureInfo.CurrentUICulture,text.FlowDirection,
            new Typeface(text.FontFamily,text.FontStyle,text.FontWeight,text.FontStretch),text.FontSize,Brushes.Black,
            VisualTreeHelper.GetDpi(text).PixelsPerDip);
        return formatted.WidthIncludingTrailingWhitespace>(double.IsInfinity(text.MaxWidth)?110:text.MaxWidth);
    }

    private static IEnumerable<string> Texts(DependencyObject node)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){
            var child=VisualTreeHelper.GetChild(node,i);
            if(child is TextBlock {Text.Length:>0} text && text.IsVisible)yield return text.Text;
            foreach(var next in Texts(child))yield return next;
        }
    }

    private static IEnumerable<T> Children<T>(DependencyObject node) where T:FrameworkElement
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){
            var child=VisualTreeHelper.GetChild(node,i);
            if(child is T match && match.IsVisible)yield return match;
            foreach(var next in Children<T>(child))yield return next;
        }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out DwmFrame frame,int size);
    [StructLayout(LayoutKind.Sequential)] private struct DwmFrame{public int Left,Top,Right,Bottom;}

    /// <summary>截屏：给了窗口就截这个窗口（top 只截最上面这么高，像主人发来的那张），否则截整个主屏。</summary>
    private static void Screen(string path,Window? window,double top=0)
    {
        System.Drawing.Rectangle area;
        if(window==null)area=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        else{
            window.UpdateLayout();
            // 说明窗口有标题栏，按 Windows 画出来的整个窗口截（9 是 DWMWA_EXTENDED_FRAME_BOUNDS）；挂件没有标题栏，从内容左上角截。
            if(window.WindowStyle!=WindowStyle.None && top<=0 &&
                DwmGetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(window).Handle,9,out var frame,Marshal.SizeOf<DwmFrame>())==0)
                area=new System.Drawing.Rectangle(frame.Left,frame.Top,frame.Right-frame.Left,frame.Bottom-frame.Top);
            else{
                var origin=window.PointToScreen(new Point(0,0));
                var scale=PresentationSource.FromVisual(window)!.CompositionTarget!.TransformToDevice.M11;
                area=new System.Drawing.Rectangle((int)origin.X,(int)origin.Y,(int)Math.Ceiling(window.ActualWidth*scale),
                    (int)Math.Ceiling((top>0?top:window.ActualHeight)*scale));
            }
        }
        using var image=new System.Drawing.Bitmap(area.Width,area.Height);
        using(var graphics=System.Drawing.Graphics.FromImage(image))
            graphics.CopyFromScreen(area.Location,System.Drawing.Point.Empty,area.Size);
        image.Save(path,System.Drawing.Imaging.ImageFormat.Png);
    }
}
