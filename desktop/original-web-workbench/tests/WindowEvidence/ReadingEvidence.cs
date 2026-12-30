using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Drawing=System.Drawing;

// 阅读小窗验收：装好的程序 + 隔离的真网站书房 + 合成的一本书。
// 小窗的类型旧版没有，全部用反射取，这样同一份工具也能先跑 3.11.10 和 3.12.0 造升级前的资料。
internal static partial class ReadingEvidence
{
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    const string Book="合成测试书";
    [StructLayout(LayoutKind.Sequential)] struct Box { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd,out Box box);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [StructLayout(LayoutKind.Sequential)] struct BarData { public int Size; public IntPtr Hwnd; public uint Callback,Edge; public Box Area; public IntPtr State; }
    [DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint message,ref BarData data);
    [DllImport("user32.dll",EntryPoint="SendMessageW")] static extern IntPtr SendMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr hwnd,out uint key,out byte alpha,out uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd,int index);
    [DllImport("user32.dll")] static extern void keybd_event(byte key,byte scan,uint flags,UIntPtr extra);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    delegate bool EnumProc(IntPtr hwnd,IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback,IntPtr state);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint process);

    static OriginalUiWindow main=null!;
    static string output="";
    static readonly Stopwatch clock=Stopwatch.StartNew();
    static void Mark(string text){
        Console.WriteLine(text);
        File.AppendAllText(Path.Combine(output,"timeline.txt"),clock.ElapsedMilliseconds+" ms  "+text+Environment.NewLine);
    }
    static void Check(bool ok,string what){
        if(!ok)throw new IOException("没有做到："+what);
        Mark("通过 "+what);
    }
    static async Task Until(Func<bool> ready,string what,int seconds=20){
        for(int i=0;i<seconds*20;i++){if(ready())return;await Task.Delay(50);}
        throw new IOException("等不到："+what);
    }
    static object? Get(object target,string name){
        var type=target.GetType();
        return type.GetProperty(name,Members)?.GetValue(target) ?? type.GetField(name,Members)?.GetValue(target);
    }
    static object? Run(object target,string name,params object[] args)=>
        (target.GetType().GetMethod(name,Members)??throw new IOException("安装的程序没有 "+name)).Invoke(target,args);

    static async Task<JsonElement> Eval(CoreWebView2 core,string expression){
        var reply=await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",JsonSerializer.Serialize(new{expression,awaitPromise=true,returnByValue=true}));
        using var doc=JsonDocument.Parse(reply);
        if(doc.RootElement.TryGetProperty("exceptionDetails",out var error))throw new InvalidDataException(expression+"\n"+error);
        var result=doc.RootElement.GetProperty("result");
        return result.TryGetProperty("value",out var value)?value.Clone():default;
    }
    static async Task Reach(CoreWebView2 core,string condition,string what,int seconds=25){
        for(int i=0;i<seconds*10;i++){
            try{if((await Eval(core,"Boolean("+condition+")")).ValueKind==JsonValueKind.True)return;}
            catch(Exception e) when(e is COMException or InvalidDataException && i<seconds*10-1){}
            await Task.Delay(100);
        }
        throw new IOException("页面等不到："+what+" · "+condition);
    }
    static Task Send(CoreWebView2 core,string method,object body)=>core.CallDevToolsProtocolMethodAsync(method,JsonSerializer.Serialize(body));
    // 走浏览器自己的命中测试，点到的是真的可点的地方，事件也带 isTrusted。
    static async Task Click(CoreWebView2 core,string element,int count=1){
        JsonElement at=default;
        // 书架重画时，刚找到的那张卡会被换掉，重新找一次再点。
        for(int n=0;n<6;n++){
            if(n>0)await Task.Delay(250);
            at=await Eval(core,"(async()=>{const el="+element+";if(!el)return null;el.scrollIntoView({block:'nearest'});await new Promise(r=>setTimeout(r,60));"+
            "const b=el.getClientRects()[0];if(!b)return null;const x=b.left+Math.min(b.width/2,120),y=b.top+Math.min(b.height/2,14);"+
            "let hit=document.elementFromPoint(x,y);while(hit?.shadowRoot){const next=hit.shadowRoot.elementFromPoint(x,y);if(!next||next===hit)break;hit=next;}"+
            "return {x,y,hit:hit===el||el.contains(hit),over:hit?.outerHTML?.slice(0,120)}})()");
            if(at.ValueKind==JsonValueKind.Object && at.GetProperty("hit").GetBoolean())break;
        }
        if(at.ValueKind!=JsonValueKind.Object || !at.GetProperty("hit").GetBoolean())throw new IOException("点不到 "+element+" "+at);
        double x=at.GetProperty("x").GetDouble(),y=at.GetProperty("y").GetDouble();
        for(int n=1;n<=count;n++)foreach(var type in new[]{"mousePressed","mouseReleased"})
            await Send(core,"Input.dispatchMouseEvent",new{type,x,y,button="left",buttons=type=="mousePressed"?1:0,clickCount=n});
    }
    static async Task Press(CoreWebView2 core,string key,int code,int modifiers=0){
        foreach(var type in new[]{"rawKeyDown","keyUp"}){
            try{await Send(core,"Input.dispatchKeyEvent",new{type,key,code=key,windowsVirtualKeyCode=code,modifiers});}
            catch(Exception e) when(e is COMException or InvalidOperationException && type=="keyUp"){}
        }
    }

    // ---- 小窗 ----
    static Window? Widget=>Get(main,"ReadingWidget") as Window;
    static bool Shown=>Widget is {IsVisible:true};
    static WebView2 View=>(WebView2)Get(Widget!,"Browser")!;
    static CoreWebView2 Page=>View.CoreWebView2;
    static IntPtr Hwnd(Window window)=>new WindowInteropHelper(window).Handle;
    static Box Rect(Window window){GetWindowRect(Hwnd(window),out var box);return box;}
    static string Text(Box b)=>b.Left+","+b.Top+","+b.Right+","+b.Bottom;
    static bool Tools=>(bool)Get(Widget!,"ToolsShown")!;
    static async Task Hotkey(bool shift=false){
        bool before=Shown;
        var focused=GetForegroundWindow();
        byte[] keys=shift?[0x11,0x12,0x10,0x42]:[0x11,0x12,0x42];
        foreach(var key in keys)keybd_event(key,0,0,UIntPtr.Zero);
        foreach(var key in Enumerable.Reverse(keys))keybd_event(key,0,2,UIntPtr.Zero);
        for(int i=0;i<60;i++){
            await Task.Delay(50);
            if(Shown!=before || shift && GetForegroundWindow()!=focused)return;
        }
        // 托管机器有时收不到系统按键。改为把同一条 WM_HOTKEY 交给主窗口。
        Mark("系统按键没有送到，改发 WM_HOTKEY");
        PostMessage(Hwnd(main),0x0312,(IntPtr)(shift?0x41d5:0x41d4),IntPtr.Zero);
        await Until(()=>Shown!=before || shift,"快捷键生效",15);
    }
    static async Task Ready(){
        await Until(()=>Shown && View.CoreWebView2 is not null,"小窗打开");
        await Reach(Page,"document.documentElement?.hasAttribute('data-reading-settled')","小窗准备好");
        if(!fading)Fade(false);
    }
    // 鼠标移开就隐去文字，会让一张张截图都没有字。别的走查先关掉，专门的那一段再按默认的走。
    static bool fading;
    static void Set(string name,object value){
        var field=Widget!.GetType().GetField("saved",Members)!;var record=field.GetValue(Widget)!;
        record.GetType().GetProperty(name)!.SetValue(record,value);
        Run(Widget!,"TellLook");Run(Widget!,"Save");
    }
    static void Fade(bool on){
        if(Widget!.GetType().GetField("saved",Members)!.FieldType.GetProperty("Fade") is not null)Set("Fade",on);
    }
    static void Aside(){ // 把指针移到小窗外，工具不该再出现
        var box=Rect(Widget!);
        SetCursorPos(Math.Max(2,box.Left-60),box.Bottom-40);
    }
    static async Task Shot(string name,Window? of=null){
        await Task.Delay(350);
        var box=Rect(of??Widget!);
        using var image=new Drawing.Bitmap(box.Right-box.Left,box.Bottom-box.Top);
        using(var g=Drawing.Graphics.FromImage(image))g.CopyFromScreen(box.Left,box.Top,0,0,image.Size);
        image.Save(Path.Combine(output,name+".png"),ImageFormat.Png);
    }
    static Drawing.Color Pixel(int x,int y){
        using var image=new Drawing.Bitmap(1,1);
        using(var g=Drawing.Graphics.FromImage(image))g.CopyFromScreen(x,y,0,0,image.Size);
        return image.GetPixel(0,0);
    }
    static IEnumerable<T> Find<T>(DependencyObject parent) where T:DependencyObject{
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is T match)yield return match;
            foreach(var inner in Find<T>(child))yield return inner;
        }
    }
    static List<string> Titles(){
        var found=new List<string>();
        EnumWindows((hwnd,_)=>{
            GetWindowThreadProcessId(hwnd,out var id);
            if(id!=Environment.ProcessId || !IsWindowVisible(hwnd))return true;
            var text=new StringBuilder(300);GetWindowText(hwnd,text,300);
            if(text.Length>0)found.Add(text.ToString());
            return true;
        },IntPtr.Zero);
        return found;
    }

    // ---- 书房：新版是单独的窗口，旧版是工作台里的弹层。同一套步子两边都能走 ----
    static bool Apart=>main.GetType().GetProperty("ReadingRoom",Members) is not null;
    static Window? RoomWindow=>Apart?Get(main,"ReadingRoom") as Window:null;
    static CoreWebView2 Reading=>Apart?((WebView2)Get(RoomWindow!,"Browser")!).CoreWebView2:main.Core;
    static Window Around=>Apart?RoomWindow!:main;
    static string Room=>Apart?"document":"document.querySelector('dialog.reading-room .reading-host')?.shadowRoot";
    static string In(string selector)=>Room+"?.querySelector("+JsonSerializer.Serialize(selector)+")";
    static async Task PressEntry(){
        await Reach(main.Core,"[...document.querySelectorAll('[data-action=open-reading]')].some(el=>el.offsetWidth)","书房入口");
        await Click(main.Core,"[...document.querySelectorAll('[data-action=open-reading]')].find(el=>el.offsetWidth)");
    }
    static async Task OpenRoom(){
        await PressEntry();
        if(Apart)await Until(()=>RoomWindow is {IsVisible:true} && ((WebView2)Get(RoomWindow!,"Browser")!).CoreWebView2 is not null,"书房窗口打开");
        await Reach(Reading,In("#import")+" && !"+In("#import")+".disabled","书房");
    }
    static async Task LeaveRoom(){
        if(Apart){
            RoomWindow?.Close();
            await Until(()=>!Application.Current.Windows.OfType<Window>().Any(w=>w.GetType().Name=="ReadingRoomWindow"),"书房窗口关掉");
            return;
        }
        for(int i=0;i<6 && (await Eval(main.Core,"!!document.querySelector('dialog.reading-room')")).GetBoolean();i++){
            await Eval(main.Core,"window.__haoduoyuBack()");
            await Task.Delay(400);
        }
        await Reach(main.Core,"!document.querySelector('dialog.reading-room')","离开书房");
    }
    static Task Back()=>Eval(Reading,Apart?"document.querySelector('#panel')?.open?document.querySelector('#close').click():history.back()":"window.__haoduoyuBack()");
    // 书房还开着时停在原书原处；从书架上来的，点「继续阅读」。
    static async Task Resume(){
        if(Apart && (await Eval(Reading,"!document.querySelector('#reader').hidden")).GetBoolean())return;
        await Reach(Reading,In("#resume button"),"继续阅读");
        await Eval(Reading,In("#resume button")+".click()");
    }
    static async Task Import(){
        var chapters=new[]{("第一回　纸船出发","小枚折好一只纸船，放到水面。"),("第二回　雨后小院","霁，是雨停以后天色转晴。檐下的水滴慢慢停了。"),("第三回　灯下","灯下只剩翻书的声音。")};
        var text=new StringBuilder();
        foreach(var (title,first) in chapters){
            text.AppendLine(title).AppendLine(first);
            for(int i=1;i<=24;i++)text.AppendLine("合成段落 "+i+"。山路绕过竹林，溪水在石头间慢慢流过，远处有人推着小车往桥边走去。");
        }
        var file=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,Book+".txt");
        File.WriteAllText(file,text.ToString(),new UTF8Encoding(false));
        await OpenRoom();
        var reply=await Reading.CallDevToolsProtocolMethodAsync("Runtime.evaluate",JsonSerializer.Serialize(new{expression=In("#file")}));
        using var doc=JsonDocument.Parse(reply);
        await Send(Reading,"DOM.setFileInputFiles",new{files=new[]{file},objectId=doc.RootElement.GetProperty("result").GetProperty("objectId").GetString()});
        await Reach(Reading,In("#reader:not([hidden]) h1"),"合成书打开");
        // 升级后书已经在了，会直接停在上次的第二回。
        if(!(await Eval(Reading,In("#text h1")+".textContent.includes('雨后小院')")).GetBoolean())await Eval(Reading,In("#next")+".click()");
        await Reach(Reading,In("#text h1")+"?.textContent.includes('雨后小院')","翻到第二回");
        await Task.Delay(1800); // 书房停下 0.85 秒后记进度
    }
    static async Task<JsonElement> Fixture(string path)=>await Eval(main.Core,"fetch('/__fixture/"+path+"',{cache:'no-store'}).then(r=>r.json())");
    // 网站 346 起，进度先存本机，稍后再随划线一起补传。等它到了，再停一会儿取最后一条，后面又被旧位置盖掉也看得出来。
    static async Task<JsonElement> Progress(int chapter)
    {
        if((await Fixture("records")).GetBoolean()){
            for(int i=0;i<60;i++){
                var now=await Fixture("progress");
                if(now.GetArrayLength()>0 && now[now.GetArrayLength()-1].GetProperty("chapter").GetInt32()==chapter)break;
                await Task.Delay(250);
            }
            await Task.Delay(1500);
        }
        return await Fixture("progress");
    }

    internal static int Run(Application app,AssetCatalog assets,string data,string directory,string phase)
    {
        if(Dns.GetHostAddresses("haoduoyu.xyz").Any(ip=>!IPAddress.IsLoopback(ip)))throw new IOException("Fixture not isolated");
        output=directory;
        var profile=FileSystemTrust.PrepareProfile(data);
        main=new OriginalUiWindow(assets,profile,Path.Combine(data,"Recovery"),false){Title="好多鱼工作台"};
        typeof(OriginalUiWindow).GetProperty("LiveWebsite",Members)!.SetValue(main,true);
        typeof(OriginalUiWindow).GetProperty("IsolatedWebsiteFixture",Members)!.SetValue(main,true);
#if WIDGET_ACCEPTANCE
        if(phase.StartsWith("reading-two",StringComparison.Ordinal))
            main.AttachRecorder(new Haoduoyu.OriginalUi.Recorder.WidgetRecorder(data,_=>new SteadyTone(),new System.Net.Http.HttpClient(new NoNetwork())));
        else
#endif
        Run(main,"StartRecorderQueue",data);
        int exit=1;
        main.Loaded+=async(_,_)=>{
            try{
                await main.Ready.WaitAsync(TimeSpan.FromSeconds(90));
                var running=FileVersionInfo.GetVersionInfo(typeof(OriginalUiWindow).Assembly.Location).ProductVersion!.Split('+')[0];
                Check(running==Environment.GetEnvironmentVariable("READING_EXPECT_VERSION"),"跑的是装好的 "+running);
                switch(phase){
                case "reading-before": await Import(); await LeaveRoom(); await Leave(data); break;
                case "reading-back": await Back(data); break;
                case "reading-reopen": await Reopen(data); break;
                case "reading-draft": await DraftText(); break;
                case "reading-bars": await NewLook(); break;
                case "reading-bars-150": await Scaled(NewLook); break;
                case "reading-room": await Rooms(data); break;
                case "reading-room-upgraded": await Upgraded(data); await Rooms(data); break;
                case "reading-quiet": await Quiet(data); break;
                case "reading-quiet-150": await Scaled(()=>Quiet(data)); break;
                case "reading-two": await TwoWidgets(data); break;
                case "reading-two-again": await TwoAgain(data); break;
                default: await Walk(data,phase=="reading-fresh"); break;
                }
                if(phase.StartsWith("reading-room",StringComparison.Ordinal))await CloseWithRoom();
                else await CloseAll(phase!="reading-before");
                exit=0;
            }catch(Exception e){
                Console.Error.WriteLine(e);
                File.WriteAllText(Path.Combine(output,"error.txt"),e.ToString());
                try{
                    var bounds=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                    using var image=new Drawing.Bitmap(bounds.Width,bounds.Height);
                    using(var g=Drawing.Graphics.FromImage(image))g.CopyFromScreen(0,0,0,0,image.Size);
                    image.Save(Path.Combine(output,"error.png"),ImageFormat.Png);
                    if(Widget is not null)Mark("出错时小窗页面 "+await Eval(Page,"document.documentElement.outerHTML.slice(0,3000)"));
                }catch(Exception){}
            }
            app.Shutdown(exit);
        };
        main.Show();app.Run();return exit;
    }

    // 升级前在旧版里把小窗挪到一处、读到一半再收起。3.11.10 还没有小窗。
    const string LeftAt="700,40,1130,660";
    static async Task Leave(string data)
    {
        // 3.12.3 起先把主人遇到的两件事重现出来。
        if(Environment.GetEnvironmentVariable("READING_EXPECT_VERSION")=="3.12.3")await OldWays();
        if(main.GetType().GetProperty("ReadingWidget",Members) is null && main.GetType().GetField("ReadingWidget",Members) is null)return;
        await Hotkey();await Ready();
        await Reach(Page,"document.querySelector('#text h1')?.textContent.includes('雨后小院')","旧版小窗接着读到第二回");
        Moved(Widget!,700,40,430,620);await Task.Delay(500);
        await Eval(Page,"document.querySelector('#viewport').scrollTop=300");await Task.Delay(1500);
        await Eval(Page,BarsScript);
        File.WriteAllText(Path.Combine(data,"line.txt"),(await Eval(Page,"__word()")).ToString());
        Find<Slider>(Widget!).Single().Value=60;await Task.Delay(300);
        await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");
        Check(Stored(data,ReadingPlace).Contains("\"Left\":700") && Stored(data,ReadingPlace).Contains("\"Right\":1130"),"旧版记下了小窗的位置");
    }
    // 装回旧版：新版留下的资料照样能用。
    static async Task Back(string data)
    {
        int opacity;
        using(var saved=JsonDocument.Parse(Stored(data,ReadingPlace)))opacity=saved.RootElement.GetProperty("Opacity").GetInt32();
        await Hotkey();await Ready();
        await Reach(Page,"document.querySelector('#text h1')?.textContent.includes('灯下')","退回旧版，小窗接着第三回");
        Check(Within(WorkArea()) && Find<Slider>(Widget!).Single().Value==opacity,"退回旧版，小窗在屏幕里，透明度还在");
        await Shot("11-back");
        await (Task)Run(main,"ToggleWidgetAsync")!;
        await Until(()=>Get(main,"stickyWindow") is Window {IsVisible:true},"退回旧版，待办挂件打开");
        Check(Shown,"退回旧版，待办挂件和小窗可以同时开");
        ((Window)Get(main,"stickyWindow")!).Close();
        await Until(()=>Get(main,"stickyWindow") is null,"待办挂件关闭");
    }

    static async Task Walk(string data,bool fresh)
    {
        // 主窗口放左边，中间垫一块纯色的窗口，透过小窗看得见它，也用它核对焦点有没有被抢走。
        SetWindowPos(Hwnd(main),IntPtr.Zero,0,0,900,700,0x14);
        if(fresh){await Empty();await Import();}
        var desk=new Window{Title="验收垫板",WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Background=Brushes.Red,ShowInTaskbar=false};
        var typing=new TextBox{Width=200,Height=30,VerticalAlignment=VerticalAlignment.Bottom};desk.Content=typing;
        desk.Show();SetWindowPos(Hwnd(desk),IntPtr.Zero,700,20,640,700,0x14);
        void Focus(){desk.Activate();SetForegroundWindow(Hwnd(desk));typing.Focus();}
        bool Kept()=>GetForegroundWindow()==Hwnd(desk) && desk.IsActive && typing.IsKeyboardFocused;
        try{
            // 1 从书房打开，或升级后直接用快捷键接着读。
            if(fresh){
                main.Activate();SetForegroundWindow(Hwnd(main));
                Around.Activate();await Shot("00-room-entry",Around);
                Check((await Eval(Reading,In("#tune b")+".getBoundingClientRect().height")).GetDouble()<36,"多了「小窗」后，书房原来的钮没有被挤成两行");
                await Click(Reading,In("#reader [data-desktop-reading]"));
                await Ready();
                Check(RoomWindow!.WindowState==WindowState.Minimized && main.IsVisible,"从书房点「小窗」后，书房最小化让开，工作台还在");
                await LeaveRoom();
            }else{
                bool placed=Directory.EnumerateFiles(data,ReadingPlace,SearchOption.AllDirectories).Any();
                Focus();
                await Hotkey();
                Check(Kept(),"快捷键第一次打开小窗，正在打字的窗口仍有焦点");
                await Ready();
                await Task.Delay(800);
                Check(Kept(),"书房载入完，焦点仍没有被抢走");
                if(placed){
                    await Reach(Page,"document.querySelector('#text h1')?.textContent.includes('雨后小院')","接着读到第二回");
                    await Task.Delay(800);
                    Check(Find<Slider>(Widget!).Single().Value==60,"升级后，旧版调的 60% 还在，现在只管背景");
                    Find<Slider>(Widget!).Single().Value=100;
                    Check(Text(Rect(Widget!))==LeftAt,"升级后，小窗还在旧版放的位置，大小没变 "+LeftAt);
                    // 新小窗没有滚动条，正文宽一点，换行会变，所以认字不认像素。
                    await Eval(Page,BarsScript);
                    var now=await Eval(Page,"__word()");
                    using(var then=JsonDocument.Parse(File.ReadAllText(Path.Combine(data,"line.txt")))){
                        Mark("旧版最上面是 "+then.RootElement+"，升级后 "+now+"，滚到 "+await At());
                        Check(now.GetProperty("p").GetInt32()==then.RootElement.GetProperty("p").GetInt32() && Math.Abs(now.GetProperty("k").GetInt32()-then.RootElement.GetProperty("k").GetInt32())<=20,"升级后，停在旧版读到的那一句");
                    }
                    await Eval(Page,"document.querySelector('#viewport').scrollTop=0");await Task.Delay(1200);
                }
            }
            SetWindowPos(Hwnd(desk),IntPtr.Zero,700,20,640,700,0x14);
            SetWindowPos(Hwnd(Widget!),IntPtr.Zero,820,60,420,600,0x14);
            await Reach(Page,"!document.querySelector('#reader').hidden && document.querySelector('#text h1')?.textContent.includes('雨后小院')","接着读到第二回");
            Mark(fresh?"小窗接着读到第二回":"升级后，旧版里导入的书和读到的位置都在，小窗直接接着读");

            // 2 默认只有正文。
            Aside();
            await Reach(Page,"!document.documentElement.hasAttribute('data-reading-tools')","工具收起");
            await Until(()=>!Tools,"顶条收起");
            var quiet=await Eval(Page,"(()=>{const shown=s=>[...document.querySelectorAll(s)].some(e=>e.checkVisibility({opacityProperty:true,visibilityProperty:true}));"+
                "return {bars:shown('#reader .reader-bar'),title:shown('#current'),count:shown('.kicker'),shelf:shown('#library'),cover:shown('.jacket'),text:shown('#text p'),top:document.querySelector('#viewport').getBoundingClientRect().top}})()");
            Mark("默认画面 "+quiet);
            Check(!quiet.GetProperty("bars").GetBoolean() && !quiet.GetProperty("title").GetBoolean() && !quiet.GetProperty("count").GetBoolean() &&
                !quiet.GetProperty("shelf").GetBoolean() && !quiet.GetProperty("cover").GetBoolean() && quiet.GetProperty("text").GetBoolean() && quiet.GetProperty("top").GetDouble()==0,
                "默认只有正文，没有书名、封面、工具栏和计数");
            await Shot("01-body-only");

            // 3 指针靠近上边出现工具，移开就收起，正文不跳动。
            var before=(await Eval(Page,"document.querySelector('#text h1').getBoundingClientRect().top")).GetDouble();
            var origin=View.PointToScreen(new Point(View.ActualWidth/2,18));
            SetCursorPos((int)origin.X,(int)origin.Y);await Task.Delay(80);SetCursorPos((int)origin.X+3,(int)origin.Y+2);
            bool system=true;
            try{await Until(()=>Tools,"指针靠近上边时工具出现",4);}
            catch(IOException){
                system=false;Mark("系统指针没有送到，改用浏览器指针");
                await Send(Page,"Input.dispatchMouseEvent",new{type="mouseMoved",x=150,y=18});
                await Until(()=>Tools,"指针靠近上边时工具出现",4);
            }
            if(system){
                await Shot("02-tools");
                Check((await Eval(Page,"document.querySelector('#text h1').getBoundingClientRect().top")).GetDouble()==before,"工具出现时正文没有移动");
                Aside();
                await Until(()=>!Tools,"移开后工具收起",5);
                var strip=Widget!.PointToScreen(new Point(Widget.ActualWidth/2,14));
                SetCursorPos((int)strip.X,(int)strip.Y);await Task.Delay(60);SetCursorPos((int)strip.X+2,(int)strip.Y);
                await Until(()=>Tools,"指针在顶条上时工具出现",4);
                Aside();
                await Until(()=>!Tools,"离开顶条后工具收起",5);
            }

            // 4 键盘：把焦点交给小窗，Tab 走到工具上就看得见。
            await Hotkey(shift:true);
            await Until(()=>Widget!.IsActive,"Ctrl+Alt+Shift+B 把键盘交给小窗");
            await Reach(Page,"document.hasFocus()","正文有键盘焦点",5);
            await Eval(Page,"document.querySelector('#viewport').focus()");
            await Press(Page,"Tab",9,8);
            await Reach(Page,"document.documentElement.hasAttribute('data-reading-tools') && document.querySelector('#reader>.reader-bar :focus-visible')","Shift+Tab 走到工具上",5);
            Check(Tools,"键盘走到工具上时，工具和顶条都出现");
            await Shot("03-keyboard");
            await Eval(Page,"document.querySelector('#viewport').focus()");
            await Reach(Page,"!document.documentElement.hasAttribute('data-reading-tools')","焦点回正文后工具收起",5);

            // 5 透明度：真的透出后面的窗口。取一处正文左边的空白。
            Focus();SetWindowPos(Hwnd(desk),Hwnd(Widget!),0,0,0,0,0x13);
            var spot=View.PointToScreen(new Point(6,View.ActualHeight/2));
            var solid=Pixel((int)spot.X,(int)spot.Y);
            var slider=Find<Slider>(Widget!).Single();
            slider.Value=60;await Task.Delay(500);
            var clear=Pixel((int)spot.X,(int)spot.Y);
            Mark("空白处颜色 "+solid+" → 60% "+clear);
            Check(Math.Abs(clear.G-solid.G*.6)<14 && Math.Abs(clear.B-solid.B*.6)<14 && clear.R>=solid.R-6,"调到 60% 时透出后面的红色");
            await Shot("04-opacity-60");
            slider.Value=100;await Task.Delay(400);
            var back=Pixel((int)spot.X,(int)spot.Y);
            Check(Math.Abs(back.G-solid.G)<4 && Math.Abs(back.B-solid.B)<4,"调回 100% 后不再透明");
            slider.Value=85;

            // 6 置顶可选，默认不置顶。
            const long topmost=8,toolWindow=0x80,appWindow=0x40000;
            long Style()=>(long)GetWindowLongPtr(Hwnd(Widget!),-20);
            Check((Style()&topmost)==0,"默认不置顶");
            var pin=Find<ToggleButton>(Widget!).Single(b=>b.Content is "置顶");
            pin.IsChecked=true;
            Check((Style()&topmost)!=0 && slider.Value==85,"点「置顶」后真的置顶，透明度还在");
            pin.IsChecked=false;
            Check((Style()&topmost)==0,"可以取消置顶");
            Check((Style()&toolWindow)!=0 && (Style()&appWindow)==0 && !Widget!.ShowInTaskbar,"不进任务栏和 Alt+Tab，那里不会露出正文缩略图");

            // 7 窄到 320×480，工具放得下，正文不横向滚动。还能再矮到两三行，另有一段专门走。
            Widget!.Width=200;Widget.Height=480;await Task.Delay(500);
            Check(Math.Abs(Widget.ActualWidth-320)<1 && Math.Abs(Widget.ActualHeight-480)<1,"最窄停在 320");
            Run(Widget,"TakeFocus");
            await Reach(Page,"document.hasFocus()","窄窗有键盘焦点",5);
            await Eval(Page,"document.querySelector('#reader .reader-bar button').focus({focusVisible:true})");
            await Reach(Page,"document.documentElement.hasAttribute('data-reading-tools')","窄窗工具出现",5);
            var fits=await Eval(Page,"(()=>{const v=document.querySelector('#viewport');return {wide:document.documentElement.scrollWidth-innerWidth,text:v.scrollWidth-v.clientWidth,"+
                "out:[...document.querySelectorAll('#reader .reader-bar .control,#seek')].filter(e=>e.offsetWidth).map(e=>e.getBoundingClientRect()).filter(b=>b.left<-1||b.right>innerWidth+1).length}})()");
            Mark("320×480 "+fits);
            Check(fits.GetProperty("wide").GetInt32()<=0 && fits.GetProperty("text").GetInt32()<=0 && fits.GetProperty("out").GetInt32()==0,"320×480 下正文和工具都在窗内");
            var buttons=Find<ButtonBase>(Widget).Where(b=>b.IsVisible && b.Content is string).Select(b=>b.TransformToAncestor(Widget).TransformBounds(new Rect(b.RenderSize))).OrderBy(b=>b.Left).ToArray();
            Check(buttons[0].Left>=0 && buttons[^1].Right<=Widget.ActualWidth && buttons.Zip(buttons.Skip(1)).All(p=>p.First.Right<=p.Second.Left+.5),"窄窗顶条的钮不重叠、不出界");
            await Shot("05-narrow-320x480");
            await Eval(Page,"document.querySelector('#viewport').focus()");

            // 8 放大只影响小窗。
            double mainRatio=(await Eval(main.Core,"devicePixelRatio")).GetDouble(),ratio=(await Eval(Page,"devicePixelRatio")).GetDouble();
            await Press(Page,"=",187,2);await Task.Delay(500);
            Check((await Eval(Page,"devicePixelRatio")).GetDouble()>ratio+.05 && (await Eval(main.Core,"devicePixelRatio")).GetDouble()==mainRatio,"Ctrl+加号只放大小窗，工作台不变");
            await Press(Page,"0",48,2);await Task.Delay(300);

            // 9 Esc 收起，再打开在原处，读到的地方不变，不抢焦点。
            SetWindowPos(Hwnd(Widget),IntPtr.Zero,870,90,380,560,0x14);await Task.Delay(300);
            await Eval(Page,"document.querySelector('#viewport').scrollTop=260");await Task.Delay(1200);
            var place=Text(Rect(Widget));
            await Press(Page,"Escape",27);
            await Until(()=>!Shown,"Esc 收起");
            await Shot("06-hidden",desk);
            Check(!IsWindowVisible(Hwnd(Widget)) && !Titles().Any(t=>t.Contains(Book) || t.Contains("阅读小窗")),"收起后屏幕上没有小窗，任何窗口标题都没有书名");
            Check((await Eval(Page,"document.visibilityState")).GetString()=="hidden","收起后页面知道自己看不见，正文已盖住");
            Focus();
            await Hotkey();
            await Ready();
            await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking","重新核对登录");
            Check(Text(Rect(Widget))==place,"再打开在原来的位置和大小 "+place);
            Check(Math.Abs((await Eval(Page,"document.querySelector('#viewport').scrollTop")).GetDouble()-260)<3,"还在刚才读到的那一行");
            Check(Kept(),"恢复时没有抢焦点");

            // 10 选字问小书童，回答在小窗里看。Esc 连书童一起收，再打开还在。
            if(fresh){await Companion();await Recent();await SharedRoom();}

            // 11 进度：小窗里翻到第三回，工作台的书房接着是第三回。
            await Eval(Page,"document.querySelector('#next').click()");
            await Reach(Page,"document.querySelector('#text h1')?.textContent.includes('灯下')","翻到第三回");
            await Task.Delay(1500);
            await Press(Page,"Escape",27);
            await Until(()=>!Shown,"收起");
            var saved=await Progress(2);
            Check(saved.GetArrayLength()>0 && saved[saved.GetArrayLength()-1].GetProperty("chapter").GetInt32()==2,"网站收到小窗的进度");
            await OpenRoom();
            await Until(()=>Widget is null,"打开书房后，收着的小窗让位",5);
            await Resume();
            await Reach(Reading,In("#text h1")+"?.textContent.includes('灯下')","工作台书房接着第三回");
            Mark("通过 工作台书房和小窗是同一份进度");
            await LeaveRoom();

            // 12 站外链接交给系统浏览器，小窗不离开书房。
            Focus();await Hotkey();await Ready();
            await Reach(Page,"document.querySelector('#text h1')?.textContent.includes('灯下')","小窗接着第三回");
            var external=new List<string>();
            var asked=Widget!.GetType().GetEvent("ExternalRequested",Members)!;
            asked.GetAddMethod(true)!.Invoke(Widget,new object[]{(Action<string>)external.Add});
            await Eval(Page,"(()=>{for(const blank of [true,false]){const a=document.createElement('a');a.href='https://weread.qq.com/web/reader/synthetic'+(blank?'1':'2');if(blank)a.target='_blank';"+
                "a.textContent='微信读书';a.id='away'+(blank?1:2);a.style.cssText='position:fixed;z-index:9;left:40px;background:#fff;top:'+(blank?160:200)+'px';document.body.append(a)}})()");
            await Click(Page,"document.querySelector('#away1')");await Until(()=>external.Count==1,"新窗口链接交出去",8);
            await Click(Page,"document.querySelector('#away2')");await Until(()=>external.Count==2,"同页链接交出去",8);
            Check(external.All(u=>u.StartsWith("https://weread.qq.com/web/reader/synthetic",StringComparison.Ordinal)) && Page.Source.StartsWith("https://haoduoyu.xyz/reading/",StringComparison.Ordinal),"微信读书链接走系统浏览器，小窗仍在书房");
            foreach(var process in Process.GetProcessesByName("msedge"))try{process.Kill();}catch(Exception){}
            await Task.Delay(5500); // 等「刚点过」失效，这次是页面自己跳
            await Eval(Page,"location.href='https://example.com/'");await Task.Delay(700);
            Check(external.Count==2 && Page.Source.StartsWith("https://haoduoyu.xyz/reading/",StringComparison.Ordinal),"页面自己跳站外会被拦下");
            await Eval(Page,"document.querySelectorAll('#away1,#away2').forEach(e=>e.remove())");

            // 13 关主窗口时保留挂件：小窗接着读，托盘在。
            Run(main,"DesktopSetting","keepWidget/true");
            main.Close();
            await Until(()=>!main.IsVisible,"主窗口收起");
            var tray=(System.Windows.Forms.NotifyIcon)Get(main,"tray")!;
            Check(Shown && tray.Visible,"保留挂件时关掉主窗口，小窗还在，托盘有图标");
            await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");
            Check(tray.Visible,"小窗收起后，托盘图标仍能找回来");
            await Hotkey();await Ready();
            Run(main,"ShowWorkspace");
            await Until(()=>!tray.Visible,"主窗口回来后托盘恢复原设置");
            Run(main,"DesktopSetting","keepWidget/false");

            // 14 待办碎碎念挂件照旧，两个互不影响。
            await (Task)Run(main,"ToggleWidgetAsync")!;
            await Until(()=>Get(main,"stickyWindow") is Window {IsVisible:true},"待办挂件打开");
            var sticky=(Window)Get(main,"stickyWindow")!;
            Check(sticky.ActualWidth==336 && sticky.ActualHeight==448 && Shown,"待办挂件大小没变，可以和小窗同时开");
            sticky.Close();await Until(()=>Get(main,"stickyWindow") is null,"待办挂件关闭");
            Check(Shown && main.IsVisible,"关掉待办挂件不影响小窗和主窗口");

            // 15 返回书架，再从书房自己的「工作台」回去。
            await Eval(Page,"document.querySelector('#back').click()");
            await Reach(Page,"!document.querySelector('#library').hidden","回到书架");
            Aside();await Shot("08-shelf");
            desk.Activate();
            await Click(Page,"document.querySelector('#return-home')");
            await Until(()=>main.IsActive,"工作台到前面",8);
            await Task.Delay(1300);
            Check(Shown,"在小窗里点「工作台」，工作台到前面，小窗还在");
            Run(main,"CloseReading");

            // 16 退出登录时立刻关掉小窗。
            await Hotkey();await Ready();
            await Eval(main.Core,"fetch('/api/v1/auth/logout',{method:'POST'}).catch(()=>{})");
            await Until(()=>Widget is null,"退出登录后小窗立刻关掉",5);
            await Until(()=>(bool)Get(main,"websiteReady")!,"合成登录仍有效，工作台恢复",45);
            await Hotkey();await Ready();
            SetWindowPos(Hwnd(Widget!),IntPtr.Zero,790,70,400,580,0x14);await Task.Delay(300);
        }finally{desk.Close();}
    }
    static IEnumerable<Window> app_windows()=>Application.Current.Windows.OfType<Window>();

    static async Task<bool> OneShelf()=>(await Eval(Page,"!!document.querySelector('#record')")).GetBoolean();
    static async Task GoHome(){
        if((await Eval(Page,"!document.querySelector('#reader').hidden")).GetBoolean()){
            await Eval(Page,"document.querySelector('#back').click()");
            await Reach(Page,"!document.querySelector('#library').hidden","回到书架");
        }
        await Click(Page,"document.querySelector('#return-home')");
        await Until(()=>main.IsActive,"工作台到前面",8);
        await Task.Delay(1300);
        Run(main,"CloseReading"); // 从头再开一个
    }

    // 还没有在读的书：停在书架上。新书架那版再点开一本只有划线的书，走完它自己的记录页。
    static async Task Empty()
    {
        await Hotkey();await Ready();
        SetWindowPos(Hwnd(Widget!),IntPtr.Zero,820,60,420,600,0x14);
        Check((await Eval(Page,"!document.querySelector('#library').hidden && document.querySelector('#reader').hidden && !document.querySelector('#resume button')")).GetBoolean(),"没有在读的书时停在书架，不乱开书");
        Aside();await Shot("00a-empty-shelf");
        if(await OneShelf()){
            await Reach(Page,"document.querySelector('.open[aria-label=\"看《合成划线书》的划线\"]')","只有划线的书在书架上");
            Check((await Eval(Page,"document.querySelector('#record').hidden")).GetBoolean(),"只有划线的书不会被当成正文自动打开");
            await Click(Page,"document.querySelector('.open[aria-label=\"看《合成划线书》的划线\"]')");
            await Reach(Page,"!document.querySelector('#record').hidden && document.querySelector('#reader').hidden && document.querySelector('.record-quote')","划线页打开");
            await Shot("00b-record");
            var external=new List<string>();
            Widget!.GetType().GetEvent("ExternalRequested",Members)!.GetAddMethod(true)!.Invoke(Widget,new object[]{(Action<string>)external.Add});
            await Click(Page,"document.querySelector('#record-view a[target=_blank]')");
            await Until(()=>external.Count==1,"「继续读」交给系统浏览器",8);
            Check(external[0]=="https://weread.qq.com/web/reader/synthetic" && Page.Source.StartsWith("https://haoduoyu.xyz/reading/",StringComparison.Ordinal),"划线页的「继续读」走系统浏览器，小窗仍在书房");
            await Task.Delay(1500);
            foreach(var process in Process.GetProcessesByName("msedge"))try{process.Kill();}catch(Exception){}
            await Click(Page,"document.querySelector('.record-quote')");
            await Click(Page,"document.querySelector('.pick-menu:not([hidden]) [data-act=ask]')");
            await Reach(Page,"document.querySelector('.tutor:not([hidden]) .answer-text')?.textContent.includes('合成回答')","划线页里也能问书童",30);
            await Press(Page,"Escape",27);
            await Until(()=>!Shown,"Esc 收起划线页和书童");
            await Hotkey();await Ready();
            await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking","重新核对登录");
            Check((await Eval(Page,"!document.querySelector('#record').hidden && !!document.querySelector('.tutor:not([hidden]) .answer-text')")).GetBoolean(),"再打开时还在划线页，书童也在");
            await Click(Page,"document.querySelector('.tutor:not([hidden]) header .control')");
            await Reach(Page,"!document.querySelector('.tutor:not([hidden])')","书童关闭");
            await Click(Page,"document.querySelector('#record-back')");
            await Reach(Page,"document.querySelector('#record').hidden && !document.querySelector('#library').hidden","从划线页回到书架");
        }
        await GoHome();
    }

    // 最近在读的那本只有划线，连书名都和有正文的一样：小窗仍接着读有正文的那本，划线页留给本人点。
    static async Task Recent()
    {
        if(!await OneShelf())return;
        foreach(var title in new[]{"合成划线书",Book,""}){
            await Eval(Page,"fetch('/__fixture/record"+(title==""?"":"?reading=1&title="+Uri.EscapeDataString(title))+"').then(r=>r.ok)");
            await GoHome();
            await Hotkey();await Ready();
            await Reach(Page,"!document.querySelector('#reader').hidden && document.querySelector('#text h1')?.textContent.includes('雨后小院')","接着读有正文的书");
            var first=(await Eval(Page,"document.querySelector('#record').hidden && document.querySelector('#books .open').getAttribute('aria-label')")).ToString();
            if(title==""){Check(first=="阅读《"+Book+"》","恢复后排在最前的是有正文的书");continue;}
            Check(first=="看《"+title+"》的划线","最近在读的是只有划线的《"+title+"》，小窗仍打开有正文的那本");
            if(title!=Book)continue;
            await Eval(Page,"document.querySelector('#back').click()");
            await Reach(Page,"!document.querySelector('#library').hidden","回到书架");
            await Click(Page,"document.querySelector('.open[aria-label^=\"看《\"]')");
            await Reach(Page,"!document.querySelector('#record').hidden && document.querySelector('#reader').hidden","同名的划线页");
            Mark("通过 同名的两张卡都在，自己点划线那张仍能看划线");
            await Eval(Page,"document.querySelector('#record-back').click()");
            await Reach(Page,"!document.querySelector('#library').hidden","从划线页回到书架");
        }
    }

    // 工作台书房开着弹层时不动它。之后在工作台里往下读，再打开小窗要接新的位置，不能回到旧的那页。
    static async Task SharedRoom()
    {
        foreach(var (open,dialog,turn,chapter) in new[]{("#toc","#panel[open]","#next","灯下"),("#reader-notes,#reader-companion","dialog.companion[open]","#prev","雨后小院")}){
            await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");
            await OpenRoom();
            await Resume();
            await Reach(Reading,In("#text h1"),"工作台打开正文");
            await Task.Delay(300);
            await Eval(Reading,In(open)+".click()");
            await Reach(Reading,In(dialog),"工作台打开弹层");
            await Hotkey();await Ready();
            Check((await Eval(Reading,"!!"+In(dialog))).GetBoolean(),"打开小窗时，工作台里开着的 "+dialog+" 没被关掉");
            await Reach(Page,"!document.querySelector('#reader').hidden && document.querySelector('#text h1')","小窗也打开正文");
            await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");
            await Back();
            await Task.Delay(300);
            // 笔记里有没保存的草稿时，网站会先问一句。
            var asked=(await Eval(Reading,"(()=>{const b=[..."+Room+".querySelectorAll('button')].find(b=>b.textContent==='保留草稿并关闭');b?.click();return !!b})()")).GetBoolean();
            await Reach(Reading,"!"+In(dialog),"弹层关闭");
            if(asked)Check((await Eval(Reading,"Object.keys(localStorage).some(k=>k.startsWith('hdy-reader-draft:'))")).GetBoolean(),"没保存的笔记草稿还在");
            Around.Activate();await Press(Reading,turn=="#next"?"ArrowRight":"ArrowLeft",turn=="#next"?39:37); // 真的按键，和本人翻页一样
            await Reach(Reading,In("#text h1")+"?.textContent.includes('"+chapter+"')","工作台接着读");
            await Task.Delay(1500);
            await LeaveRoom();
            await Hotkey();await Ready();
            await Reach(Page,"document.querySelector('#text h1')?.textContent.includes('"+chapter+"')","小窗接上工作台的新位置",8);
            await Task.Delay(1500);
            var saved=await Progress(turn=="#next"?2:1);
            Check(saved.GetArrayLength()>0 && saved[saved.GetArrayLength()-1].GetProperty("chapter").GetInt32()==(turn=="#next"?2:1),"工作台新读到的「"+chapter+"」没有被小窗的旧位置盖掉");
        }
    }

    // 草稿正文：真的打字，点网站自己的「保留草稿并关闭」，再打开时逐字比对。小窗和工作台的书房各核对一次。
    static async Task DraftText()
    {
        const string text="合成草稿：雨停了，檐下还有灯。\n第二行  留两个空格，標點「」——🌧";
        const string small="document";
        string All(string root,string selector)=>"[..."+root+".querySelectorAll("+JsonSerializer.Serialize(selector)+")]";
        string Named(string root,string name)=>All(root,"dialog.companion[open] button")+".find(b=>b.textContent==='"+name+"')";
        string Box(string root)=>All(root,"dialog.companion[open] label")+".find(l=>/^我的(感悟|想法)/.test(l.textContent))?.querySelector('textarea')";
        async Task<string> Fields(CoreWebView2 core,string root)=>(await Eval(core,"JSON.stringify("+All(root,"dialog.companion[open] textarea")+".map(t=>[t.closest('label')?.firstChild.textContent,t.value]))")).GetString()!;
        async Task Keep(CoreWebView2 core,string root)
        {
            await Click(core,Named(root,"关闭"));
            await Reach(core,Named(root,"保留草稿并关闭"),"网站先问一句",5);
            await Click(core,Named(root,"保留草稿并关闭"));
            await Reach(core,"!"+root+".querySelector('dialog.companion[open]') && !"+root+".querySelector('dialog.companion textarea')","面板关闭，编辑框也清掉了",5);
        }
        async Task Again(CoreWebView2 core,string root,bool side)
        {
            await Eval(core,root+".querySelector('"+(side?"#reader-notes":"#reader-companion")+"').click()");
            if(side){
                await Reach(core,All(root,"dialog.companion[open] button")+".some(b=>b.textContent.startsWith('继续草稿'))","笔记里有「继续草稿」");
                await Click(core,All(root,"dialog.companion[open] button")+".find(b=>b.textContent.startsWith('继续草稿'))");
            }
            await Reach(core,Box(root),"草稿重新打开");
        }
        async Task Same(CoreWebView2 core,string root,string expected,string where)
        {
            var now=await Fields(core,root);
            Mark(where+" "+now);
            Check((await Eval(core,Box(root)+".value")).GetString()==text && now==expected,where+"：草稿和原文逐字一致");
        }

        await Import();
        Around.Activate();
        await Click(Reading,In("#reader [data-desktop-reading]"));
        await Ready();
        await Reach(Page,"!document.querySelector('#reader').hidden && document.querySelector('#text h1')?.textContent.includes('雨后小院')","小窗打开正文");
        bool side=(await Eval(Page,"!document.querySelector('#reader-companion')")).GetBoolean();
        await Click(Page,"document.querySelector('#text p')",2);
        if(side){
            await Reach(Page,"document.querySelector('.pick-menu:not([hidden]) [data-act=think]')","选字后弹出菜单",6);
            await Click(Page,"document.querySelector('.pick-menu:not([hidden]) [data-act=think]')");
        }else{
            await Reach(Page,"!getSelection().isCollapsed && document.documentElement.hasAttribute('data-reading-tools')","选字后出现「小书童」",6);
            await Click(Page,"document.querySelector('#reader-companion')");
        }
        await Reach(Page,Box(small),"打开写想法");
        await Task.Delay(300);
        await Eval(Page,Box(small)+".focus()");
        await Send(Page,"Input.insertText",new{text});
        await Reach(Page,Box(small)+".value.length>0","打上字",5);
        var expected=await Fields(Page,small);
        Check((await Eval(Page,Box(small)+".value")).GetString()==text,"关掉前就是这段合成原文");
        await Keep(Page,small);
        await Again(Page,small,side);
        await Same(Page,small,expected,"小窗点「保留草稿并关闭」后再打开");
        await Shot("draft-widget");
        await Keep(Page,small);
        await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");

        await OpenRoom();
        await Resume();
        await Reach(Reading,In("#text h1"),"工作台打开正文");
        await Task.Delay(300);
        await Again(Reading,Room,side);
        await Same(Reading,Room,expected,"工作台书房打开同一份草稿");
        // 和共用书房那一段一样，从返回键进到网站的确认。
        await Back();
        await Reach(Reading,Named(Room,"保留草稿并关闭"),"返回时网站先问一句",5);
        await Click(Reading,Named(Room,"保留草稿并关闭"));
        await Reach(Reading,"!"+In("dialog.companion[open]"),"工作台面板关闭",5);
        await Again(Reading,Room,side);
        await Same(Reading,Room,expected,"工作台点「保留草稿并关闭」后再打开");
        await Shot("draft-room",Around);
        await Keep(Reading,Room);
        await LeaveRoom();
    }

    static async Task Companion()
    {
        await Eval(Page,"document.querySelector('#viewport').scrollTop=0");
        await Until(()=>!Tools,"工具收起",5);
        // 真的双击选中一个词。
        await Click(Page,"document.querySelector('#text p')",2);
        // 新书架那版选字后自己弹菜单，书童从侧边或底部升起；线上这版要点工具栏里的「小书童」。
        if((await Eval(Page,"!document.querySelector('#reader-companion')")).GetBoolean()){await Tutor();return;}
        await Reach(Page,"!getSelection().isCollapsed && document.documentElement.hasAttribute('data-reading-tools')","选字后出现「小书童」",6);
        var picked=(await Eval(Page,"String(getSelection())")).GetString();
        await Shot("07a-selected");
        await Click(Page,"document.querySelector('#reader-companion')");
        await Reach(Page,"document.querySelector('dialog.companion[open] textarea')","小书童打开");
        Check((await Eval(Page,"document.querySelector('dialog.companion textarea').value")).GetString()==picked,"小书童拿到选中的字「"+picked+"」");
        await Eval(Page,"[...document.querySelectorAll('.companion-actions button')].find(b=>b.textContent==='提问').click()");
        await Reach(Page,"document.querySelector('.companion-ask select')?.value","选好直连模型");
        await Eval(Page,"(()=>{const t=document.querySelector('.companion-ask textarea');t.value='这句是什么意思？';t.dispatchEvent(new Event('input',{bubbles:true}))})()");
        await Click(Page,"[...document.querySelectorAll('.companion-ask button')].find(b=>b.textContent==='发送问题')");
        await Reach(Page,"document.querySelector('.companion-answer')?.textContent.includes('合成回答')","回答出现在小窗里",30);
        await Shot("07b-answer");
        await Press(Page,"Escape",27);
        await Until(()=>!Shown,"Esc 连书童一起收起");
        await Hotkey();await Ready();
        await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking","重新核对登录");
        Check((await Eval(Page,"document.querySelector('dialog.companion').open && document.querySelector('.companion-answer').textContent.includes('合成回答')")).GetBoolean(),"再打开时书童和回答都还在");
        await Eval(Page,"[...document.querySelectorAll('.companion header button')].find(b=>b.textContent==='关闭').click()");
        await Task.Delay(200);
        await Eval(Page,"[...document.querySelectorAll('.companion-confirm button')].find(b=>b.textContent==='保留草稿并关闭')?.click()");
        await Reach(Page,"!document.querySelector('dialog.companion').open","书童关闭");
    }

    // 小书童里那句引文：网站 348 起是 .tutor-quote，之前是面板正文里的 blockquote。两种都要和选中的字一字不差。
    const string Quote="document.querySelector('.tutor:not([hidden]) :is(.tutor-quote,.tutor-body>blockquote)')";

    static async Task Tutor()
    {
        await Reach(Page,"!getSelection().isCollapsed && document.querySelector('.pick-menu:not([hidden]) [data-act=ask]')","选字后弹出菜单",6);
        var picked=(await Eval(Page,"String(getSelection())")).GetString();
        Check((await Eval(Page,"(()=>{const b=document.querySelector('.pick-menu:not([hidden])').getBoundingClientRect();return b.left>=0&&b.right<=innerWidth&&b.top>=0&&b.bottom<=innerHeight})()")).GetBoolean(),"选字菜单整条都在小窗里");
        await Shot("07a-selected");
        await Click(Page,"document.querySelector('.pick-menu:not([hidden]) [data-act=ask]')");
        await Reach(Page,Quote,"小书童打开");
        Check((await Eval(Page,Quote+".textContent")).GetString()==picked,"小书童拿到选中的字「"+picked+"」");
        await Reach(Page,"document.querySelector('.tutor:not([hidden]) .answer-text')?.textContent.includes('合成回答')","回答出现在小窗里",30);
        Aside();
        await Shot("07b-answer");
        await Press(Page,"Escape",27);
        await Until(()=>!Shown,"Esc 连书童一起收起");
        await Hotkey();await Ready();
        await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking","重新核对登录");
        Check((await Eval(Page,"!!document.querySelector('.tutor:not([hidden]) .answer-text')?.textContent.includes('合成回答')")).GetBoolean(),"再打开时书童和回答都还在");
        await Click(Page,"document.querySelector('.tutor:not([hidden]) header .control')");
        await Reach(Page,"!document.querySelector('.tutor:not([hidden])')","书童关闭");
    }

    // ---- 网站 348 的新阅读页：两条栏会自己收放，目录、书签、划线在一个面板里，宽窗右边另有一列圆按钮 ----
    // 真正画在屏幕上的样子：不透明度、露出多高（算上挪出窗外和裁掉的）、本来多高。
    const string BarsScript="""
        window.__seen=()=>{
          const reader=document.querySelector('#reader');
          const one=bar=>{
            const style=getComputedStyle(bar),box=bar.getBoundingClientRect(),clip=/^inset\(calc\(100% - ([\d.]+)px\)/.exec(style.clipPath);
            const top=Math.max(0,box.top,clip?box.bottom-clip[1]:0),bottom=Math.min(innerHeight,box.bottom);
            return {opacity:+(+style.opacity).toFixed(2),height:Math.max(0,Math.round(bottom-top)),full:Math.round(box.height)};
          };
          return {bars:reader.dataset.bars||'',tools:document.documentElement.hasAttribute('data-reading-tools'),
            head:one(reader.querySelector('.reader-bar')),foot:one(reader.querySelector('.pager')),top:document.querySelector('#viewport').scrollTop};
        };
        // 露在最上面的第一个整字：第几段第几个字，离上边多远。换字号、开关书童以后还认得出是不是同一处。
        window.__letter=(p,k)=>{
          const node=document.querySelectorAll('#text p')[p].firstChild,range=document.createRange();
          range.setStart(node,k);range.setEnd(node,k+1);
          return range.getClientRects()[0].top-document.querySelector('#viewport').getBoundingClientRect().top;
        };
        // 段首的字按整段的上沿量：字号一变，字在行里的高低也跟着变，段的上沿才说得清有没有挪。
        window.__place=(p,k)=>k?__letter(p,k):document.querySelectorAll('#text p')[p].getBoundingClientRect().top-document.querySelector('#viewport').getBoundingClientRect().top;
        window.__word=()=>{
          const all=[...document.querySelectorAll('#text p')],edge=document.querySelector('#viewport').getBoundingClientRect().top;
          for(let p=0;p<all.length;p++)if(all[p].getBoundingClientRect().bottom>edge)
            for(let k=0;k<all[p].textContent.length;k++)if(__letter(p,k)>=-1)return {p,k,y:__place(p,k)};
          return null;
        };
        window.__watch=()=>{
          const seen=window.__flashes=[];
          window.__looked=0;
          (function look(){
            if(window.__flashes!==seen)return;
            window.__looked++;
            const now=__seen();
            if(!now.tools)for(const bar of ['head','foot'])if(now[bar].opacity>.02 && now[bar].height>1)seen.push({bar,at:Math.round(performance.now()),...now[bar]});
            requestAnimationFrame(look);
          })();
        };
        true
        """;
    static async Task<JsonElement> Bars()=>await Eval(Page,"__seen()");
    static bool Drawn(JsonElement bar)=>bar.GetProperty("opacity").GetDouble()>.02 && bar.GetProperty("height").GetInt32()>1;
    static bool Whole(JsonElement bar)=>bar.GetProperty("opacity").GetDouble()>.98 && bar.GetProperty("height").GetInt32()>=bar.GetProperty("full").GetInt32()-1;
    static async Task<double> At()=>(await Eval(Page,"document.querySelector('#viewport').scrollTop")).GetDouble();
    // 不拦住验收、但要报给主人定的样子问题，单独记一份。
    static void Note(bool ok,string what){
        Mark((ok?"通过 ":"问题 没有做到：")+what);
        if(!ok)File.AppendAllText(Path.Combine(output,"issues.txt"),"没有做到："+what+Environment.NewLine);
    }
    // 要靠网站改的几处。修好的网站用 READING_SITE_FITS=1 跑，做不到就算失败；还没修的旧网站只记下来。
    static readonly bool Fits=Environment.GetEnvironmentVariable("READING_SITE_FITS")=="1";
    static void Site(bool ok,string what){if(Fits)Check(ok,what);else Note(ok,what);}
    static async Task Hover(double x,double y){
        var spot=View.PointToScreen(new Point(x,y));
        SetCursorPos((int)spot.X-2,(int)spot.Y);await Task.Delay(50);SetCursorPos((int)spot.X,(int)spot.Y);
        // 托管机器有时收不到系统指针，浏览器里再走一次同一处。
        await Send(Page,"Input.dispatchMouseEvent",new{type="mouseMoved",x,y});
        await Task.Delay(60);
    }
    static async Task Wheel(double by,int times){
        double x=View.ActualWidth/2,y=View.ActualHeight/2;
        for(int i=0;i<times;i++){await Send(Page,"Input.dispatchMouseEvent",new{type="mouseWheel",x,y,deltaX=0,deltaY=by});await Task.Delay(90);}
        await Task.Delay(400);
    }
    static async Task Rested(){
        Aside();
        await Send(Page,"Input.dispatchMouseEvent",new{type="mouseMoved",x=View.ActualWidth/2,y=View.ActualHeight/2});
        await Reach(Page,"!document.documentElement.hasAttribute('data-reading-tools')","工具收起",8);
        await Until(()=>!Tools,"顶条收起",5);
        await Task.Delay(300);
    }
    static async Task Called(string how){
        await Hover(View.ActualWidth/2,18);
        await Reach(Page,"document.documentElement.hasAttribute('data-reading-tools')",how,5);
        await Task.Delay(300);
    }
    static async Task Folded(){
        await Wheel(100,3);
        await Reach(Page,"document.querySelector('#reader').dataset.bars==='off'","往下读时网站收起两条栏",5);
    }
    static async Task<JsonElement> Watched(Func<Task> act){
        await Eval(Page,"__watch(),true");
        await act();
        await Task.Delay(500);
        var found=await Eval(Page,"(()=>{const f=__flashes;window.__flashes=null;return {looked:__looked,frames:f.length,ms:f.length?f.at(-1).at-f[0].at:0,peak:Math.max(0,...f.map(x=>x.opacity)),bars:[...new Set(f.map(x=>x.bar))].join()}})()");
        Check(found.GetProperty("looked").GetInt32()>15,"这段时间里确实一帧一帧看了 "+found.GetProperty("looked")+" 次");
        return found;
    }
    // 在露出来的正文里挑一段，low 取靠下的，双击选一个词，问书童，答完再关。turn 是关之前本人先往下翻一点，back 是翻完又翻回同一处。
    static async Task<(double before,double open,double closed)> AskAndClose(bool low,string shot,bool turn=false,bool back=false,Func<Task>? during=null)
    {
        await Eval(Page,"(()=>{document.querySelector('[data-spot]')?.removeAttribute('data-spot');const all=[...document.querySelectorAll('#text p')].filter(p=>{const b=p.getClientRects()[0],q=p.getBoundingClientRect();return b.top>90&&q.bottom<innerHeight-70});"+
            "all.at("+(low?"-1":"0")+").dataset.spot=''})()");
        double before=await At();
        await Click(Page,"document.querySelector('[data-spot]')",2);
        await Reach(Page,"!getSelection().isCollapsed && document.querySelector('.pick-menu:not([hidden]) [data-act=ask]')","选字后弹出菜单",6);
        var picked=(await Eval(Page,"String(getSelection())")).GetString();
        Check(await At()==before,"选字时正文没动");
        await Click(Page,"document.querySelector('.pick-menu:not([hidden]) [data-act=ask]')");
        await Reach(Page,Quote,"小书童打开");
        Check((await Eval(Page,Quote+".textContent")).GetString()==picked,"小书童拿到选中的字「"+picked+"」");
        await Task.Delay(500);
        double open=await At();
        await Reach(Page,"document.querySelector('.tutor:not([hidden]) .answer-text')?.textContent.includes('只供走查')","回答写完",30);
        Check(await At()==open,"回答边写边出时正文没动");
        Check((await Eval(Page,"(()=>{const p=[...CSS.highlights.get('hdy-pick')][0].getBoundingClientRect(),t=document.querySelector('.tutor').getBoundingClientRect();return p.top>=0&&(t.width<innerWidth?p.right<=t.left+1&&p.bottom<=innerHeight:p.bottom<=t.top+1)})()")).GetBoolean(),"问的那几个字没有被书童挡住");
        var bars=await Bars();
        Check(!Drawn(bars.GetProperty("head")) && !Drawn(bars.GetProperty("foot")),"书童开着时两条栏仍收着");
        await Shot(shot);
        if(turn){
            // 书童占着下半边，滚轮要转在上面露着的正文上。
            async Task Turn(int by){await Send(Page,"Input.dispatchMouseEvent",new{type="mouseWheel",x=View.ActualWidth/2,y=90,deltaX=0,deltaY=by});await Task.Delay(500);}
            await Turn(40);
            double turned=await At();
            Check(turned>open,"书童开着时自己往下翻，正文动了 "+open+" → "+turned);
            if(back){await Turn(-40);Check(await At()==open,"又翻回同一处 "+open);}
            else open=turned;
        }
        if(during is not null){await during();open=await At();}
        await Click(Page,"document.querySelector('.tutor:not([hidden]) header .control')");
        await Reach(Page,"!document.querySelector('.tutor:not([hidden])')","书童关闭");
        await Task.Delay(500);
        double closed=await At();
        Mark((low?"靠下":"靠上")+"的一段"+(back?"，翻走又翻回来":turn?"，中途翻动过":"")+"：提问前 "+before+"，书童开着 "+open+"，关掉后 "+closed);
        return (before,open,closed);
    }

    // 按 100% 写的位置和大小，放到系统缩放以后的屏幕上，整个留在工作区里。
    static double factor=1;
    static void Put(Window window,int x,int y,int width,int height)
    {
        int left=x,top=y;
        if(factor>1){
            var area=System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            width=Math.Min((int)Math.Round(width*factor),area.Width);height=Math.Min((int)Math.Round(height*factor),area.Height);
            left=Math.Min((int)Math.Round(x*factor),area.Right-width);top=Math.Min((int)Math.Round(y*factor),area.Bottom-height);
        }
        SetWindowPos(Hwnd(window),IntPtr.Zero,left,top,width,height,0x14);
    }
    // 测试机的小屏最多给到 125%。换成 1920×1080 再开 150%，同样的步子整个走一遍。
    static async Task Scaled(Func<Task> walk)
    {
        var restore=RunnerDisplay.TrySize(System.Windows.Forms.Screen.PrimaryScreen!.DeviceName,1920,1080)??throw new IOException("测试机给不到 1920×1080");
        try{
            await Task.Delay(800);
            await RunnerDisplay.SetScale(150);
            for(int i=0;i<50 && GetDpiForWindow(Hwnd(main))!=144;i++){
                if(i==25){Mark("系统还没换缩放，再请求一次");await RunnerDisplay.SetScale(150);}
                await Task.Delay(200);
            }
            Check(GetDpiForWindow(Hwnd(main))==144,"系统缩放真的是 150%");
            await Task.Delay(1500);
            factor=1.5;
            await walk();
        }catch(Exception){
            var bounds=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
            using var image=new Drawing.Bitmap(bounds.Width,bounds.Height);
            using(var g=Drawing.Graphics.FromImage(image))g.CopyFromScreen(0,0,0,0,image.Size);
            image.Save(Path.Combine(output,"error-150.png"),ImageFormat.Png);
            throw;
        }finally{factor=1;await RunnerDisplay.SetScale(100);restore();await Task.Delay(1500);}
    }

    static async Task<double> Letter(JsonElement word)=>(await Eval(Page,"__place("+word.GetProperty("p")+","+word.GetProperty("k")+")")).GetDouble();
    static async Task Size(string name,int pixels=0)
    {
        const string row="[...document.querySelectorAll('#panel .option-row')].find(r=>r.firstElementChild.textContent==='字号')";
        await Called("工具出现");
        await Click(Page,"document.querySelector('#tune')");
        await Reach(Page,"document.querySelector('#panel').open && "+row,"阅读设置打开",5);
        string choice="[..."+row+".querySelectorAll('button')].find(b=>b.textContent==='"+name+"')";
        await Click(Page,choice);
        await Reach(Page,choice+".getAttribute('aria-pressed')==='true'"+(pixels>0?" && document.querySelector('#text').style.getPropertyValue('--size')==='"+pixels+"px'":""),"字号换成"+name,5);
        await Click(Page,"document.querySelector('#close')");
        await Reach(Page,"!document.querySelector('#panel').open","设置关上",5);
        await Rested();
    }
    static Task<JsonElement> SizeNow()=>Eval(Page,"document.querySelector('#text').style.getPropertyValue('--size')");
    // 换字号以后眼前还是那几句，收起再开、关掉小窗重开也一样。开着书童时换也不丢地方。
    static async Task Sizes()
    {
        await Eval(Page,"document.querySelector('#viewport').scrollTop=600");await Task.Delay(1200);await Rested();
        var word=await Eval(Page,"__word()");
        await Size("28",28);
        double drift=await Letter(word)-word.GetProperty("y").GetDouble();
        Mark("换大字号，最上面那个字 "+word+" 挪了 "+drift+" 像素");
        // 换的时候顶栏压着最上面一行，网站按栏下面那个字对，它上面的字会多占一行的高。
        Check(Math.Abs(drift)<=60,"换大字号，眼前还是刚才那几句");
        await Shot("20b-size-28");
        await Task.Delay(1200);
        double held=await At();
        word=await Eval(Page,"__word()");
        await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");
        await Hotkey();await Ready();
        await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking","重新核对登录");
        Check(Math.Abs(await At()-held)<=1 && (await SizeNow()).GetString()=="28px","换过字号，收起再开还是大字，在原处");
        await GoHome();
        await Hotkey();await Ready();
        await Reach(Page,"!document.querySelector('#reader').hidden && document.querySelector('#text h1')?.textContent.includes('雨后小院')","关掉小窗重开，接着第二回");
        await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking","重新核对登录");
        await Send(Page,"Emulation.setEmulatedMedia",new{features=new[]{new{name="prefers-reduced-motion",value="no-preference"}}});
        await Eval(Page,BarsScript);
        await Task.Delay(1200);
        double again=await Letter(word)-word.GetProperty("y").GetDouble();
        Mark("关掉小窗重开，最上面那个字挪了 "+again+" 像素，字号 "+await SizeNow());
        Check(Math.Abs(again)<=28 && (await SizeNow()).GetString()=="28px","换过字号，关掉小窗重开还是大字，停在刚才那几句");
        await Shot("20c-size-reopened");
        await Size("默认");
        // 开着书童换字号是网站 350 才顾到的。
        if(!Fits)return;
        await Eval(Page,"document.querySelector('#viewport').scrollTop=600");await Task.Delay(1200);await Rested();
        word=await Eval(Page,"__word()");
        await AskAndClose(true,"20d-ask-size",during:()=>Size("24",24));
        drift=await Letter(word)-word.GetProperty("y").GetDouble();
        Mark("开着书童换字号再关，最上面那个字 "+word+" 挪了 "+drift+" 像素");
        Check(Math.Abs(drift)<=1,"开着书童换字号，关掉后提问前最上面那个字还在原处");
        await Shot("20e-ask-size-closed");
        var next=await AskAndClose(true,"20f-ask-again");
        Check(next.closed==next.before,"换完字号再问一次，关掉仍回到提问前");
        await Size("默认");
    }

    static async Task NewLook()
    {
        await Import();await LeaveRoom();
        Put(main,0,0,900,700);
        await Hotkey();await Ready();
        Put(Widget!,820,60,420,600);
        await Reach(Page,"!document.querySelector('#reader').hidden && document.querySelector('#mark-spot') && document.querySelector('#text h1')?.textContent.includes('雨后小院')","新阅读页接着读到第二回");
        await Eval(Page,BarsScript);
        // 托管机器关着系统动画。主人的电脑多半开着，按开着的样子测。
        Mark("系统减少动画 "+await Eval(Page,"matchMedia('(prefers-reduced-motion:reduce)').matches"));
        await Send(Page,"Emulation.setEmulatedMedia",new{features=new[]{new{name="prefers-reduced-motion",value="no-preference"}}});
        await Reach(Page,"!matchMedia('(prefers-reduced-motion:reduce)').matches","按开着动画测",5);
        const string flat="(()=>{const v=document.querySelector('#viewport');return v.scrollWidth<=v.clientWidth&&document.documentElement.scrollWidth<=innerWidth})()";

        // 1 滚动和两条栏的收放。小窗里平时都看不见，叫出来时要整条都在，正文始终不跳。
        await Rested();
        await Folded();
        var now=await Bars();
        Mark("往下滚以后 "+now);
        Check(now.GetProperty("top").GetDouble()>200 && (await Eval(Page,flat)).GetBoolean(),"滚轮能往下读，没有横向滚动");
        Check(!Drawn(now.GetProperty("head")) && !Drawn(now.GetProperty("foot")),"往下读时两条栏都看不见");
        await Shot("12-scrolled");
        var strip=Widget!.PointToScreen(new Point(Widget.ActualWidth/2,14));
        SetCursorPos((int)strip.X,(int)strip.Y);await Task.Delay(60);SetCursorPos((int)strip.X+2,(int)strip.Y);
        bool system=true;
        try{await Until(()=>Tools,"指针在顶条上时工具出现",4);}catch(IOException){system=false;Mark("系统指针没有送到顶条，这一项没有测");}
        if(system){
            await Task.Delay(400);
            var top=await Bars();
            Mark("网站收着时，从顶条叫出 "+top);
            Check(Whole(top.GetProperty("head")) && Whole(top.GetProperty("foot")),"网站收着两条栏时，从顶条叫出来仍是整条");
            Check(top.GetProperty("top").GetDouble()==now.GetProperty("top").GetDouble(),"叫出来时正文没有移动");
            await Shot("13-called");
            await Rested();
        }
        await Called("指针靠近上边时工具出现");
        var called=await Bars();
        Check(Whole(called.GetProperty("head")) && Whole(called.GetProperty("foot")) && called.GetProperty("top").GetDouble()==now.GetProperty("top").GetDouble(),"指针靠近上边，两条栏整条出现，正文没有移动");
        await Rested();
        now=await Bars();
        Check(!Drawn(now.GetProperty("head")) && !Drawn(now.GetProperty("foot")),"指针移开后两条栏都收起");

        // 往上滑、点正文中间时，网站会把两条栏放出来。小窗里不该看见它们闪一下。
        await Folded();
        var up=await Watched(()=>Wheel(-60,2));
        Check((await Bars()).GetProperty("bars").GetString()=="on","往上滑时网站放出两条栏");
        Mark("往上滑时一帧一帧看 "+up);
        Site(up.GetProperty("frames").GetInt32()==0,"往上滑时，小窗里的工具栏没有闪出来（"+up.GetProperty("bars")+" 露出 "+up.GetProperty("frames")+" 帧，约 "+up.GetProperty("ms")+" 毫秒，最深 "+up.GetProperty("peak")+"）");
        async Task Middle(){
            foreach(var type in new[]{"mousePressed","mouseReleased"})
                await Send(Page,"Input.dispatchMouseEvent",new{type,x=View.ActualWidth/2,y=View.ActualHeight/2,button="left",buttons=type=="mousePressed"?1:0,clickCount=1});
            await Task.Delay(500);
        }
        double held=await At();
        await Middle();
        await Reach(Page,"document.querySelector('#reader').dataset.bars==='off'","点正文中间收起",5);
        var tap=await Watched(Middle);
        Check((await Bars()).GetProperty("bars").GetString()=="on" && await At()==held,"点正文中间，网站收起又放出，正文没有移动");
        Site(tap.GetProperty("frames").GetInt32()==0,"点正文中间时，小窗里的工具栏没有闪出来（"+tap.GetProperty("bars")+" 露出 "+tap.GetProperty("frames")+" 帧，约 "+tap.GetProperty("ms")+" 毫秒，最深 "+tap.GetProperty("peak")+"）");
        if(tap.GetProperty("frames").GetInt32()>0){
            // 把闪的那一下停在第 40 毫秒，截一张图。
            await Middle();
            await Eval(Page,"new MutationObserver((_,o)=>{o.disconnect();requestAnimationFrame(()=>{window.__held=document.querySelector('.pager').getAnimations();__held.forEach(a=>{a.pause();a.currentTime=40})})}).observe(document.querySelector('#reader'),{attributes:true,attributeFilter:['data-bars']}),true");
            await Middle();
            Mark("停在第 40 毫秒 "+await Bars());
            await Shot("14-flash-frozen");
            await Eval(Page,"window.__held?.forEach(a=>a.finish()),true");
        }

        // 2 选字提问再关掉。窄窗里书童从底部升起，靠下的一段会先让到书童上面。没再翻动就关上的，回到提问前那一行；自己翻动过的，留在翻到的地方。
        await Eval(Page,"document.querySelector('#viewport').scrollTop=600");await Task.Delay(1000);await Rested();
        var high=await AskAndClose(false,"15-ask-upper");
        Check(high.open==high.before && high.closed==high.before,"靠上的一段：提问、关掉，正文一直在原处");
        var deep=await AskAndClose(true,"16-ask-lower");
        Check(deep.open>deep.before,"靠下的一段：正文先让到书童上面");
        Site(deep.closed==deep.before,"靠下的一段：关掉书童后回到提问前的位置（差 "+(deep.closed-deep.before)+" 像素）");
        await Eval(Page,"document.querySelector('#viewport').scrollTop=600");await Task.Delay(1000);await Rested();
        var moved=await AskAndClose(true,"16b-ask-turned",turn:true);
        Check(moved.closed==moved.open,"靠下的一段：书童开着时自己翻动过，关掉后留在翻到的地方，没有被拉回去");
        await Eval(Page,"document.querySelector('#viewport').scrollTop=600");await Task.Delay(1000);await Rested();
        var again=await AskAndClose(true,"16c-ask-back",turn:true,back:true);
        Check(again.closed==again.open,"靠下的一段：翻走又翻回同一处，也算自己翻动过，关掉后不动");

        // 3 书签、目录、从目录跳走再回来。
        await Eval(Page,"document.querySelector('#viewport').scrollTop=500");await Task.Delay(1200);
        double marked=await At();
        const string mark="document.querySelector('#mark-spot')";
        string Pressed(bool on)=>mark+".getAttribute('aria-pressed')==='"+(on?"true":"false")+"'";
        await Called("工具出现");
        Check((await Eval(Page,Pressed(false))).GetBoolean(),"这一屏原来没有书签");
        await Click(Page,mark);
        await Reach(Page,"[...document.querySelectorAll('#toast')].some(t=>!t.hidden&&t.textContent==='已加书签') && "+Pressed(true),"加上书签",5);
        Check(await At()==marked,"加书签时正文没动");
        await Shot("17-bookmark");
        await Rested();
        await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");
        await Hotkey();await Ready();
        await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking && "+Pressed(true),"收起再打开，书签还亮着");
        await Wheel(120,6);
        await Reach(Page,Pressed(false),"翻到别处，书签不亮",5);
        double left=await At();
        async Task Contents(string tab){
            await Hover(View.ActualWidth/2,View.ActualHeight-14);
            await Reach(Page,"document.documentElement.hasAttribute('data-reading-tools')","指针靠近下边时工具出现",5);
            await Task.Delay(300);
            await Click(Page,"document.querySelector('#toc')");
            await Reach(Page,"document.querySelector('#panel').open && document.querySelector('.contents-tabs [data-tab="+tab+"]')","目录面板打开",5);
            await Click(Page,"document.querySelector('.contents-tabs [data-tab="+tab+"]')");
            await Reach(Page,"document.querySelector('.contents-tabs [data-tab="+tab+"]').getAttribute('aria-selected')==='true' && document.querySelector('.contents-list .contents-go')","列表出来",5);
        }
        await Contents("toc");
        await Reach(Page,"document.querySelector('.contents-tabs [data-tab=bookmark] small')?.textContent==='1'","书签有 1 条",8);
        Check((await Eval(Page,"document.querySelectorAll('.contents-list .contents-go').length===3 && document.querySelector('.contents-list [aria-current]').textContent.includes('雨后小院')")).GetBoolean(),"目录有三回，标出正读的第二回");
        Check((await Eval(Page,"(()=>{const b=document.querySelector('#panel').getBoundingClientRect();return b.left>=0&&b.right<=innerWidth&&b.top>=0&&b.bottom<=innerHeight})()")).GetBoolean(),"目录面板整个在小窗里");
        await Shot("18-contents");
        // 面板开着时按 Esc 和快捷键：整个收起，再打开还在。
        await Press(Page,"Escape",27);await Until(()=>!Shown,"面板开着时 Esc 收起小窗");
        await Hotkey();await Ready();
        await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking","重新核对登录");
        Check((await Eval(Page,"document.querySelector('#panel').open")).GetBoolean() && await At()==left,"再打开时目录面板还开着，正文在原处");
        await Click(Page,"[...document.querySelectorAll('.contents-list .contents-go')].find(b=>b.textContent.includes('灯下'))");
        await Reach(Page,"document.querySelector('#text h1')?.textContent.includes('灯下') && !document.querySelector('#panel').open","从目录跳到第三回");
        await Rested();
        const string back="[...document.querySelectorAll('.contents-return:not([hidden]) button')].find(b=>b.textContent==='回到刚才的位置')";
        await Reach(Page,back,"出现「回到刚才的位置」",5);
        Check((await Eval(Page,"(()=>{const b="+back+".getBoundingClientRect();return b.top>=0&&b.bottom<=innerHeight&&b.left>=0&&b.right<=innerWidth})()")).GetBoolean(),"「回到刚才的位置」整个在小窗里");
        await Shot("19-return");
        await Click(Page,back);
        await Reach(Page,"document.querySelector('#text h1')?.textContent.includes('雨后小院')","回到第二回");
        await Task.Delay(500);
        Check(Math.Abs(await At()-left)<=2 && (await Eval(Page,"!document.querySelector('.contents-return:not([hidden])')")).GetBoolean(),"回到跳走前的那一行 "+left);
        await Contents("bookmark");
        await Shot("20-bookmarks");
        await Click(Page,"document.querySelector('.contents-list .contents-go')");
        await Reach(Page,"!document.querySelector('#panel').open && "+Pressed(true),"点书签跳过去",8);
        await Task.Delay(500);
        double jumped=await At();
        Check(Math.Abs(jumped-marked)<=2,"点书签回到加书签的那一屏 "+marked+" → "+jumped);
        await Rested();
        await Called("工具出现");
        await Click(Page,mark);
        await Reach(Page,Pressed(false),"取消书签",5);
        await Rested();
        await Eval(Page,"document.querySelector('.contents-return:not([hidden]) [aria-label=\"不用回去\"]')?.click(),true");

        await Sizes();

        // 4 拉宽：超过 860 像素时顶栏一直在、进度条贴底才出来；够宽时按钮在右边排成一列。
        async Task Wide(int x,int width){
            Put(Widget!,x,20,width,700);
            await Task.Delay(4500); // 网站刚换成宽窗时会让进度条留几秒
            await Rested();
        }
        await Wide(200,1000);
        now=await Bars();
        Mark("宽 "+View.ActualWidth+" "+now);
        Check(!Drawn(now.GetProperty("head")) && !Drawn(now.GetProperty("foot")) && (await Eval(Page,flat)).GetBoolean(),"拉宽后平时仍只有正文");
        await Called("指针靠近上边时工具出现");
        called=await Bars();
        Mark("宽窗从上边叫出 "+called);
        Check(Whole(called.GetProperty("head")),"宽窗里顶栏整条出现");
        Site(Whole(called.GetProperty("foot")),"宽窗里从上边叫出工具时，底栏也是整条（露出 "+called.GetProperty("foot").GetProperty("height")+"，整条 "+called.GetProperty("foot").GetProperty("full")+" 像素）");
        await Shot("21-wide-top");
        await Rested();
        await Hover(View.ActualWidth/2,View.ActualHeight-14);
        await Reach(Page,"document.documentElement.hasAttribute('data-reading-tools') && __seen().bars==='on'","指针贴着下边时工具出现",5);
        await Task.Delay(400);
        called=await Bars();
        Check(Whole(called.GetProperty("foot")),"宽窗里指针贴着下边，底栏整条出现");
        await Shot("22-wide-bottom");
        await Task.Delay(300);await Rested();await Task.Delay(1000);
        await Eval(Page,"document.querySelector('#viewport').scrollTop=400");await Task.Delay(1200);
        var side=await AskAndClose(true,"23-wide-ask");
        Check(Math.Abs(side.closed-side.before)<=1,"宽窗里书童在右边，关掉后正文回到提问前的位置");

        await Wide(80,factor>1?1200:1280); // 左边要留出一条放指针
        Check((await Eval(Page,"document.querySelector('#reader').hasAttribute('data-rail')")).GetBoolean(),"够宽时按钮在右边排成一列");
        await Called("指针靠近上边时工具出现");
        const string rail="""
            (()=>{const all=[...document.querySelectorAll('#reader .controls>*')].filter(b=>b.offsetWidth).map(b=>b.getBoundingClientRect()).sort((a,b)=>a.top-b.top);
            const toc=document.querySelector('#toc').getBoundingClientRect();
            return {n:all.length,fits:all.every((b,i)=>b.top>=0&&b.bottom<=innerHeight&&b.left>=0&&b.right<=innerWidth&&(!i||all[i-1].bottom<=b.top+.5)),x:toc.left+toc.width/2,y:toc.top+toc.height/2}})()
            """;
        var column=await Eval(Page,rail);
        Mark("右边一列 "+column);
        Check(column.GetProperty("n").GetInt32()==5 && column.GetProperty("fits").GetBoolean(),"右边五个圆按钮都在窗内，不重叠");
        await Shot("24-rail");
        double tx=column.GetProperty("x").GetDouble(),ty=column.GetProperty("y").GetDouble(),fx=View.ActualWidth/2;
        for(int i=1;i<=8;i++){await Hover(fx+(tx-fx)*i/8,18+(ty-18)*i/8);await Task.Delay(40);}
        await Task.Delay(800);
        bool reachable=(await Eval(Page,"(()=>{const hit=document.elementFromPoint("+tx.ToString(System.Globalization.CultureInfo.InvariantCulture)+","+ty.ToString(System.Globalization.CultureInfo.InvariantCulture)+");return !!hit?.closest('#toc')&&__seen().head.opacity>.98})()")).GetBoolean();
        Check(reachable,"指针从上边移到右边的「目录」圆按钮上，停一下，按钮还在、点得到");
        await Shot("25-rail-hover");
        await Rested();
        now=await Bars();
        Check(!Drawn(now.GetProperty("head")) && !Drawn(now.GetProperty("foot")),"指针回到正文，右边的按钮收起");
        // 慢慢地从上边沿着右边往下走，半路不收。
        await Hover(tx,18);
        await Reach(Page,"document.documentElement.hasAttribute('data-reading-tools')","指针靠近上边时工具出现",5);
        for(int i=1;i<=6;i++){
            await Hover(tx,18+(ty-18)*i/6);await Task.Delay(500);
            Check((await Bars()).GetProperty("tools").GetBoolean(),"沿右边慢慢往下走，第 "+i+" 步工具还在");
        }
        await Rested();
        // 正文里靠近右边的地方不叫出工具，直接移到那一列上才叫出来，点一下目录真的打开。
        await Hover(tx-90,ty);await Task.Delay(700);
        Check(!(await Bars()).GetProperty("tools").GetBoolean(),"指针在正文右侧，工具没有出来");
        double still=await At();
        await Hover(tx,ty);
        await Reach(Page,"document.documentElement.hasAttribute('data-reading-tools')","指针直接移到右边那一列，工具出现",5);
        await Task.Delay(800);
        Check(await At()==still && (await Bars()).GetProperty("tools").GetBoolean(),"停在右边的按钮上，工具一直在，正文没有移动");
        foreach(var type in new[]{"mousePressed","mouseReleased"})
            await Send(Page,"Input.dispatchMouseEvent",new{type,x=tx,y=ty,button="left",buttons=type=="mousePressed"?1:0,clickCount=1});
        await Reach(Page,"document.querySelector('#panel').open && document.querySelector('.contents-tabs')","点右边的「目录」，面板打开",5);
        await Shot("25b-rail-click");
        await Eval(Page,"document.querySelector('#close').click()");
        await Reach(Page,"!document.querySelector('#panel').open","目录面板关闭",5);
        await Rested();
        // 指针从按钮上直接移出小窗，也要收起。
        await Hover(tx,ty);
        await Reach(Page,"document.documentElement.hasAttribute('data-reading-tools')","指针回到右边那一列，工具出现",5);
        Aside();
        await Reach(Page,"!document.documentElement.hasAttribute('data-reading-tools')","指针移出小窗，工具收起",8);
        await Rested();

        // 键盘：从正文往回按 Shift+Tab，右边五个钮逐个走到，走到就看得见，空格能打开。
        Run(Widget!,"TakeFocus");
        await Reach(Page,"document.hasFocus()","宽窗有键盘焦点",5);
        await Eval(Page,"document.querySelector('#viewport').focus()");
        var visited=new List<string>();
        // 正文和按钮之间可能还有「上次读到哪了？」这类小钮，走过去就是。
        for(int i=0;i<8 && visited.Count<5;i++){
            await Press(Page,"Tab",9,8);
            await Task.Delay(400);
            if(!(await Eval(Page,"!!document.querySelector('#reader .controls :focus-visible')")).GetBoolean())continue;
            await Reach(Page,"document.documentElement.hasAttribute('data-reading-tools')","键盘走到右边的按钮，工具出现",5);
            var button=await Eval(Page,"(()=>{const f=document.activeElement,b=f.getBoundingClientRect();return {id:f.id,seen:__seen().head.opacity>.98&&!!document.elementFromPoint(b.left+b.width/2,b.top+b.height/2)?.closest('#'+f.id)}})()");
            Check(button.GetProperty("seen").GetBoolean(),"键盘走到右边的「"+button.GetProperty("id")+"」，看得见");
            visited.Add(button.GetProperty("id").GetString()!);
        }
        Check(visited.Distinct().Count()==5 && visited[^1]=="toc","键盘走遍右边五个按钮 "+string.Join("、",visited));
        await Shot("25c-rail-keyboard");
        await Press(Page," ",32);
        await Reach(Page,"document.querySelector('#panel').open && document.querySelector('.contents-tabs')","按空格打开目录",5);
        await Eval(Page,"document.querySelector('#close').click()");
        await Reach(Page,"!document.querySelector('#panel').open","目录面板关闭",5);
        await Eval(Page,"document.querySelector('#viewport').focus()");
        await Rested();

        // 键盘选字：双击选一个词，Shift+→ 多选两个字，工具不跳出来，按回车就问书童。
        await Eval(Page,"(()=>{document.querySelector('[data-spot]')?.removeAttribute('data-spot');[...document.querySelectorAll('#text p')].find(p=>p.getBoundingClientRect().top>120).dataset.spot=''})()");
        await Click(Page,"document.querySelector('[data-spot]')",2);
        await Reach(Page,"!getSelection().isCollapsed && document.querySelector('.pick-menu:not([hidden])')","选字后弹出菜单",6);
        int first=(await Eval(Page,"String(getSelection()).length")).GetInt32();
        for(int i=0;i<2;i++)await Press(Page,"ArrowRight",39,8);
        await Task.Delay(500);
        var chosen=(await Eval(Page,"String(getSelection())")).GetString()!;
        Check(chosen.Length==first+2 && !(await Bars()).GetProperty("tools").GetBoolean(),"Shift+→ 多选了两个字「"+chosen+"」，工具没有跳出来");
        await Press(Page,"Enter",13);
        await Reach(Page,Quote,"按回车打开小书童");
        Check((await Eval(Page,Quote+".textContent")).GetString()==chosen,"小书童拿到键盘选的字「"+chosen+"」");
        await Reach(Page,"document.querySelector('.tutor:not([hidden]) .answer-text')?.textContent.includes('只供走查')","回答写完",30);
        await Click(Page,"document.querySelector('.tutor:not([hidden]) header .control')");
        await Reach(Page,"!document.querySelector('.tutor:not([hidden])')","书童关闭");
        await Rested();

        // 5 工作台里的书房：右边那一列多了一个「小窗」，也要放得下。
        await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");
        await OpenRoom();
        Put(Around,0,0,1366,728);
        await Reach(Reading,In("#resume button"),"继续阅读");
        await Eval(Reading,In("#resume button")+".click()");
        await Reach(Reading,In("#text h1"),"工作台打开正文");
        await Task.Delay(800);
        var room=await Eval(Reading,"(()=>{const root="+Room+",all=[...root.querySelectorAll('#reader .controls>*')].filter(b=>b.offsetWidth).map(b=>b.getBoundingClientRect()).sort((a,b)=>a.top-b.top||a.left-b.left);"+
            "return {rail:root.querySelector('#reader').hasAttribute('data-rail'),n:all.length,entry:!!root.querySelector('#reader [data-desktop-reading]')?.offsetWidth,width:root.querySelector('#reader').clientWidth,"+
            "fits:all.every((b,i)=>b.top>=0&&b.bottom<=innerHeight&&b.right<=innerWidth&&(!i||all[i-1].bottom<=b.top+.5||all[i-1].right<=b.left+.5))}})()");
        Mark("工作台书房 "+room);
        Check(room.GetProperty("entry").GetBoolean() && room.GetProperty("fits").GetBoolean(),"工作台的书房里，「小窗」和网站自己的按钮都在窗内，不重叠");
        await Shot("26-room",Around);
        await LeaveRoom();
    }

    static bool Within(Drawing.Rectangle work){var b=Rect(Widget!);return b.Left>=work.Left && b.Top>=work.Top && b.Right<=work.Right && b.Bottom<=work.Bottom;}
    static async Task Steady(Drawing.Rectangle work,string when){
        await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");
        var box=Rect(Widget!);
        for(int n=1;n<=2;n++){
            await Hotkey();await Ready();
            Check(Text(Rect(Widget!))==Text(box) && Within(work),when+"收起再打开第 "+n+" 次，位置大小不变，仍在工作区里");
            if(n==2)break;
            await Press(Page,"Escape",27);await Until(()=>!Shown,"再收起");
        }
    }

    static Drawing.Rectangle WorkArea()=>System.Windows.Forms.Screen.FromHandle(Hwnd(Widget!)).WorkingArea;

    static async Task Reopen(string data)
    {
        using var saved=JsonDocument.Parse(File.ReadAllText(Directory.EnumerateFiles(data,"reading-widget.json",SearchOption.AllDirectories).Single()));
        var want=saved.RootElement;
        Check(!want.ToString().Contains(Book),"位置文件里没有书名");
        await Hotkey();await Ready();
        Check(Text(Rect(Widget!))==string.Join(",",new[]{"Left","Top","Right","Bottom"}.Select(k=>want.GetProperty(k).GetInt32())),"重启后在上次的位置");
        Check(Find<Slider>(Widget!).Single().Value==want.GetProperty("Opacity").GetInt32(),"重启后透明度还在");
        await Reach(Page,"document.querySelector('#text h1')?.textContent.includes('灯下')","重启后接着第三回");
        if(File.Exists(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"dpi-tool","SetDpi.exe"))){
            // 只有一块屏时，用换缩放来走跨屏会走的那条路：小窗要还在屏幕里，再打开大小不乱。
            await RunnerDisplay.SetScale(150);
            try{
                // 慢的机器要过一会儿才换缩放，偶尔还会漏掉一次。换不成的话，下面照样算失败。
                for(int i=0;i<50 && GetDpiForWindow(Hwnd(Widget!))<=96;i++){
                    if(i==25){Mark("系统还没换缩放，再请求一次");await RunnerDisplay.SetScale(150);}
                    await Task.Delay(200);
                }
                await Task.Delay(2500);
                // 小屏幕给不到 150%，以系统实际给的缩放为准。
                var work=System.Windows.Forms.Screen.FromHandle(Hwnd(Widget!)).WorkingArea;var box=Rect(Widget!);
                double scale=GetDpiForWindow(Hwnd(Widget!))/96d;
                double wide=(want.GetProperty("Right").GetInt32()-want.GetProperty("Left").GetInt32())*scale,high=Math.Min((want.GetProperty("Bottom").GetInt32()-want.GetProperty("Top").GetInt32())*scale,work.Height);
                Mark("实际缩放 "+scale*100+"%，小窗 "+Text(box)+"，工作区 "+work);
                Check(scale>1 && Math.Abs(box.Right-box.Left-wide)<=1 && Math.Abs(box.Bottom-box.Top-high)<=1 && Within(work),"换缩放后小窗跟着放大，整个还在工作区里");
                await Shot("09-scaled");
                await Steady(work,"换缩放后");
                box=Rect(Widget!);

                // 工作区比最小高度还矮：小窗让到工作区那么高，顶条和底栏都够得着；工作区恢复后回到原来的大小。
                // 直接改工作区系统只回成功、并不生效。像真的程序那样在底边停一条应用栏，系统自己让出高度。
                var low=new Box{Left=work.Left,Top=work.Top,Right=work.Right,Bottom=work.Top+(int)(480*scale)-40};
                var bar=new Window{Title="验收应用栏",WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,ShowActivated=false,Background=Brushes.SlateGray};
                bar.Show();
                var dock=new BarData{Size=Marshal.SizeOf<BarData>(),Hwnd=Hwnd(bar),Callback=0x8001,Edge=3,Area=new Box{Left=work.Left,Top=low.Bottom,Right=work.Right,Bottom=work.Bottom}};
                try{
                    SHAppBarMessage(0,ref dock);SHAppBarMessage(2,ref dock);
                    dock.Area.Top=low.Bottom;
                    SHAppBarMessage(3,ref dock);
                    SetWindowPos(dock.Hwnd,IntPtr.Zero,dock.Area.Left,dock.Area.Top,dock.Area.Right-dock.Area.Left,dock.Area.Bottom-dock.Area.Top,0x14);
                    await Until(()=>WorkArea().Bottom<=low.Bottom,"系统把工作区让矮",8);
                    low.Bottom=WorkArea().Bottom;
                    Mark("工作区压矮到 "+WorkArea());
                    await Until(()=>Rect(Widget!).Bottom<=low.Bottom,"小窗收进压矮的工作区",8);
                    await Task.Delay(500);
                    Mark("最小高度要 "+480*scale+" 像素，工作区只有 "+(low.Bottom-low.Top)+"，小窗 "+Text(Rect(Widget!)));
                    Check(Rect(Widget!).Bottom-Rect(Widget!).Top==low.Bottom-low.Top,"最小高度让到工作区那么高");
                    var lowArea=Drawing.Rectangle.FromLTRB(low.Left,low.Top,low.Right,low.Bottom);
                    Run(Widget!,"TakeFocus");
                    await Reach(Page,"document.hasFocus()","有键盘焦点",5);
                    // 刚打开时网站先确认阅读权限，这一会儿整页都不接键盘。
                    await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking","重新核对登录");
                    await Eval(Page,"document.querySelector('#toc').focus({focusVisible:true})");
                    await Reach(Page,"document.documentElement.hasAttribute('data-reading-tools')","工具出现",5);
                    var pager=await Eval(Page,"(()=>{const b=document.querySelector('#reader>.pager').getBoundingClientRect();return {top:b.top,bottom:b.bottom,height:innerHeight}})()");
                    Check(pager.GetProperty("bottom").GetDouble()<=pager.GetProperty("height").GetDouble()+.5 && pager.GetProperty("top").GetDouble()>0 &&
                        View.PointToScreen(new Point(0,View.ActualHeight)).Y<=low.Bottom,"工作区不够高时，底栏也整条在屏幕里");
                    await Click(Page,"document.querySelector('#toc')");
                    await Reach(Page,"document.querySelector('#panel').open","底栏的「目录」点得到",5);
                    await Eval(Page,"document.querySelector('#close').click()");
                    await Shot("10-low-work-area");
                    await Steady(lowArea,"工作区不够高时");
                }finally{SHAppBarMessage(1,ref dock);bar.Close();}
                await Until(()=>WorkArea()==work,"系统恢复工作区",8);
                await Until(()=>Text(Rect(Widget!))==Text(box),"工作区恢复后小窗回到原来的位置和大小",8);
                Mark("通过 工作区恢复后小窗回到原来的位置和大小");
            }finally{await RunnerDisplay.SetScale(100);await Task.Delay(1500);}
        }
        // 拔掉显示器后，上次的位置已经不在任何屏幕上。
        await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");
        var field=Widget!.GetType().GetField("saved",Members)!;
        var record=field.GetValue(Widget)!;
        foreach(var (name,value) in new[]{("Left",9000),("Top",9000),("Right",9630),("Bottom",9960),("Dpi",144)})
            record.GetType().GetProperty(name)!.SetValue(record,value);
        await Hotkey();await Ready();
        var home=System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;var now=Rect(Widget!);
        Check(now.Left>=home.Left && now.Right<=home.Right && now.Top>=home.Top && now.Bottom<=home.Bottom,"原来的显示器不在时，小窗回到看得见的地方 "+Text(now));
        Check(Math.Abs(now.Right-now.Left-420)<=1 && Math.Abs(now.Bottom-now.Top-640)<=1,"从 150% 的屏幕换到 100% 的屏幕，大小跟着换算");
        await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");
        var after=JsonSerializer.Serialize(field.GetValue(Widget),field.FieldType);
        Check(after.Contains("\"Left\":9000,\"Top\":9000,\"Right\":9630,\"Bottom\":9960") && after.Contains("\"Dpi\":144"),"临时挪过来的位置没有盖掉原位置，显示器接回来还能回去");
    }

    // ---- 「桌面挂件」（里面有「待办」「碎碎念」两页）和「阅读小窗」是两扇各自独立的窗 ----
    static Window? Board=>Get(main,"stickyWindow") as Window;
    static T Part<T>(string name) where T:FrameworkElement=>(T)((FrameworkElement)Board!.Content).FindName(name);
    // 和拖完松手时一样，让窗口自己记位置。
    static void Moved(Window window,int x,int y,int w,int h){
        var hwnd=Hwnd(window);
        SendMessage(hwnd,0x0231,IntPtr.Zero,IntPtr.Zero);
        SetWindowPos(hwnd,IntPtr.Zero,x,y,w,h,0x14);
        SendMessage(hwnd,0x0232,IntPtr.Zero,IntPtr.Zero);
    }
    static string Look(Window window){
        var hwnd=Hwnd(window);
        byte alpha=255;
        if(window==Widget && Apart)alpha=(byte)Math.Round(Find<Slider>(window).Single().Value*2.55);
        else if(((long)GetWindowLongPtr(hwnd,-20)&0x80000)!=0 && GetLayeredWindowAttributes(hwnd,out _,out var set,out var flags) && (flags&2)!=0)alpha=set;
        return "位置 "+Text(Rect(window))+"，"+(((long)GetWindowLongPtr(hwnd,-20)&8)!=0?"置顶":"不置顶")+"，不透明 "+Math.Round(alpha/2.55)+"%，"+(IsWindowVisible(hwnd)?"开着":"收起");
    }
    static void Tap(params byte[] keys){
        foreach(var key in keys)keybd_event(key,0,0,UIntPtr.Zero);
        foreach(var key in Enumerable.Reverse(keys))keybd_event(key,0,2,UIntPtr.Zero);
    }
    static async Task NoteKey(){ // Ctrl+Alt+N，桌面挂件自己的快捷键
        Tap(0x11,0x12,0x4E);
        for(int i=0;i<40;i++){await Task.Delay(50);if(Board is {IsVisible:true,IsActive:true})break;}
        if(Board is not {IsVisible:true,IsActive:true}){Mark("系统按键没有送到，改发 WM_HOTKEY");PostMessage(Hwnd(main),0x0312,(IntPtr)0x41d2,IntPtr.Zero);}
        await Until(()=>Board is {IsVisible:true},"桌面挂件打开");
        await Until(()=>Part<RadioButton>("NoteTab").IsChecked==true && Part<TextBox>("DraftBox").IsVisible,"停在「碎碎念」页");
    }
    static string Stored(string data,string name)=>File.ReadAllText(Directory.EnumerateFiles(data,name,SearchOption.AllDirectories).Single());
    const string BoardPlace="widget-placement.json",ReadingPlace="reading-widget.json",Unsent="没交出去的碎碎念";

    static async Task TwoWidgets(string data)
    {
        await Import();await LeaveRoom();
        SetWindowPos(Hwnd(main),IntPtr.Zero,0,0,700,620,0x14);

        // 各开各的
        await NoteKey();
        Check(!Shown,"Ctrl+Alt+N 只打开「桌面挂件」，不带出阅读小窗");
        await Hotkey();await Ready();
        await Reach(Page,"document.querySelector('#text h1')?.textContent.includes('雨后小院')","阅读小窗打开正文");
        Check(Board is {IsVisible:true},"Ctrl+Alt+B 只打开「阅读小窗」，桌面挂件还开着");
        var titles=Titles();
        Check(titles.Count(t=>t=="好多鱼 · 桌面挂件")==1 && titles.Count(t=>t=="阅读小窗")==1,"桌面上正好是「好多鱼 · 桌面挂件」和「阅读小窗」两扇");

        // 位置、置顶、透明度各记各的
        Moved(Board!,30,80,376,528);Moved(Widget!,820,60,400,560);
        await Until(()=>Stored(data,BoardPlace).Contains("\"Left\":30,\"Top\":80") && Stored(data,ReadingPlace).Contains("\"Left\":820,\"Top\":60"),"两边各自记下位置",5);
        string board=Look(Board!),boardFile=Stored(data,BoardPlace);
        var pin=Find<ToggleButton>(Widget!).Single(b=>b.Content is "置顶");
        Moved(Widget!,800,90,420,580);pin.IsChecked=true;Find<Slider>(Widget!).Single().Value=60;
        await Task.Delay(600);
        Mark("桌面挂件 "+Look(Board!)+"；阅读小窗 "+Look(Widget!));
        Check(Look(Board!)==board && Stored(data,BoardPlace)==boardFile,"移动、置顶、调淡阅读小窗，桌面挂件的样子和位置文件都没变");
        string reading=Look(Widget!),readingFile=Stored(data,ReadingPlace);
        Check(reading.Contains("，置顶，不透明 60%"),"阅读小窗自己置顶、调到 60%");
        Moved(Board!,50,60,360,500);
        typeof(ButtonBase).GetMethod("OnClick",Members)!.Invoke(Part<Button>("Pin"),null);
        await Until(()=>Board!.Topmost,"桌面挂件置顶",5);
        await Task.Delay(600);
        Check(Look(Widget!)==reading && Stored(data,ReadingPlace)==readingFile,"移动、置顶桌面挂件，阅读小窗的样子和位置文件都没变");
        pin.IsChecked=false;await Task.Delay(300);
        Check(Board!.Topmost && ((long)GetWindowLongPtr(Hwnd(Board!),-20)&8)!=0,"取消阅读小窗的置顶，桌面挂件仍然置顶");

        // 「待办」「碎碎念」是同一扇窗里的两页
        Part<RadioButton>("TodoTab").IsChecked=true;
        await Until(()=>Part<ItemsControl>("TodoRows").IsVisible,"换到「待办」页",5);
        Check(Shown && Titles().Count(t=>t=="好多鱼 · 桌面挂件")==1,"换「待办」「碎碎念」页只在桌面挂件里换，不多出窗口");
        await NoteKey();
        Part<TextBox>("DraftBox").Text=Unsent;
        board=Look(Board!);reading=Look(Widget!);
        bool Intact()=>Board is {IsVisible:true} && Look(Board!)==board && Part<TextBox>("DraftBox").Text==Unsent && Part<RadioButton>("NoteTab").IsChecked==true;

        // Esc 各管各的
        async Task ReadingEsc(){
            Run(Widget!,"TakeFocus");await Reach(Page,"document.hasFocus()","键盘在阅读小窗",5);
            await Press(Page,"Escape",27);await Until(()=>!Shown,"阅读小窗收起");
            await Task.Delay(400);
        }
        await ReadingEsc();
        Check(Intact(),"在阅读小窗按 Esc 只收起阅读小窗，桌面挂件和没交出去的字都在");
        await Hotkey();await Ready();
        Check(Look(Widget!)==reading && Intact(),"阅读小窗回到原处，桌面挂件没动");
        await Eval(Page,"window.__two=1");
        Board!.Activate();SetForegroundWindow(Hwnd(Board!));Part<TextBox>("DraftBox").Focus();
        await Until(()=>Board!.IsActive && Part<TextBox>("DraftBox").IsKeyboardFocused,"键盘在桌面挂件",5);
        var heard=0;
        System.Windows.Input.KeyEventHandler listen=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape)heard++;};
        Board!.AddHandler(System.Windows.Input.Keyboard.PreviewKeyDownEvent,listen,true);
        Tap(0x1B);await Task.Delay(500);
        if(heard==0){
            Mark("系统按键没有送到，改发窗口键盘消息");
            PostMessage(Hwnd(Board!),0x0100,(IntPtr)0x1B,(IntPtr)0x00010001);PostMessage(Hwnd(Board!),0x0101,(IntPtr)0x1B,unchecked((IntPtr)(int)0xC0010001));
            await Until(()=>heard>0,"桌面挂件收到 Esc",5);await Task.Delay(400);
        }
        Board!.RemoveHandler(System.Windows.Input.Keyboard.PreviewKeyDownEvent,listen);
        Check(Shown && Look(Widget!)==reading && (await Eval(Page,"window.__two===1 && !document.querySelector('#reader').hidden")).GetBoolean(),"在桌面挂件按 Esc，阅读小窗不动，书也没换");
        Check(Intact(),"桌面挂件自己也没丢字");
        var screen=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        using(var image=new Drawing.Bitmap(screen.Width,screen.Height)){
            using(var g=Drawing.Graphics.FromImage(image))g.CopyFromScreen(0,0,0,0,image.Size);
            image.Save(Path.Combine(output,"11-two-widgets.png"),ImageFormat.Png);
        }

        // 收成胶囊、展开
        Run(Board!,"SetCollapsed",true);await Task.Delay(400);
        Check(Look(Widget!)==reading,"桌面挂件收成胶囊，阅读小窗不动");
        await ReadingEsc();
        Check((bool)Get(Board!,"Collapsed")!,"阅读小窗收起时，胶囊还是胶囊");
        await Hotkey();await Ready();
        Run(Board!,"SetCollapsed",false);await Task.Delay(400);
        Check(Intact() && Look(Widget!)==reading,"桌面挂件展开后还在原处，字也在");

