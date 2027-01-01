using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Drawing=System.Drawing;

// 书房独立窗口和隐蔽小窗的验收。按普通人的操作一步步走，每步留一张整个屏幕的截图。
// 鼠标和滚轮走系统的 mouse_event，透不透、字淡没淡都取屏幕上的像素说话。书是合成的。
internal static partial class ReadingEvidence
{
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint dx,uint dy,uint data,UIntPtr extra);
    [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Format; public int Id; }
    [StructLayout(LayoutKind.Sequential)] struct PropertyValue { public ushort Type,R1,R2,R3; public IntPtr Value,More; }
    [ComImport,Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore { void GetCount(out uint count); void GetAt(uint index,out PropertyKey key); void GetValue(in PropertyKey key,out PropertyValue value); void SetValue(in PropertyKey key,in PropertyValue value); void Commit(); }
    [DllImport("shell32.dll",PreserveSig=false)] static extern void SHGetPropertyStoreForWindow(IntPtr hwnd,in Guid id,out IPropertyStore store);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct HighContrast { public int Size,Flags; public IntPtr Scheme; }
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW",SetLastError=true)] static extern bool SystemParametersInfo(uint action,uint size,ref HighContrast value,uint flags);

    static void Screen(string name){
        var bounds=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        using var image=new Drawing.Bitmap(bounds.Width,bounds.Height);
        using(var g=Drawing.Graphics.FromImage(image))g.CopyFromScreen(0,0,0,0,image.Size);
        image.Save(Path.Combine(output,name+".png"),ImageFormat.Png);
    }
    static async Task Point(int x,int y){SetCursorPos(x-2,y);await Task.Delay(40);SetCursorPos(x,y);await Task.Delay(120);}
    static async Task RealWheel(int x,int y,int notches){
        await Point(x,y);
        for(int i=0;i<Math.Abs(notches);i++){mouse_event(0x0800,0,0,unchecked((uint)(notches>0?-120:120)),UIntPtr.Zero);await Task.Delay(120);}
        await Task.Delay(500);
    }
    static async Task Drag(int x,int y,int toX,int toY){
        await Point(x,y);
        mouse_event(2,0,0,0,UIntPtr.Zero);await Task.Delay(120);
        for(int i=1;i<=8;i++){SetCursorPos(x+(toX-x)*i/8,y+(toY-y)*i/8);await Task.Delay(40);}
        mouse_event(4,0,0,0,UIntPtr.Zero);await Task.Delay(400);
    }
    static string AppId(Window window){
        SHGetPropertyStoreForWindow(Hwnd(window),new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),out var store);
        store.GetValue(new PropertyKey{Format=new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),Id=5},out var value);
        Marshal.ReleaseComObject(store);
        return value.Type==31?Marshal.PtrToStringUni(value.Value)??"":"";
    }
    static async Task<double> RoomAt()=>(await Eval(Reading,"document.querySelector('#viewport').scrollTop")).GetDouble();
    static Task InRoom(string chapter)=>Reach(Reading,"!document.querySelector('#reader').hidden && document.querySelector('#text h1')?.textContent.includes('"+chapter+"')","书房里是「"+chapter+"」");
    static Task InWidget(string chapter)=>Reach(Page,"!document.querySelector('#reader').hidden && document.querySelector('#text h1')?.textContent.includes('"+chapter+"')","小窗里是「"+chapter+"」");

    // ---- 旧版 3.12.3：先把主人遇到的事重现出来，只记录，不算失败 ----
    static async Task OldWays()
    {
        const string page="JSON.stringify({page:new URLSearchParams(location.search).get('page'),title:document.querySelector('h1')?.textContent})";
        SetWindowPos(Hwnd(main),IntPtr.Zero,0,0,900,700,0x14);
        await Hotkey();await Ready();
        SetWindowPos(Hwnd(Widget!),IntPtr.Zero,820,60,420,600,0x14);
        await InWidget("雨后小院");
        var white=new Window{Title="验收垫板",WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Background=Brushes.White,ShowInTaskbar=false,ShowActivated=false};
        white.Show();SetWindowPos(Hwnd(white),Hwnd(Widget!),760,20,560,680,0x10);
        Find<Slider>(Widget!).Single().Value=30;await Task.Delay(600);Aside();await Task.Delay(700);
        var ink=(await Eval(Page,"getComputedStyle(document.querySelector('#text p')).color")).GetString();
        Mark("旧版 把小窗调到最淡 30%：字本来是 "+ink+"，屏幕上最深的字是 "+Darkest(Widget!)+"，字也跟着淡了");
        Screen("old-1-widget-30");white.Close();
        Find<Slider>(Widget!).Single().Value=100;
        await Eval(Page,"document.querySelector('#back').click()");
        await Reach(Page,"!document.querySelector('#library').hidden","回到书架");
        await Click(Page,"document.querySelector('#return-home')");
        await Task.Delay(2500);
        Mark("旧版 小窗里点「工作台」以后，小窗"+(Widget is null?"被关掉了":"还在"));
        Screen("old-2-after-desk");

        // 工作台走两页，打开书房，再从书房点「工作台」。新网页只把书房藏起来。
        foreach(var to in new[]{"notes","settings"}){
            await Eval(main.Core,"[...document.querySelectorAll('[data-nav="+to+"]')].find(a=>a.offsetWidth)?.click()");
            await Task.Delay(1500);
        }
        await PressEntry();
        await Reach(main.Core,In("#import")+" && !"+In("#import")+".disabled","旧版书房");
        Screen("old-3-room-covers-desk");
        await Click(main.Core,In("#return-home"));
        await Task.Delay(1500);
        var before=(await Eval(main.Core,page)).GetString();
        bool left=(await Eval(main.Core,"!!document.querySelector('dialog.reading-room')")).GetBoolean();
        await Hotkey();
        await Task.Delay(4000);
        var after=(await Eval(main.Core,page)).GetString();
        Mark("旧版 从书房切回工作台后，藏着的书房"+(left?"还留在页面里":"已经没有了")+"；再打开小窗，工作台从 "+before+" 到了 "+after+(before==after?"，没有连退":"，被连着往回退了"));
        Screen("old-4-desk-went-back");
        if(Shown){await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");}
        Run(main,"CloseReading");
        while((await Eval(main.Core,"!!document.querySelector('dialog.reading-room')")).GetBoolean()){await Eval(main.Core,"location.reload()");await Task.Delay(1500);await Until(()=>(bool)Get(main,"websiteReady")!,"工作台重新载入",30);}
    }
    static string Darkest(Window window){
        using var image=Grab(window,0);
        var best=Drawing.Color.White;
        for(int y=image.Height/5;y<image.Height;y++)for(int x=12;x<image.Width-20;x++){var c=image.GetPixel(x,y);if(c.R+c.G+c.B<best.R+best.G+best.B)best=c;}
        return best.R+","+best.G+","+best.B;
    }
    static bool IconMatchesBookSvg(System.Windows.Media.Imaging.BitmapSource icon){
        int w=icon.PixelWidth,h=icon.PixelHeight;
        if(w<48 || h<48)return false;
        var px=new byte[w*h*4];
        icon.CopyPixels(px,w*4,0);
        (byte r,byte g,byte b) At(int x,int y){int i=(y*w+x)*4;return (px[i+2],px[i+1],px[i]);}
        // 米白圆角底 (#FAF7EF) 在左上内部区域，橙色书签 (#ED7543) 在右上书签中心 (32.5/48, 15/48)
        var bg=At(w*8/48,h*6/48);
        var mark=At(w*32/48,h*15/48);
        return Math.Abs(bg.r-0xFA)<8 && Math.Abs(bg.g-0xF7)<8 && Math.Abs(bg.b-0xEF)<8 &&
            Math.Abs(mark.r-0xED)<12 && Math.Abs(mark.g-0x75)<12 && Math.Abs(mark.b-0x43)<12;
    }

    // ---- 书房独立窗口 ----
    static async Task Upgraded(string data)
    {
        await PressEntry();
        await Until(()=>RoomWindow is {IsVisible:true} && Reading is not null,"升级后点「书房」，打开单独的窗口");
        await Reach(Reading,"document.querySelector('#resume button')","升级后，旧版里导入的书还在");
        await Task.Delay(500);Screen("room-00-upgraded");
        await LeaveRoom();
    }

    static async Task Rooms(string data)
    {
        SetWindowPos(Hwnd(main),IntPtr.Zero,0,0,900,640,0x14);
        await Task.Delay(500);Screen("room-01-desk");
        await Eval(main.Core,"window.__desk=1;window.__told=0;chrome.webview.addEventListener('message',e=>{if(e.data==='focus-changed')__told++});true");
        int history=(await Eval(main.Core,"history.length")).GetInt32();

        // 1 点一下「书房」，另开一个窗口。连点也只有一个。
        await PressEntry();
        await PressEntry();
        await Until(()=>RoomWindow is {IsVisible:true} && ((Microsoft.Web.WebView2.Wpf.WebView2)Get(RoomWindow!,"Browser")!).CoreWebView2 is not null,"书房窗口打开");
        SetWindowPos(Hwnd(RoomWindow!),IntPtr.Zero,240,90,980,600,0x14);
        await Reach(Reading,"document.querySelector('#import') && !document.querySelector('#import').disabled && document.documentElement.scrollHeight>0","书房准备好");
        await Task.Delay(800);Screen("room-02-both-open");
        Check(app_windows().Count(w=>w.GetType().Name=="ReadingRoomWindow")==1,"连点两下也只有一个书房窗口");
        Check(main.IsVisible && (await Eval(main.Core,"!document.querySelector('dialog.reading-room') && window.__desk===1 && history.length==="+history)).GetBoolean(),"工作台还开着，页面没有动，也没有在里面再开一个书房");
        Check(RoomWindow!.ShowInTaskbar && main.ShowInTaskbar && AppId(RoomWindow)!=AppId(main) && AppId(RoomWindow).EndsWith(".Reading",StringComparison.Ordinal),"书房有自己的任务栏图标，不和工作台归成一堆："+AppId(RoomWindow));
        Check(RoomWindow.Icon is System.Windows.Media.Imaging.BitmapSource roomIcon && IconMatchesBookSvg(roomIcon),"书房窗口图标符合新版 book.svg（米白圆角底+橙色书签）");
        const BindingFlags StaticMembers=BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
        var norm=RoomWindow.GetType().GetMethod("NormalizeWindowTitle",StaticMembers)!;
        Check((string)norm.Invoke(null,new object[]{"书房 · 好多鱼"})! =="书房","书架标题「书房 · 好多鱼」保持「书房」");
        Check((string)norm.Invoke(null,new object[]{"苏东坡新传：宋代文人的精神世界 · 好多鱼书房"})! =="《苏东坡新传：宋代文人的精神世界》","旧404长标题保留正常副标题");
        Check((string)norm.Invoke(null,new object[]{"苏东坡新传（豆瓣9.5高分推荐 畅销万册 修订版） · 好多鱼书房"})! =="《苏东坡新传（修订版）》","旧404长标题去评分营销保留版次");
        Check((string)norm.Invoke(null,new object[]{"《苏东坡新传》"})! =="《苏东坡新传》","新版短书名标题幂等保持");
        Mark("书房标题「"+RoomWindow.Title+"」");

        // 2 导入一本，读到第二回中间。
        await Import();
        await Eval(Reading,"window.__room=1");
        var middle=((Microsoft.Web.WebView2.Wpf.WebView2)Get(RoomWindow!,"Browser")!).PointToScreen(new Point(300,300));
        await RealWheel((int)middle.X,(int)middle.Y,3);
        if(await RoomAt()<100){Mark("系统滚轮没有送到，改用浏览器滚轮");await Send(Reading,"Input.dispatchMouseEvent",new{type="mouseWheel",x=300,y=300,deltaX=0,deltaY=360});await Task.Delay(600);}
        await Task.Delay(1500);
        double at=await RoomAt();
        Check(at>100,"书房里往下读了 "+at);
        Check(RoomWindow!.Title.Contains(Book) && RoomWindow.Title.StartsWith('《') && RoomWindow.Title.EndsWith('》') && !RoomWindow.Title.Contains("好多鱼书房"),"书房标题只保留《短书名》："+RoomWindow.Title);
        Screen("room-03-reading");

        // 3 书房里点「工作台」：主窗口到前面，书房不关、原书原处。
        bool direct=(await Eval(Reading,"(()=>{const b=[...document.querySelectorAll('#reader .to-desk')].find(e=>e.offsetWidth);return !!b})()")).GetBoolean();
        if(direct)await Click(Reading,"[...document.querySelectorAll('#reader .to-desk')].find(e=>e.offsetWidth)");
        else{main.Activate();Mark("这一版网页读书时没有「工作台」钮，直接点工作台窗口");}
        await Until(()=>main.IsActive,"工作台到前面",8);
        await Task.Delay(700);Screen("room-04-desk-in-front");
        Check(RoomWindow is {IsVisible:true} && (await Eval(Reading,"window.__room===1")).GetBoolean() && Math.Abs(await RoomAt()-at)<2,"书房还开着，没有重新载入，还在原来那一行");
        Check((await Eval(main.Core,"window.__desk===1 && history.length==="+history)).GetBoolean(),"工作台没有被退页");

        // 4 工作台里点「书房」：叫回原来那个。最小化了也一样。
        await PressEntry();
        await Until(()=>RoomWindow!.IsActive,"书房回到前面",8);
        Check((await Eval(Reading,"window.__room===1")).GetBoolean() && Math.Abs(await RoomAt()-at)<2,"叫回的是同一个书房，原书原处");
        RoomWindow!.WindowState=WindowState.Minimized;await Task.Delay(500);
        await PressEntry();
        await Until(()=>RoomWindow!.IsActive && RoomWindow.WindowState==WindowState.Normal,"最小化的书房被叫回来",8);
        Check((await Eval(Reading,"window.__room===1")).GetBoolean() && Math.Abs(await RoomAt()-at)<2,"还是原书原处");
        Screen("room-05-back-in-room");

        // 5 专注计时的变化转给另一个窗口；按住说话要的麦克风没有被拦。
        await Eval(Reading,"chrome.webview.postMessage('focus-changed')");
        await Reach(main.Core,"window.__told>0","书房里专注计时变了，工作台收到",5);
        var mic=(await Eval(Reading,"navigator.mediaDevices.getUserMedia({audio:true}).then(s=>{s.getTracks().forEach(t=>t.stop());return 'ok'},e=>e.name)")).GetString();
        Check(mic!="NotAllowedError","书房里可以用麦克风（这台机器回的是 "+mic+"）");

        // 6 书房和小窗同时读一本。
        await Click(Reading,In("#reader [data-desktop-reading]"));
        await Ready();
        Check(RoomWindow!.WindowState==WindowState.Minimized && main.IsVisible && Shown,"点「小窗」后，书搬到小窗，书房最小化");
        SetWindowPos(Hwnd(Widget!),IntPtr.Zero,820,60,420,560,0x14);
        await InWidget("雨后小院");await Task.Delay(500);
        Check(Math.Abs(await At()/Math.Max(1,(await Eval(Page,"document.querySelector('#viewport').scrollHeight")).GetDouble())-
            at/(await Eval(Reading,"document.querySelector('#viewport').scrollHeight")).GetDouble())<.12,"小窗接着书房刚读到的地方");
        Screen("room-06-moved-to-widget");
        Run(Widget!,"TakeFocus");await Reach(Page,"document.hasFocus()","键盘在小窗",5);
        await Press(Page,"ArrowRight",39);await InWidget("灯下");await Task.Delay(300);
        await Until(()=>(bool)Get(RoomWindow!,"Behind")!,"书房知道自己的位置旧了",5);
        await PressEntry();
        await Until(()=>RoomWindow!.IsActive,"书房回到前面",8);
        await InRoom("灯下");
        await Task.Delay(1500);
        var saved=await Progress(2);
        Check(saved[saved.GetArrayLength()-1].GetProperty("chapter").GetInt32()==2,"小窗读到第三回，回书房接着第三回，没有被书房的旧位置盖掉");
        Screen("room-07-caught-up");

        // 反过来：书房往回翻，小窗还开着。小窗上的第一下滚轮不能把旧位置写回去。
        await Press(Reading,"ArrowLeft",37);await InRoom("雨后小院");
        await Until(()=>(bool)Get(Widget!,"Behind")!,"小窗知道自己的位置旧了",5);
        // 这时小窗里正开着笔记：打的字照常进去，不等也不丢。
        await Eval(Page,"(()=>{const d=document.createElement('dialog');d.id='__note';d.innerHTML='<textarea></textarea>';document.body.append(d);d.show();const t=d.firstChild;window.__typed=0;t.addEventListener('keydown',()=>__typed++);t.focus()})()");
        await Press(Page,"a",65);await Press(Page,"b",66);
        Check((bool)Get(Widget!,"Behind")! && (await Eval(Page,"__typed")).GetInt32()==2,"位置旧了时，开着的笔记里打字没有被吞掉");
        await Eval(Page,"document.querySelector('#__note').remove()");
        await Send(Page,"Input.dispatchMouseEvent",new{type="mouseWheel",x=150,y=200,deltaX=0,deltaY=120});
        await InWidget("雨后小院");
        await Task.Delay(1500);
        saved=await Progress(1);
        Check(saved[saved.GetArrayLength()-1].GetProperty("chapter").GetInt32()==1,"书房翻回第二回，小窗一碰就跟到第二回，进度没有被旧的第三回盖掉");
        Run(main,"CloseReading");

        // 7 返回：读书 → 书架。鼠标侧键和 Alt+← 都行，退到书架为止。
        RoomWindow!.Activate();
        await Press(Reading,"ArrowLeft",37,1);
        await Reach(Reading,"!document.querySelector('#library').hidden","Alt+← 回到书架",8);
        await Press(Reading,"ArrowLeft",37,1);await Task.Delay(500);
        Check((await Eval(Reading,"location.pathname==='/reading/' && !document.querySelector('#library').hidden")).GetBoolean(),"在书架上再按返回，不会离开书房");
        await Click(Reading,"document.querySelector('.open[aria-label=\"阅读《"+Book+"》\"]')");await InRoom("雨后小院");
        var spot=((Microsoft.Web.WebView2.Wpf.WebView2)Get(RoomWindow!,"Browser")!).PointToScreen(new Point(300,300));
        await Point((int)spot.X,(int)spot.Y);
        mouse_event(0x0080,0,0,1,UIntPtr.Zero);await Task.Delay(50);mouse_event(0x0100,0,0,1,UIntPtr.Zero);
        await Reach(Reading,"!document.querySelector('#library').hidden","鼠标侧键回到书架",8);
        Mark("通过 鼠标侧键从书回到书架");
        await Click(Reading,"document.querySelector('#return-home')");
        await Until(()=>main.IsActive,"书架上点「工作台」，工作台到前面",8);
        Check(RoomWindow is {IsVisible:true} && (await Eval(Reading,"location.pathname==='/reading/'")).GetBoolean(),"书房还开着，停在书架");

        // 8 关掉书房不影响工作台：验证 pending/idle/reject/timeout 返回契约及 900ms 延迟关窗即退出。
        var closePageMethod=typeof(Haoduoyu.OriginalUi.OriginalUiWindow).Assembly.GetType("Haoduoyu.OriginalUi.ReadingPage")!.GetMethod("CloseAsync",StaticMembers)!;
        await Eval(Reading,"(()=>{window.__haoduoyuClosingSent=false;window.readingClose=()=>Promise.resolve('pending');return true})()");
        Check(!await (Task<bool>)closePageMethod.Invoke(null,new object[]{Reading,600})!,"readingClose 返回 pending（如断网 send 返回 null）时 CloseAsync 返回 false");
        await Eval(Reading,"(()=>{window.__haoduoyuClosingSent=false;window.readingClose=()=>Promise.resolve('idle');return true})()");
        Check(await (Task<bool>)closePageMethod.Invoke(null,new object[]{Reading,600})!,"readingClose 返回 idle 时 CloseAsync 返回 true");
        await Eval(Reading,"(()=>{window.__haoduoyuClosingSent=false;window.readingClose=()=>Promise.reject(new Error('save-fail'));return true})()");
        Check(!await (Task<bool>)closePageMethod.Invoke(null,new object[]{Reading,600})!,"readingClose reject 时 CloseAsync 返回 false");
        await Eval(Reading,"(()=>{window.__haoduoyuClosingSent=false;window.readingClose=()=>new Promise(()=>{});return true})()");
        var timeoutWatch=Stopwatch.StartNew();
        bool timeoutRes=await (Task<bool>)closePageMethod.Invoke(null,new object[]{Reading,300})!;
        timeoutWatch.Stop();
        Check(!timeoutRes && timeoutWatch.ElapsedMilliseconds>=250 && timeoutWatch.ElapsedMilliseconds<1200,"readingClose 超时返回 false 且耗时在合理上下界内（"+timeoutWatch.ElapsedMilliseconds+"ms）");
        await Eval(Reading,"(()=>{window.__haoduoyuClosingSent=false;localStorage.removeItem('hdy_close_test');let ev=0,fn=0,saves=0;const t0=Date.now();window.addEventListener('reading-close',()=>{ev++});window.readingClose=()=>{fn++;return new Promise(r=>setTimeout(()=>{saves++;localStorage.setItem('hdy_close_test',ev+':'+fn+':'+saves+':'+(Date.now()-t0)+':done');r('finished');},900));};return true})()");
        SetWindowPos(Hwnd(RoomWindow!),IntPtr.Zero,200,60,1000,620,0x14);await Task.Delay(300);
        var place=Text(Rect(RoomWindow!));
        var closeWatch=Stopwatch.StartNew();
        RoomWindow!.Close();
        await (Task)Run(main,"SettleReadingAsync")!;
        closeWatch.Stop();
        Check(closeWatch.ElapsedMilliseconds>=800,"900ms 关窗后立即退出仍等待共享关闭任务完成（耗时 "+closeWatch.ElapsedMilliseconds+"ms）");
        await Until(()=>RoomWindow is null,"书房关掉",5);
        await Task.Delay(1500);
        Check(main.IsVisible && (await Eval(main.Core,"window.__desk===1")).GetBoolean(),"关掉书房，工作台照常");
        Screen("room-08-room-closed");
        // 照约定模拟会分窗口的新网页：带上标记后，点击归网页自己管，程序只听「open-reading-room」。
        await Eval(main.Core,"(()=>{document.documentElement.dataset.readingWindows='1';window.__own=0;addEventListener('click',window.__catch=e=>{if(e.target.closest('[data-action=open-reading]')){e.stopImmediatePropagation();e.preventDefault();__own++}},true);return window.__haoduoyuWindows?.kind})()");
        await PressEntry();await Task.Delay(800);
        Check(RoomWindow is null && (await Eval(main.Core,"__own===1 && __haoduoyuWindows.kind==='desk' && __haoduoyuWindows.version===1")).GetBoolean(),"网页会分窗口时，程序不抢这一下点击");
        await Eval(main.Core,"chrome.webview.postMessage('open-reading-room');chrome.webview.postMessage('open-reading-room')");
        await Until(()=>RoomWindow is {IsVisible:true} && ((Microsoft.Web.WebView2.Wpf.WebView2)Get(RoomWindow!,"Browser")!).CoreWebView2 is not null,"网页发消息，书房打开");
        await Reach(Reading,"window.__haoduoyuWindows?.kind==='room' && document.querySelector('#import') && !document.querySelector('#import').disabled","新开的书房报到为 room");
        var closeLog=(await Eval(Reading,"localStorage.getItem('hdy_close_test')")).GetString()??"";
        Check(closeLog.StartsWith("1:1:1:",StringComparison.Ordinal) && closeLog.EndsWith(":done",StringComparison.Ordinal),"900ms 关窗即退出触发 reading-close 与 readingClose 各一次并落盘一次："+closeLog);
        Check(app_windows().Count(w=>w.GetType().Name=="ReadingRoomWindow")==1,"连发两次也只有一个书房");
        await Eval(Reading,"chrome.webview.postMessage('open-workbench')");
        await Until(()=>main.IsActive && RoomWindow is {IsVisible:true},"书房发 open-workbench，工作台到前面，书房还在",8);
        await Eval(main.Core,"delete document.documentElement.dataset.readingWindows;removeEventListener('click',window.__catch,true);true");
        // 双窗与隐藏小窗覆盖：放在 open-workbench 断言之后隔离执行，书房打开 + 小窗收起隐藏（延迟 350ms 写入），SettleReadingAsync 需等待较慢的隐藏小窗并同时触发两窗落盘。
        await Hotkey();await Ready();
        Widget!.Hide();
        await Eval(Page,"(()=>{window.__haoduoyuClosingSent=false;localStorage.removeItem('hdy_hidden_widget_close');let c=0;window.readingClose=()=>{c++;return new Promise(r=>setTimeout(()=>{localStorage.setItem('hdy_hidden_widget_close','widget:'+c);r('finished');},350));};return true})()");
        await Eval(Reading,"(()=>{window.__haoduoyuClosingSent=false;localStorage.removeItem('hdy_dual_room_close');let c=0;window.readingClose=()=>{c++;localStorage.setItem('hdy_dual_room_close','room:'+c);return Promise.resolve('finished');};return true})()");
        var dualWatch=Stopwatch.StartNew();
        await (Task)Run(main,"SettleReadingAsync")!;
        dualWatch.Stop();
        Check(dualWatch.ElapsedMilliseconds>=300 && (await Eval(Reading,"localStorage.getItem('hdy_hidden_widget_close')")).GetString()=="widget:1" && (await Eval(Reading,"localStorage.getItem('hdy_dual_room_close')")).GetString()=="room:1","双窗及已收起隐藏小窗在 SettleReadingAsync 时均等到落盘一次（耗时 "+dualWatch.ElapsedMilliseconds+"ms）");
        Run(main,"CloseReading");
        RoomWindow!.Show();
        await LeaveRoom();
        await (Task)Run(main,"OpenRoomAsync")!; // 托盘菜单里的「打开书房」
        await Until(()=>RoomWindow is {IsVisible:true},"从托盘打开书房");
        Check(Text(Rect(RoomWindow!))==place,"书房回到上次的位置和大小 "+place);
        await Reach(Reading,"document.querySelector('#resume button')","书架上有「接着读」");
        await Eval(Reading,In("#resume button")+".click()");await InRoom("雨后小院");
        if(Environment.GetEnvironmentVariable("READING_SITE")=="406"){
            await Reach(Reading,"(()=>{const t=document.querySelector('#timer');return !!t && !t.hidden && t.offsetWidth>0 && typeof window.readingClose==='function'})()","406 读书页可见 #timer 且存在真实 window.readingClose",10);
            await Click(Reading,"document.querySelector('#timer')");
            await Reach(Reading,"document.querySelector('#timer')?.dataset?.state==='running'","406 点击 #timer 进入 running 状态",10);
            await Task.Delay(1200);
            RoomWindow!.Close();
            await Until(()=>RoomWindow is null,"406 真实计时关窗结束",8);
            await Task.Delay(500);
            await (Task)Run(main,"OpenRoomAsync")!;
            await Until(()=>RoomWindow is {IsVisible:true},"406 重开书房");
            await Reach(Reading,"document.querySelector('#resume button')","406 重开书架有「接着读」");
            await Eval(Reading,In("#resume button")+".click()");await InRoom("雨后小院");
            await Reach(Reading,"(()=>{const t=document.querySelector('#timer');return !!t && !t.hidden && typeof window.readingClose==='function'})()","406 重开读书页 #timer 与 readingClose 就绪",10);
            Check((await Eval(Reading,"document.querySelector('#timer')?.dataset?.state!=='running'")).GetBoolean(),"406 真实关窗重开后 #timer 已停止不继续累计");
            await Eval(Reading,"window.__hdyIdleResult='';Promise.resolve(window.readingClose()).then(r=>{window.__hdyIdleResult=String(r)});true");
            await Reach(Reading,"window.__hdyIdleResult!==''","406 重开调用 readingClose 返回结果",5);
            Check((await Eval(Reading,"window.__hdyIdleResult")).GetString()=="idle","406 真实关窗重开后 readingClose 返回 idle");
            await Eval(Reading,"window.__hdyFocusCheck=null;Promise.all([fetch('/__fixture/focus').then(r=>r.json()),fetch('/api/v1/focus/current',{credentials:'same-origin',headers:{'X-Focus-Check':'verify'}}).then(r=>r.json())]).then(([log,cur])=>{window.__hdyFocusCheck=JSON.stringify({log,cur:cur?.data?.session??null});});true");
            await Reach(Reading,"window.__hdyFocusCheck!==null","406 读取隔离服务 focus 记录与 current 状态",5);
            var focusJson=JsonDocument.Parse((await Eval(Reading,"window.__hdyFocusCheck")).GetString()!).RootElement;
            var logArr=focusJson.GetProperty("log");
            Check(logArr.GetArrayLength()==2,"406 隔离服务仅收到 2 次 focus POST（1 次开始 + 1 次结束，重开未补发）："+logArr.GetRawText());
            var startEv=logArr[0]; var endEv=logArr[1];
            Check(startEv.GetProperty("path").GetString()=="/api/v1/focus/sessions" && startEv.GetProperty("status").GetString()=="running" &&
                endEv.GetProperty("path").GetString()==$"/api/v1/focus/sessions/{startEv.GetProperty("id").GetString()}/finish" &&
                endEv.GetProperty("status").GetString()=="finished" &&
                endEv.GetProperty("id").GetString()==startEv.GetProperty("id").GetString() &&
                endEv.GetProperty("focused_seconds").GetDouble()>=0 && endEv.GetProperty("focused_seconds").GetDouble()<60,
                "406 同一会话 id 仅一次 running -> finished 且时长合理："+logArr.GetRawText());
            Check(focusJson.GetProperty("cur").ValueKind==JsonValueKind.Null,"406 关窗重开后 /api/v1/focus/current 为空");
        }

        // 9 退出登录，两个窗口里的书都收走。
        await Eval(main.Core,"fetch('/api/v1/auth/logout',{method:'POST'}).catch(()=>{})");
        await Until(()=>RoomWindow is null,"退出登录后书房立刻关掉",5);
        await Until(()=>(bool)Get(main,"websiteReady")!,"合成登录仍有效，工作台恢复",45);
        await OpenRoom();
    }

    // 关工作台时书房还开着：工作台收起，书房接着读，能叫回来。书房也关了，程序才退出。
    static async Task CloseWithRoom()
    {
        if(RoomWindow is null)await OpenRoom();
        var closed=new TaskCompletionSource();main.Closed+=(_,_)=>closed.TrySetResult();
        var tray=(System.Windows.Forms.NotifyIcon)Get(main,"tray")!;
        main.Close();
        await Until(()=>!main.IsVisible,"工作台收起",8);
        await Task.Delay(800);
        Check(RoomWindow is {IsVisible:true} && tray.Visible && !closed.Task.IsCompleted,"关掉工作台，书房还在，托盘有图标");
        Screen("room-09-desk-closed");
        await Reach(Reading,"!document.querySelector('#library').hidden","书架",10);
        await Click(Reading,"document.querySelector('#return-home')");
        await Until(()=>main.IsVisible && main.IsActive,"书房里点「工作台」，把关掉的工作台叫回来",8);
        main.Close();await Until(()=>!main.IsVisible,"再关一次工作台",8);
        RoomWindow!.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(1500);
        Check(!app_windows().Any(),"书房也关掉后，程序退出，没有留下看不见的窗口");
    }

    // ---- 隐蔽小窗 ----
    static readonly Drawing.Color Up=Drawing.Color.FromArgb(214,122,48),Down=Drawing.Color.FromArgb(40,132,150);
    static Drawing.Bitmap Grab(Window window,int around){
        var box=Rect(window);
        var image=new Drawing.Bitmap(box.Right-box.Left+around*2,box.Bottom-box.Top+around*2);
        using var g=Drawing.Graphics.FromImage(image);
        g.CopyFromScreen(box.Left-around,box.Top-around,0,0,image.Size);
        return image;
    }
    static bool Same(Drawing.Color a,Drawing.Color b)=>a.R==b.R && a.G==b.G && a.B==b.B;
    // ink：正好等于字色的像素。edge：窗口外 12 像素到四边内 5 像素、顶条里，不是后面颜色的像素。other：整个窗口里不是后面颜色的像素。
    static (int ink,int edge,int other) Look(Drawing.Color ink){
        const int around=12;
        using var image=Grab(Widget!,around);
        double scale=GetDpiForWindow(Hwnd(Widget!))/96d;
        int inks=0,edge=0,other=0,inner=around+(int)(5*scale),top=around+(int)(26*scale);
        for(int y=0;y<image.Height;y++)for(int x=0;x<image.Width;x++){
            var c=image.GetPixel(x,y);
            if(Same(c,ink))inks++;
            if(Same(c,Up)||Same(c,Down))continue;
            other++;
            if(x<inner||y<top||x>=image.Width-inner||y>=image.Height-inner)edge++;
        }
        return (inks,edge,other);
    }
    static async Task<Drawing.Color> Ink(){
        var rgb=(await Eval(Page,"getComputedStyle(document.querySelector('#text p')).color.match(/\\d+/g).slice(0,3).map(Number)"));
        return Drawing.Color.FromArgb(rgb[0].GetInt32(),rgb[1].GetInt32(),rgb[2].GetInt32());
    }
    static Task<bool> Hidden()=>Eval(Page,"document.documentElement.hasAttribute('data-reading-away')").ContinueWith(t=>t.Result.GetBoolean(),TaskScheduler.FromCurrentSynchronizationContext());
    // 像手拿着鼠标那样一小步一小步移过去，路上经过的窗口都收得到移动。
    static async Task Glide(int toX,int toY){
        var from=System.Windows.Forms.Cursor.Position;var area=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        int steps=Math.Max(1,(int)Math.Ceiling(Math.Max(Math.Abs(toX-from.X),Math.Abs(toY-from.Y))/14d));
        for(int i=1;i<=steps;i++){
            int x=from.X+(toX-from.X)*i/steps,y=from.Y+(toY-from.Y)*i/steps;
            mouse_event(0x8001,(uint)((x*65536L+area.Width-1)/area.Width),(uint)((y*65536L+area.Height-1)/area.Height),0,UIntPtr.Zero);
            await Task.Delay(8);
        }
        var at=System.Windows.Forms.Cursor.Position;
        if(Math.Abs(at.X-toX)>2 || Math.Abs(at.Y-toY)>2)throw new IOException("鼠标没有移到 "+toX+","+toY+"，停在 "+at);
    }
    static async Task Into(){
        var spot=View.PointToScreen(new Point(View.ActualWidth/2,View.ActualHeight/2));
        await Glide((int)spot.X,(int)spot.Y);
        await Task.Delay(200);
    }
    // 从小窗里面真的移出去，出了窗口开始计时。up 是从上边经过顶条出去。
    static async Task<Stopwatch> Out(bool up=false){
        var box=Rect(Widget!);var at=System.Windows.Forms.Cursor.Position;
        if(at.X<=box.Left || at.X>=box.Right || at.Y<=box.Top || at.Y>=box.Bottom)throw new IOException("鼠标本来就不在小窗里 "+at);
        if(up)await Glide(at.X,box.Top-24);else await Glide(box.Left-24,at.Y);
        return Stopwatch.StartNew();
    }
    static async Task<long> Fades(Stopwatch watch,string what){
        while(!await Hidden()){if(watch.ElapsedMilliseconds>5000)throw new IOException("字没有隐去："+what);await Task.Delay(40);}
        long gone=watch.ElapsedMilliseconds;
        Check(gone is >=800 and <=1900,what+"（"+gone+" 毫秒）");
        await Task.Delay(350);
        return gone;
    }
    // 顶条那一条里，不是后面窗口颜色的像素。
    static int StripPixels(){
        var box=Rect(Widget!);double scale=GetDpiForWindow(Hwnd(Widget!))/96d;
        using var image=new Drawing.Bitmap(box.Right-box.Left-(int)(12*scale),(int)(18*scale));
        using(var g=Drawing.Graphics.FromImage(image))g.CopyFromScreen(box.Left+(int)(6*scale),box.Top+(int)(4*scale),0,0,image.Size);
        int found=0;
        for(int y=0;y<image.Height;y+=2)for(int x=0;x<image.Width;x+=2){var c=image.GetPixel(x,y);if(!Same(c,Up)&&!Same(c,Down))found++;}
        return found;
    }

    static async Task Quiet(string data)
    {
        fading=true;
        await Import();await LeaveRoom();
        Put(main,0,0,700,560);
        var desk=new Window{Title="验收垫板",WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false};
        var two=new Grid();two.RowDefinitions.Add(new RowDefinition());two.RowDefinitions.Add(new RowDefinition());
        foreach(var (color,row) in new[]{(Up,0),(Down,1)}){
            var part=new Border{Background=new SolidColorBrush(Color.FromRgb(color.R,color.G,color.B)),SnapsToDevicePixels=true};
            Grid.SetRow(part,row);two.Children.Add(part);
        }
        desk.Content=two;desk.Show();
        Put(desk,560,0,700,720);
        try{
            await Hotkey();await Ready();
            Put(Widget!,760,60,420,560);
            SetWindowPos(Hwnd(desk),Hwnd(Widget!),0,0,0,0,0x13);
            await InWidget("雨后小院");await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking","核对登录");
            Check((bool)Get(Get(Widget!,"saved")!,"Fade")!,"默认是鼠标移开后隐去文字");

            // 1 刚打开，字一直在，直到鼠标来过又走开。
            Aside();await Task.Delay(2500);
            Check(!await Hidden(),"刚打开、鼠标还没来过，字是看得见的");
            Screen("quiet-01-opened");
            var ink=await Ink();
            var slider=Find<Slider>(Widget!).Single();
            Check(slider.Minimum==0,"背景能调到 0");

            // 2 背景调到全透明：底板、边框、阴影、滚动条都没有，字还是原来的颜色。
            slider.Value=0;await Task.Delay(700);
            var seen=Look(ink);
            Mark("背景 0%，字色 "+ink.R+","+ink.G+","+ink.B+"：正好是字色的像素 "+seen.ink+"，四边和顶条里不是后面颜色的像素 "+seen.edge+"，全窗不是后面颜色的像素 "+seen.other);
            Check(seen.edge==0,"背景全透明时，四边、顶条、阴影的地方都正好是后面窗口的颜色");
            Check(seen.ink>=60,"字的颜色一点没淡");
            Screen("quiet-02-clear");await Shot("quiet-02-clear-close");
            slider.Value=50;await Task.Delay(500);
            var blank=View.PointToScreen(new Point(4,View.ActualHeight*.25));
            var half=Pixel((int)blank.X,(int)blank.Y);
            var paper=(string)Get(Get(Widget!,"saved")!,"Paper")!;
            int Mix(int at,int behind)=>(Convert.ToInt32(paper.Substring(at,2),16)+behind)/2;
            Mark("背景 50%，空白处 "+half.R+","+half.G+","+half.B+"，应约 "+Mix(0,Up.R)+","+Mix(2,Up.G)+","+Mix(4,Up.B)+"，正好是字色的像素 "+Look(ink).ink);
            Check(Math.Abs(half.R-Mix(0,Up.R))<=3 && Math.Abs(half.G-Mix(2,Up.G))<=3 && Math.Abs(half.B-Mix(4,Up.B))<=3 && Look(ink).ink>=60,"背景 50% 时透出一半，字还是原色");
            Screen("quiet-03-half");
            slider.Value=100;await Task.Delay(500);
            var full=Pixel((int)blank.X,(int)blank.Y);
            var surface=(await Eval(Page,"getComputedStyle(document.querySelector('.reading-surface')).backgroundColor")).GetString();
            Check(View.DefaultBackgroundColor.A==255 && surface!="rgba(0, 0, 0, 0)" && full.R==Convert.ToInt32(paper.Substring(0,2),16) && full.G==Convert.ToInt32(paper.Substring(2,2),16) && full.B==Convert.ToInt32(paper.Substring(4,2),16),"背景拉回 100%，网页自己也垫实，正好是纸色 "+surface);
            slider.Value=0;await Task.Delay(500);
            Check(View.DefaultBackgroundColor.A==0 && Look(ink).edge==0,"再调到 0%，又是全透明");

            // 3 字色几档。
            foreach(var (name,hex) in new[]{("黑","111418"),("深灰","4A4F55"),("中灰","808489"),("浅灰","C4C8CC"),("白","FFFFFF")}){
                Set("Ink",hex);await Task.Delay(500);
                var want=Drawing.ColorTranslator.FromHtml("#"+hex);
                var now=Look(want);
                Mark("字色 "+name+"：正好是这个颜色的像素 "+now.ink);
                Check(now.ink>=60 && now.edge==0,"字色「"+name+"」按选的颜色画，不变淡");
                await Shot("quiet-04-ink-"+hex);
            }
            Set("Ink","");await Task.Delay(300);

            // 4 鼠标移开约一秒字隐去，移回来马上出现，还在原来那行。
            await Into();
            await RealWheel((int)blank.X,(int)View.PointToScreen(new Point(0,View.ActualHeight*.4)).Y,2);
            double line=await At();
            if(line<50){Mark("系统滚轮没有送到");await Wheel(200,1);line=await At();}
            Check(line>50,"全透明的空白处也收得到滚轮，正文往下走了 "+line);
            await Into();Check(!await Hidden(),"鼠标在小窗上，字在");
            var watch=await Out();
            long gone=await Fades(watch,"鼠标从小窗里慢慢移出，约一秒后字隐去");
            seen=Look(ink);
            Mark("鼠标移开 "+gone+" 毫秒后隐去，全窗不是后面颜色的像素 "+seen.other);
            Check(seen.other==0,"字隐去后，小窗的地方和后面的窗口一模一样");
            Screen("quiet-05-away");
            await Into();watch.Restart();
            while(await Hidden()){if(watch.ElapsedMilliseconds>1500)throw new IOException("鼠标移回来字没有出现");await Task.Delay(20);}
            Mark("移回来 "+watch.ElapsedMilliseconds+" 毫秒后出现");
            await Task.Delay(300);
            Check(await At()==line && Look(ink).ink>=60,"移回来字就在，还在原来那行 "+line);
            Screen("quiet-06-back");

            // 5 刚用键盘翻过页，鼠标真的移出去也照样隐去。外人来时，移开鼠标就是藏字。
            void Desk(){ // 键盘交给垫板，但不盖住小窗
                desk.Activate();SetForegroundWindow(Hwnd(desk));
                SetWindowPos(Hwnd(desk),Hwnd(Widget!),0,0,0,0,0x13);
            }
            Run(Widget!,"TakeFocus");await Reach(Page,"document.hasFocus()","键盘在小窗",5);
            await Into();await Press(Page,"ArrowDown",40);
            await Fades(await Out(),"刚用方向键翻过页，鼠标从小窗里移出，照样约一秒隐去");
            Check(Look(ink).other==0,"隐去后什么也没留下");

            // 鼠标在外面时按翻页键：第一下只把字叫出来，之后一直留着，照常翻页。
            double was=await At();
            await Press(Page,"ArrowRight",39);await Task.Delay(250);
            Check(!await Hidden() && Look(ink).ink>=60,"字隐去时按翻页键，字马上出来");
            Screen("quiet-06b-key");
            await Task.Delay(2500);
            Check(!await Hidden() && await At()==was && (await Eval(Page,"document.querySelector('#text h1').textContent.includes('雨后小院')")).GetBoolean(),"叫出字的那一下没有翻页，字一直留着");
            await Press(Page,"ArrowRight",39);await InWidget("灯下");
            await Task.Delay(2500);
            Check(!await Hidden(),"第二下才翻页，鼠标没动，字一直在");
            await Press(Page,"ArrowLeft",37);await InWidget("雨后小院");await Task.Delay(500);
            await Eval(Page,"document.querySelector('#viewport').scrollTop="+line.ToString(System.Globalization.CultureInfo.InvariantCulture));
            await Task.Delay(1200);
            await Into();await Fades(await Out(),"鼠标再进出一次，又照常隐去");

            // 键盘停在看不见的钮上，按空格也只是把字叫出来。
            await Eval(Page,"document.querySelector('#toc').focus({focusVisible:true})");await Task.Delay(400);
            Check(await Hidden() && Look(ink).other==0,"键盘停在工具上，字和工具仍然隐着");
            await Press(Page," ",32);await Task.Delay(400);
            Check(!await Hidden() && !(await Eval(Page,"document.querySelector('#panel').open")).GetBoolean(),"叫出字的那一下空格，没有按到「目录」");
            await Press(Page," ",32);
            await Reach(Page,"document.querySelector('#panel').open","第二下空格才打开目录",5);
            await Eval(Page,"document.querySelector('#close').click()");
            await Eval(Page,"document.querySelector('#viewport').focus()");
            await Into();await Fades(await Out(),"关掉目录，鼠标移出后隐去");

            // Ctrl+Alt+Shift+B 把键盘交过来，字立刻看得见。键盘再交给别的窗口才隐去。
            Desk();await Task.Delay(1500);
            Check(await Hidden(),"键盘在别的窗口，字还隐着");
            await Hotkey(shift:true);
            await Reach(Page,"document.hasFocus() && !document.documentElement.hasAttribute('data-reading-away')","按 Ctrl+Alt+Shift+B，字马上出来",3);
            await Task.Delay(2500);
            Check(Widget!.IsActive && !await Hidden() && Look(ink).ink>=60,"按 Ctrl+Alt+Shift+B 交过键盘，字一直看得见");
            Screen("quiet-06c-focused");
            watch=Stopwatch.StartNew();Desk();
            await Fades(watch,"键盘交给别的窗口后隐去");

            // Tab 走到顶条，字也立刻看得见。
            await Hotkey(shift:true);await Reach(Page,"document.hasFocus()","键盘在小窗",5);
            await Eval(Page,"document.querySelector('#viewport').focus()");
            await Into();await Fades(await Out(),"鼠标移出后隐去");
            var strip=(Border)Get(Widget!,"strip")!;
            await Press(Page,"Tab",9,8);await Task.Delay(300);
            Check(!await Hidden(),"字隐去时按 Tab，字马上出来");
            for(int i=0;i<20 && !strip.IsKeyboardFocusWithin;i++){await Press(Page,"Tab",9,8);await Task.Delay(250);}
            Check(strip.IsKeyboardFocusWithin,"用 Tab 走到了顶条");
            await Task.Delay(2500);
            Check(!await Hidden() && Tools,"键盘在顶条上，字和顶条一直看得见");
            Screen("quiet-06d-strip");
            await Into();await Fades(await Out(up:true),"键盘停在顶条上，鼠标从上边移出，照样隐去");
            Check(Look(ink).other==0,"顶条也跟着隐去，什么也没留下");
            var pin=Find<ToggleButton>(Widget!).Single(b=>b.Content is "置顶");
            pin.Focus();
            int heard=0;
            System.Windows.Input.KeyEventHandler listen=(_,e)=>{if(e.Key==System.Windows.Input.Key.Space)heard++;};
            Widget!.AddHandler(System.Windows.Input.Keyboard.PreviewKeyUpEvent,listen,true);
            async Task Space(){
                int before=heard;
                Tap(0x20);await Task.Delay(500);
                if(heard>before)return;
                Mark("系统按键没有送到，改发窗口键盘消息");
                PostMessage(Hwnd(Widget!),0x0100,(IntPtr)0x20,(IntPtr)0x00390001);PostMessage(Hwnd(Widget!),0x0101,(IntPtr)0x20,unchecked((IntPtr)(int)0xC0390001));
                await Until(()=>heard>before,"顶条收到空格",5);await Task.Delay(300);
            }
            await Space();
            Check(!await Hidden() && Tools && pin.IsChecked==false,"字隐去时在顶条上按空格，字出来，「置顶」没有被按到");
            await Space();
            Check(pin.IsChecked==true,"第二下空格才按到「置顶」");
            Widget!.RemoveHandler(System.Windows.Input.Keyboard.PreviewKeyUpEvent,listen);
            pin.IsChecked=false;

            // 正在打字、菜单开着、面板开着时，鼠标移出也不隐去。
            Run(Widget!,"TakeFocus");await Reach(Page,"document.hasFocus()","键盘在小窗",5);
            await Into();
            await Eval(Page,"(()=>{const i=document.createElement('input');i.id='__typing';i.style.cssText='position:fixed;left:40px;top:45%;width:120px';document.body.append(i);i.focus()})()");
            await Press(Page,"a",65);
            await Out();await Task.Delay(2500);
            Check(!await Hidden(),"正在打字时，鼠标移出也不隐去");
            await Eval(Page,"document.querySelector('#__typing').remove()");
            await Reach(Page,"document.documentElement.hasAttribute('data-reading-away')","不打字了才隐去",5);
            await Into();
            var look=Find<Button>(Widget!).Single(b=>b.Content is "字");
            look.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(300);await Out();await Task.Delay(2200);
            Check(!await Hidden() && Get(Widget!,"lookMenu") is ContextMenu {IsOpen:true},"文字设置的菜单开着时不隐去");
            Screen("quiet-07-menu");
            var menu=(ContextMenu)Get(Widget!,"lookMenu")!;
            Check(menu.Items.OfType<MenuItem>().Select(i=>(string)i.Header).SequenceEqual(new[]{"跟着纸色","黑","深灰","中灰","浅灰","白","鼠标移开后隐去文字"}),"菜单里有几档字色和「鼠标移开后隐去文字」");
            menu.IsOpen=false;
            await Reach(Page,"document.documentElement.hasAttribute('data-reading-away')","菜单关掉后隐去",5);
            await Into();
            await Eval(Page,"window.__ticks=0;{const real=window.setTimeout;window.setTimeout=(f,ms,...a)=>{if(ms===700)__ticks++;return real(f,ms,...a)}};true");
            await Eval(Page,"document.querySelector('#toc').click()");
            await Reach(Page,"document.querySelector('#panel').open","目录打开",5);
            await Out();await Task.Delay(3000);
            Check(!await Hidden(),"面板开着时不隐去");
            Screen("quiet-08-panel");
            // 小窗收起以后，不再每隔一会儿查一次。
            int ticks=(await Eval(Page,"__ticks")).GetInt32();
            Check(ticks>0,"小窗看得见、面板开着时，隔一会儿看一次面板关了没有（"+ticks+" 次）");
            await Press(Page,"Escape",27);await Until(()=>!Shown,"面板开着时收起");await Task.Delay(600);
            ticks=(await Eval(Page,"__ticks")).GetInt32();await Task.Delay(3000);
            Check((await Eval(Page,"__ticks")).GetInt32()==ticks,"小窗收起后，3 秒里一次也没有再查");
            await Hotkey();await Ready();
            await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking","重新核对登录");
            Check((await Eval(Page,"document.querySelector('#panel').open")).GetBoolean(),"再打开，面板还开着");
            await Eval(Page,"document.querySelector('#close').click()");
            await Into();await Fades(await Out(),"面板关掉后，鼠标移出就隐去");

            // 工具亮着时收起，马上重开，顶条不闪出实底。
            Run(Widget!,"TakeFocus");await Reach(Page,"document.hasFocus()","键盘在小窗",5);
            await Eval(Page,"document.querySelector('#toc').focus({focusVisible:true})");
            await Until(()=>Tools,"工具亮着",5);await Task.Delay(200);
            Check(StripPixels()>200,"收起前，顶条垫着实底");
            await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");
            await Hotkey();
            int flash=0,looks=0;var seenAt=new List<string>();
            for(var since=Stopwatch.StartNew();since.ElapsedMilliseconds<900;looks++){
                int found=Shown?StripPixels():0;
                if(found>0){
                    if(flash==0)Screen("quiet-08b-flash");
                    seenAt.Add(since.ElapsedMilliseconds+" 毫秒 "+found+" 点，工具"+(Tools?"亮":"收"));
                }
                flash=Math.Max(flash,found);
                await Task.Delay(15);
            }
            if(flash>0)Mark("顶条闪了："+string.Join("；",seenAt));
            Check(Shown && looks>8 && flash==0,"马上重开，看了 "+looks+" 次，顶条没有闪出实底");
            await Ready();
            await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking","重新核对登录");
            await Eval(Page,"document.querySelector('#viewport').focus()");
            await Into();await Fades(await Out(),"鼠标移出后隐去");

            // 6 隐去以后快捷键照样管用：先收起，再按出来字就在。
            await Hotkey();await Until(()=>!Shown,"字隐去时按 Ctrl+Alt+B，小窗收起");
            await Hotkey();await Ready();
            await Reach(Page,"!document.querySelector('.reading-surface').dataset.checking","重新核对登录");
            await Task.Delay(2000);
            Check(!await Hidden() && Math.Abs(await At()-line)<60,"再按一次，字直接看得见");

            // 7 可以关掉「隐去」。
            Set("Fade",false);await Into();await Out();await Task.Delay(2500);
            Check(!await Hidden(),"关掉以后，鼠标移开字也在");
            Check(Stored(data,ReadingPlace).Contains("\"Fade\":false") && Stored(data,ReadingPlace).Contains("\"Opacity\":0"),"选择记在这台电脑上");
            Set("Fade",true);

            // 8 缩到两三行高，还能滚、能拖、能拉大小，全透明处也点得到。
            Put(Widget!,760,300,420,60);await Task.Delay(700);
            var box=Rect(Widget!);double scale=GetDpiForWindow(Hwnd(Widget!))/96d;
            double lines=(await Eval(Page,"(()=>innerHeight/parseFloat(getComputedStyle(document.querySelector('#text p')).lineHeight))()")).GetDouble();
            Mark("最矮 "+(box.Bottom-box.Top)/scale+"，放得下 "+lines.ToString("0.0")+" 行");
            Check((box.Bottom-box.Top)/scale<=130 && lines is >=2 and <4,"小窗能矮到两三行字");
            await Into();Screen("quiet-09-small");await Shot("quiet-09-small-close");
            seen=Look(ink);
            Check(seen.ink>=20,"矮的时候字也是原色");
            var low=View.PointToScreen(new Point(4,View.ActualHeight/2));
            double from=await At();
            await RealWheel((int)low.X,(int)low.Y,1);
            Check(await At()>from,"矮的时候，全透明处滚轮照样往下读");
            int grip=box.Left+(int)(200*scale),bar=box.Top+(int)(14*scale);
            await Drag(grip,bar,grip-60,bar-40);
            var dragged=Rect(Widget!);
            Check(Math.Abs(dragged.Left-box.Left+60)<=2 && Math.Abs(dragged.Top-box.Top+40)<=2,"抓着看不见的顶条能拖动");
            await Drag(dragged.Right-3,dragged.Bottom-3,dragged.Right+40,dragged.Bottom+160);
            var pulled=Rect(Widget!);
            Check(Math.Abs(pulled.Right-dragged.Right-40)<=3 && Math.Abs(pulled.Bottom-dragged.Bottom-160)<=3,"抓着右下角能拉大");
            // 真的拖选一句。
            var first=await Eval(Page,"(()=>{const r=document.createRange();r.selectNodeContents(document.querySelector('#text'));const b=[...r.getClientRects()].find(b=>b.width>150&&b.height<40&&b.top>10&&b.bottom<innerHeight-10);return {x:b.left+2,y:b.top+b.height/2,to:b.left+110}})()");
            var a=View.PointToScreen(new Point(first.GetProperty("x").GetDouble(),first.GetProperty("y").GetDouble()));
            var b=View.PointToScreen(new Point(first.GetProperty("to").GetDouble(),first.GetProperty("y").GetDouble()));
            await Drag((int)a.X,(int)a.Y,(int)b.X,(int)b.Y);
            var picked=(await Eval(Page,"String(getSelection())")).GetString()!;
            Check(picked.Length>=3,"能拖着选字「"+picked+"」");
            await Out();await Task.Delay(2000);
            Check(!await Hidden(),"选着字的时候不隐去");
            Screen("quiet-10-select");
            await Eval(Page,"getSelection().removeAllRanges()");await Press(Page,"Escape",27);await Until(()=>!Shown,"Esc 收起");
            Check(!Titles().Any(t=>t.Contains(Book)),"任何窗口标题都没有书名");
            await Hotkey();await Ready();
            Check((((long)GetWindowLongPtr(Hwnd(Widget!),-20))&0x80)!=0 && ((long)GetWindowLongPtr(Hwnd(Widget!),-20)&0x40000)==0 && !Widget!.ShowInTaskbar,"不进任务栏和 Alt+Tab");

            // 9 高对比度：底是实的，字不隐去。
            await Contrast(true);
            try{
                await Until(()=>SystemParameters.HighContrast,"系统换成高对比度",15);
                await Task.Delay(2500);
                Mark("换主题以后，垫板"+(GetForegroundWindow()==Hwnd(desk)?"":"没")+"到前面；小窗底色 "+Widget!.Background+"，系统说高对比度 "+SystemParameters.HighContrast);
                SetWindowPos(Hwnd(desk),Hwnd(Widget!),0,0,0,0,0x13);
                await Into();await Out();await Task.Delay(2200);
                bool there=!await Hidden();
                Mark("字隐去了 "+!there+"，小窗开着 "+Shown+"，网页字色 "+await Ink());
                Screen("quiet-11-high-contrast");
                var spot=View.PointToScreen(new Point(4,View.ActualHeight/2));
                var under=Pixel((int)spot.X,(int)spot.Y);var window=SystemColors.WindowColor;
                Mark("高对比度 空白处 "+under+"，系统底色 "+window);
                Check(there && !Same(under,Up) && !Same(under,Down) && Math.Abs(under.R-window.R)<=2 && Math.Abs(under.G-window.G)<=2 && Math.Abs(under.B-window.B)<=2,"高对比度下底是实的，字不隐去");
            }finally{await Contrast(false);}
            await Until(()=>!SystemParameters.HighContrast,"系统恢复",15);
            await Task.Delay(1500);
            await Press(Page,"Escape",27);await Until(()=>!Shown,"收起");
        }finally{desk.Close();}
    }
    static async Task Contrast(bool on){
        var value=new HighContrast{Size=Marshal.SizeOf<HighContrast>()};
        SystemParametersInfo(0x42,(uint)value.Size,ref value,0);
        value.Flags=on?value.Flags|1:value.Flags&~1;
        if(!SystemParametersInfo(0x43,(uint)value.Size,ref value,2))Mark("换高对比度没有成功 "+Marshal.GetLastWin32Error());
        await Task.Delay(500);
    }
}