#if WIDGET_ACCEPTANCE
        // 桌面挂件录着音时开关阅读小窗（合成声音）
        var recorder=(Haoduoyu.OriginalUi.Recorder.WidgetRecorder)Get(main,"widgetRecorder")!;
        var record=Part<Button>("RecordButton");var time=Part<TextBlock>("RecordingClock");
        await Until(()=>record.IsVisible && record.IsEnabled,"桌面挂件可以录音");
        void Mic()=>typeof(ButtonBase).GetMethod("OnClick",Members)!.Invoke(record,null);
        Mic();
        await Until(()=>recorder.IsRecording && time.IsVisible,"桌面挂件开始录音",15);
        var started=recorder.Elapsed;
        await ReadingEsc();
        Check(recorder.IsRecording && !recorder.IsPaused && time.IsVisible,"在阅读小窗按 Esc，桌面挂件的录音没停");
        await Hotkey();await Ready();
        await Eval(Page,"document.querySelector('#back').click()");
        await Reach(Page,"!document.querySelector('#library').hidden","回到书架");
        Run(main,"CloseReading");
        await Until(()=>Widget is null,"阅读小窗整个关掉");
        await Hotkey();await Ready();
        await Task.Delay(1200);
        Check(recorder.IsRecording && !recorder.IsPaused && recorder.Elapsed>started+TimeSpan.FromSeconds(2) && SteadyTone.Starts==1 && SteadyTone.Stops==0,"阅读小窗关掉再开，录音还是同一段，计时一直在走 "+time.Text);
        Mic();
        await Until(()=>!recorder.IsRecording && !recorder.Changing,"桌面挂件停止录音",15);
        Check(SteadyTone.Stops==1 && new Haoduoyu.OriginalUi.Recorder.RecordingLibrary(recorder.Store,recorder.Reporter.Identity).List().Count()==1,"录音存成一条");
        Check(Shown && Part<TextBox>("DraftBox").Text==Unsent,"录音前后，阅读小窗开着，没交出去的字还在");
#endif

        // 关一边、再开
        await Until(()=>Widget is not null && Look(Widget!)==reading,"阅读小窗在原处",5);
        board=Look(Board!);
        Board!.Close();await Until(()=>Board is null,"关掉桌面挂件");
        Check(Shown && Look(Widget!)==reading,"关掉桌面挂件，阅读小窗不动");
        await NoteKey();await Task.Delay(500);
        Check(Intact() && Look(Widget!)==reading,"桌面挂件重新打开：原位置、仍置顶、没交出去的字还在");
        File.WriteAllLines(Path.Combine(data,"two.txt"),[Look(Board!),Look(Widget!)]);
        Mark("退出前 桌面挂件 "+Look(Board!)+"；阅读小窗 "+Look(Widget!));
    }

    static async Task TwoAgain(string data)
    {
        var want=File.ReadAllLines(Path.Combine(data,"two.txt"));
        await Hotkey();await Ready();
        await Task.Delay(500);
        Check(Look(Widget!)==want[1],"重启后，阅读小窗回到自己的位置、置顶和透明度："+want[1]);
        await NoteKey();await Task.Delay(500);
        Check(Look(Board!)==want[0],"重启后，桌面挂件回到自己的位置和置顶："+want[0]);
        Check(Part<TextBox>("DraftBox").Text==Unsent,"重启后，桌面挂件里没交出去的字还在");
        Check(Look(Widget!)==want[1],"打开桌面挂件没有带动阅读小窗");
        await Reach(Page,"document.querySelector('#text h1')?.textContent.includes('雨后小院')","重启后接着读");
    }
#if WIDGET_ACCEPTANCE
    sealed class SteadyTone : Haoduoyu.OriginalUi.Recorder.IRecordingCapture
    {
        internal static int Starts,Stops;
        public Task Start(string directory){
            Starts++;
            // 64 kbps 的合成静音 MP3。
            var frame=new byte[208];new byte[]{0xFF,0xFB,0x50,0xC4}.CopyTo(frame,0);
            using var file=File.Create(Path.Combine(directory,Haoduoyu.OriginalUi.Recorder.RecordingFiles.Audio));
            for(int i=0;i<200;i++)file.Write(frame);
            return Task.CompletedTask;
        }
        public Task Stop(){Stops++;return Task.CompletedTask;}
        public Task Pause()=>Task.CompletedTask;
        public Task Resume()=>Task.CompletedTask;
        public double? Level=>.3;
        public void Dispose(){ }
    }
    sealed class NoNetwork : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,System.Threading.CancellationToken cancel)=>
            Task.FromResult(new System.Net.Http.HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
#endif

    static async Task CloseAll(bool widget)
    {
        var closed=new TaskCompletionSource();
        main.Closed+=(_,_)=>closed.TrySetResult();
        main.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(300);
        if(widget)Check(!app_windows().Any(),"关掉工作台时小窗一起退出，没有留下看不见的窗口");
    }
}
