using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

internal static class WidgetEvidence
{
    private static Window? Widget => Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.GetType().Name=="GlassTodoWindow");
    private static async Task Wait(Func<bool> condition,string description)
    {
        for(int n=0;n<120;n++){if(condition())return;await Task.Delay(100);}
        throw new InvalidDataException("Widget did not reach "+description);
    }
    private static void Press(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
    // The same path a mouse click takes: toggle, then raise Click.
    private static void Click(ButtonBase button) =>
        typeof(ButtonBase).GetMethod("OnClick",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(button,null);
    private static object? Prop(object? value,string name) => value?.GetType().GetProperty(name)?.GetValue(value);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T match)yield return match;
            foreach(var nested in Descendants<T>(child))yield return nested;
        }
    }
    private static object? Item(ItemsControl rows,string text) => rows.Items.Cast<object>().FirstOrDefault(row=>Equals(Prop(row,"Text"),text));
    private static DependencyObject RowView(ItemsControl rows,string text)
    {
        rows.UpdateLayout();
        return rows.ItemContainerGenerator.ContainerFromItem(Item(rows,text)!) ?? throw new InvalidDataException("No row view for "+text);
    }

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd,int index);
    // Caption double-click, the system maximize command and a programmatic maximize all leave a widget.
    private static async Task RefuseMaximize(Window widget)
    {
        var hwnd=new WindowInteropHelper(widget).Handle;
        var size=(widget.ActualWidth,widget.ActualHeight);
        SendMessage(hwnd,0x0112,(IntPtr)0xF030,IntPtr.Zero); // WM_SYSCOMMAND SC_MAXIMIZE
        var caption=widget.PointToScreen(new Point(60,20));
        SendMessage(hwnd,0x00A3,(IntPtr)2,(IntPtr)((((int)caption.Y)<<16)|(((int)caption.X)&0xFFFF))); // WM_NCLBUTTONDBLCLK, HTCAPTION
        SendMessage(hwnd,0x00A3,(IntPtr)12,(IntPtr)((((int)caption.Y)<<16)|(((int)caption.X)&0xFFFF))); // WM_NCLBUTTONDBLCLK, HTTOP: no full-height stretch
        widget.WindowState=WindowState.Maximized;
        await Task.Delay(400);
        if(widget.WindowState!=WindowState.Normal || IsZoomed(hwnd) || ((long)GetWindowLongPtr(hwnd,-16)&0x00010000)!=0 ||
            Math.Abs(widget.ActualWidth-size.Item1)>2 || Math.Abs(widget.ActualHeight-size.Item2)>2)
            throw new Exception($"The widget can be maximized: state={widget.WindowState}, zoomed={IsZoomed(hwnd)}, size={widget.ActualWidth}x{widget.ActualHeight}");
    }

    /// <summary>「登录 Windows 时只显示桌面挂件」: only the widget appears; the workbench shows only when asked.</summary>
    internal static async Task LaunchOnly(Window main,string directory)
    {
        await Wait(()=>Widget!=null,"widget-only launch");
        var widget=Widget!;
        var view=(FrameworkElement)widget.Content;
        var rows=(ItemsControl)view.FindName("TodoRows");
        await Wait(()=>rows.Items.Count>0,"widget-only tasks");
        await Wait(()=>!main.IsVisible,"workbench kept out of sight");
        if(!main.ShowInTaskbar)throw new Exception("The parked workbench lost its taskbar button for its later show.");
        await Task.Delay(500);
        area=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        Snap(directory,"launch-only");
        Press(Descendants<Button>(view).Single(button=>System.Windows.Automation.AutomationProperties.GetName(button)=="打开主窗口"));
        await Wait(()=>main.IsVisible,"workbench opened from the widget");
        await Task.Delay(600);
        if(main.Left+main.ActualWidth<SystemParameters.VirtualScreenLeft+100 || main.Top+main.ActualHeight<SystemParameters.VirtualScreenTop+100)
            throw new Exception($"The workbench opened off-screen at {main.Left},{main.Top}.");
        Snap(directory,"launch-opened");
        widget.Close();await Wait(()=>Widget==null,"widget closed");
        await Task.Delay(500);
        if(!main.IsVisible)throw new Exception("Closing the widget closed the workbench the owner had opened.");
    }
    /// <summary>The workbench was asked for before the widget came up: it stays on screen with its taskbar
    /// button, the widget still opens, and closing the widget leaves the workbench open.</summary>
    internal static async Task StaysOpen(Window main,string directory,string name)
    {
        await Wait(()=>Widget!=null,"widget after an early request");
        var widget=Widget!;
        var rows=(ItemsControl)((FrameworkElement)widget.Content).FindName("TodoRows");
        await Wait(()=>rows.Items.Count>0,"widget tasks");
        await Task.Delay(1500);
        if(!main.IsVisible || !main.ShowInTaskbar)
            throw new Exception($"The workbench was hidden again or lost its taskbar button: visible={main.IsVisible}, taskbar={main.ShowInTaskbar}");
        if(main.Left+main.ActualWidth<SystemParameters.VirtualScreenLeft+100 || main.Top+main.ActualHeight<SystemParameters.VirtualScreenTop+100)
            throw new Exception($"The workbench stayed off-screen at {main.Left},{main.Top}.");
        area=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        Snap(directory,name);
        widget.Close();await Wait(()=>Widget==null,"widget closed");
        await Task.Delay(500);
        if(!main.IsVisible)throw new Exception("Closing the widget closed the workbench the owner had asked for.");
    }

    /// <summary>A widget-only session: close the widget without ever opening the workbench.</summary>
    internal static async Task CloseUnopened(Window main)
    {
        await Wait(()=>Widget!=null,"widget-only launch");
        var widget=Widget!;
        var rows=(ItemsControl)((FrameworkElement)widget.Content).FindName("TodoRows");
        await Wait(()=>rows.Items.Count>0,"widget-only tasks");
        await Wait(()=>!main.IsVisible,"workbench kept out of sight");
        widget.Close();
    }
    // The real screen around the widget: Desktop Acrylic, shadow and whatever lies behind it.
    private static System.Drawing.Rectangle area;
    private static void Shot(string file)
    {
        using var bitmap=new System.Drawing.Bitmap(area.Width,area.Height,System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using(var g=System.Drawing.Graphics.FromImage(bitmap))g.CopyFromScreen(area.Location,System.Drawing.Point.Empty,area.Size);
        bitmap.Save(file,System.Drawing.Imaging.ImageFormat.Png);
    }
    private static void Snap(string directory,string name)
    {
        try{Shot(Path.Combine(directory,"widget-"+name+".png"));}
        catch(Exception e){Console.Error.WriteLine("Widget snapshot "+name+" skipped: "+e.Message);}
    }
    private static void Hover(FrameworkElement element)
    {
        var center=element.PointToScreen(new Point(element.ActualWidth/2,element.ActualHeight/2));
        SetCursorPos((int)center.X,(int)center.Y);
    }

    internal static async Task LiveWebsite(Haoduoyu.OriginalUi.OriginalUiWindow main, Func<string,Task<JsonElement>> evaluate,string directory)
    {
        main.Caption.Widget.IsChecked=true;
        await Wait(()=>Widget!=null,"live website widget");
        var widget=Widget!;
        try {
            var view=(FrameworkElement)widget.Content;
            var rows=(ItemsControl)view.FindName("TodoRows");
            await Wait(()=>rows.Items.Count>0 && rows.IsEnabled,"public website tasks in the native widget");
            var input=(TextBox)view.FindName("DraftBox");
            input.Text="安装态挂件合成待办";
            Press((Button)view.FindName("SaveDraft"));
            await Wait(()=>input.Text=="" && Item(rows,"安装态挂件合成待办")!=null,"native widget durable save");
            // The widget updates its row before the website cache has necessarily observed the write.
            for (int attempt = 0; ; attempt++) {
                var read = await evaluate("haoduoyuDesktop.readTodos(new Date(Date.now()+28800000).toISOString().slice(0,10))");
                var matches = read.GetProperty("items").EnumerateArray().Count(row => row.GetProperty("text").GetString() == "安装态挂件合成待办");
                if (matches == 1) break;
                if (matches > 1 || attempt >= 60) throw new IOException($"Website observed {matches} matching native tasks");
                await Task.Delay(200);
            }
            await evaluate("haoduoyuDesktop.createTodo({id:crypto.randomUUID(),date:new Date(Date.now()+28800000).toISOString().slice(0,10),text:'网页到挂件'})");
            await Wait(()=>Item(rows,"网页到挂件")!=null,"website commit in native window");
            area=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;Snap(directory,"live-website-data");
            Click((RadioButton)view.FindName("NoteTab"));
            var notes=(ItemsControl)view.FindName("NoteRows");
            await Wait(()=>notes.IsVisible && notes.Items.Count>0,"website notes in the native widget");
            var yearPrefix=DateTime.UtcNow.AddHours(8).Year==2026?"":"2026年";
            foreach(var (legacyId,expected) in new[]{
                ("dada0000-0000-4000-8000-000000000001",$"【{yearPrefix}12月2日补记】synthetic-old-note"),
                ("dada0000-0000-4000-8000-000000000002",$"【{yearPrefix}12月3日补记】合成挂件记录")})
            {
                await Wait(()=>Item(notes,expected)!=null,"Automatically recovered old note");
                var day=await evaluate("fetch('/api/v1/note-entries?category=life&date='+new Date(Date.now()+28800000).toISOString().slice(0,10),{cache:'no-store'}).then(r=>r.json()).then(r=>r.data)");
                var same=day.GetProperty("entries").EnumerateArray().Where(r=>r.GetProperty("text").GetString()==expected).ToArray();
                var serverId=legacyId.EndsWith("2")?"deed0000-0000-4000-8000-000000000002":legacyId;
                if(same.Length!=1 || same[0].GetProperty("id").GetString()!=serverId)throw new IOException("Expected one verified website copy");
                var folder=(string)typeof(Haoduoyu.OriginalUi.OriginalUiWindow).GetProperty("WidgetDraftsFolder",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(main)!;
                if(File.Exists(Path.Combine(folder,legacyId+".json")))throw new IOException("Confirmed note remains pending");
            }
            Shot(Path.Combine(directory,"widget-recovered-notes.png"));
            await evaluate("(()=>{const link=document.querySelector('[data-nav=notes][data-notes-category=life]')??document.querySelector('[data-nav=notes]');link.click();return true})()");
            for(int i=0;;i++){
                var present=await evaluate($"(()=>{{const list=document.querySelector('#notes-entry-list');return !!list && ['【{yearPrefix}12月2日补记】synthetic-old-note','【{yearPrefix}12月3日补记】合成挂件记录'].every(s=>list.innerText.includes(s))}})()");
                if(present.GetBoolean())break;
                if(i>=80)throw new IOException("Historical notes did not appear on the website page");
                await Task.Delay(100);
            }
            // The host is shorter than a full notes page. Capture the same live website at a taller viewport.
            await main.Core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",
                """{"width":1024,"height":1140,"deviceScaleFactor":1,"mobile":false}""");
            try{
                await evaluate("(()=>{const row=[...document.querySelectorAll('#notes-entry-list article')].find(a=>a.innerText.includes('12月2日补记'));row.scrollIntoView({behavior:'instant',block:'center'});return true})()");
                for(int i=0;;i++){
                    var visible=await evaluate($"(()=>{{const rows=[...document.querySelectorAll('#notes-entry-list .note-entry-reader')].filter(n=>/【{yearPrefix}12月[23]日补记】/.test(n.innerText));return rows.length===2 && rows.every(n=>{{const r=n.getBoundingClientRect();return r.top>=0 && r.bottom<=innerHeight}})}})()");
                    if(visible.GetBoolean())break;
                    if(i>=30)throw new IOException("Both historical notes must be visible in the website evidence");
                    await Task.Delay(100);
                }
                var shot=await main.Core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot","""{"format":"png","captureBeyondViewport":false}""");
                using var image=JsonDocument.Parse(shot);
                File.WriteAllBytes(Path.Combine(directory,"widget-note-website-recovery.png"),Convert.FromBase64String(image.RootElement.GetProperty("data").GetString()!));
            }finally{
                await main.Core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride","""{"width":1024,"height":660,"deviceScaleFactor":1,"mobile":false}""");
            }
            await evaluate("(()=>{document.querySelector('[data-nav=todos]').click();return true})()");
            input.Text="当天挂件直接传网站";
            Press((Button)view.FindName("SaveDraft"));
            await Wait(()=>input.Text=="" && Item(notes,"当天挂件直接传网站")!=null,"native note save");
            var id=(string)Prop(Item(notes,"当天挂件直接传网站"),"Id")!;
            var saved=await evaluate("fetch('/api/v1/note-entries/"+id+"',{cache:'no-store'}).then(r=>r.json()).then(r=>r.data)");
            if (saved.GetProperty("text").GetString()!="当天挂件直接传网站" || saved.GetProperty("id").GetString()!=id)
                throw new IOException("An independent website request did not find the new widget note");
            input.Text="当天挂件直接传网站";
            Press((Button)view.FindName("SaveDraft"));
            await Wait(()=>input.Text=="" && notes.Items.Cast<object>().Count(n=>Equals(Prop(n,"Text"),"当天挂件直接传网站"))==2,"two distinct same-day entries with identical text");
            var matchingIds=notes.Items.Cast<object>().Where(n=>Equals(Prop(n,"Text"),"当天挂件直接传网站")).Select(n=>(string)Prop(n,"Id")!).ToHashSet();
            var site=await evaluate("fetch('/api/v1/note-entries?category=life&date='+new Date(Date.now()+28800000).toISOString().slice(0,10),{cache:'no-store'}).then(r=>r.json()).then(r=>r.data)");
            var submitted=site.GetProperty("entries").EnumerateArray().Where(n=>n.GetProperty("text").GetString()=="当天挂件直接传网站").ToArray();
            if(matchingIds.Count!=2 || submitted.Length!=2 || !matchingIds.SetEquals(submitted.Select(n=>n.GetProperty("id").GetString()!)))
                throw new IOException("Two clicks must produce exactly two distinct matching website IDs");
            var flag=Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"reject-widget-note");
            File.WriteAllText(flag,"fail one synthetic note write");
            try {
                input.Text="网站无法确认时保留的原文";
                Press((Button)view.FindName("SaveDraft"));
                await Wait(()=>input.Text=="" && Item(notes,"网站无法确认时保留的原文")!=null,"offline widget note retained");
                var pendingId=(string)Prop(Item(notes,"网站无法确认时保留的原文"),"Id")!;
                var folder=(string)typeof(Haoduoyu.OriginalUi.OriginalUiWindow).GetProperty("WidgetDraftsFolder",
                    BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(main)!;
                using var pending=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder,pendingId+".json")));
                if(File.Exists(Path.Combine(folder,id+".json")) || pending.RootElement.GetProperty("text").GetString()!="网站无法确认时保留的原文")
                    throw new IOException("Successful and unconfirmed notes were not distinguished");
                await Wait(()=>((Button)view.FindName("NoticeIcon")).ToolTip?.ToString()?.Contains("重试")==true && Descendants<TextBlock>(view).Any(t=>t.IsVisible && t.Text=="未同步"),"failed row and retry icon");
                var scroll=(ScrollViewer)view.FindName("NoteScroll");
                var badge=Descendants<TextBlock>(notes).First(t=>t.IsVisible && t.Text=="未同步");
                badge.BringIntoView();scroll.UpdateLayout();
                await Task.Delay(200);
                var point=badge.TranslatePoint(new Point(0,0),scroll);
                if(point.Y<0 || point.Y+badge.ActualHeight>scroll.ActualHeight)throw new IOException("Unsynced badge outside visible scroll area");
                Shot(Path.Combine(directory,"widget-note-unsynced.png"));
            } finally {File.Delete(flag);}
            Click((Button)view.FindName("NoticeIcon"));
            // 提示只留 5 秒，图标和「未同步」要等列表重读完才收；两样都要看到，但不要求在同一刻。
            await Wait(()=>((TextBlock)view.FindName("WidgetFeedback")).Text.Contains("已传到网站"),"retry confirmed");
            await Wait(()=>!((Button)view.FindName("NoticeIcon")).IsVisible &&
                !Descendants<TextBlock>(notes).Any(t=>t.IsVisible && t.Text=="未同步"),"pending badge cleared after retry");
            var resent=await evaluate("fetch('/api/v1/note-entries?category=life&date='+new Date(Date.now()+28800000).toISOString().slice(0,10),{cache:'no-store'}).then(r=>r.json()).then(r=>r.data)");
            if(resent.GetProperty("entries").EnumerateArray().Count(n=>n.GetProperty("text").GetString()=="网站无法确认时保留的原文")!=1)
                throw new IOException("Retry must leave exactly one copy on the website");
            ((ScrollViewer)view.FindName("NoteScroll")).ScrollToEnd();await Task.Delay(150);
            Shot(Path.Combine(directory,"widget-note-retried.png"));
            await SplitEditors(main,widget,view,input,directory);
            input.Text="重开挂件后继续写";
            widget.Close();
            main.Caption.Widget.IsChecked=true;
            await Wait(()=>Widget!=null && Widget!=widget,"reopened widget");
            widget=Widget!;
            view=(FrameworkElement)widget.Content;
            Click((RadioButton)view.FindName("NoteTab"));
            var quick=(TextBox)view.FindName("DraftBox");
            await Wait(()=>quick.IsVisible && quick.Text=="重开挂件后继续写","persistent note draft");
            var source=PresentationSource.FromVisual(quick)!;
            quick.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,source,0,System.Windows.Input.Key.Return)
                {RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent});
            await Wait(()=>quick.Text=="","quick note queued on Enter");
            for(int n=0;;n++){
                var day=await evaluate("haoduoyuDesktop.readNotes({category:'life',date:new Date(Date.now()+28800000).toISOString().slice(0,10)})");
                var count=day.GetProperty("entries").EnumerateArray().Count(note=>note.GetProperty("text").GetString()=="重开挂件后继续写");
                if(count==1)break;
                if(count>1 || n>=60)throw new IOException("Quick note did not sync exactly once");
                await Task.Delay(200);
            }
            rows=(ItemsControl)view.FindName("TodoRows");
            await Wait(()=>rows.Items.Count>0,"reopened todo list");
            Click((RadioButton)view.FindName("TodoTab"));
            input=quick;
            input.Text="合成带标签待办";
            Press((Button)view.FindName("SaveDraft"));
            await Wait(()=>Item(rows,"合成带标签待办")!=null && input.Text=="","tagged todo saved");
            var taggedId=(string)Prop(Item(rows,"合成带标签待办"),"Id")!;
            var label=Descendants<Button>(RowView(rows,"合成带标签待办")).Single(b=>b.Name=="Label");
            Click(label);
            var remark=(TextBox)view.FindName("TodoRemark");
            await Wait(()=>remark.IsVisible,"expanded todo editor");
            widget.Activate();
            await Wait(()=>remark.Focus() && remark.IsKeyboardFocusWithin,"caret in inline editor");
            remark.Text="挂件合成备注";
            await Wait(()=>quick.Focus() && quick.IsKeyboardFocusWithin,"leave inline editor");
            for(int n=0;;n++){
                var day=await evaluate("haoduoyuDesktop.readTodos(new Date(Date.now()+28800000).toISOString().slice(0,10))");
                if(day.GetProperty("items").EnumerateArray().Any(r=>r.GetProperty("id").GetString()==taggedId && r.TryGetProperty("note",out var note) && note.GetString()=="挂件合成备注"))break;
                if(n>=60)throw new IOException("Inline note not confirmed: "+((TextBlock)view.FindName("RemarkStatus")).Text+" editor="+remark.Text+" rows="+day.GetRawText());
                await Task.Delay(200);
            }
            Click((Button)view.FindName("FocusUnlimited"));
            Click((Button)view.FindName("RowFocus"));
            async Task<JsonElement> Session(string status){
                for(int n=0;n<80;n++){
                    var state=await evaluate("haoduoyuDesktop.focusCurrent()");
                    var session=state.GetProperty("session");
                    if(session.ValueKind==JsonValueKind.Object && session.GetProperty("status").GetString()==status)return session;
                    await Task.Delay(200);
                }
                throw new IOException("Missing focus state "+status);
            }
            var running=await Session("running");
            if(running.GetProperty("planned_seconds").ValueKind!=JsonValueKind.Null || running.GetProperty("todo_id").GetString()!=taggedId || !string.IsNullOrEmpty(running.GetProperty("label").GetString()))
                throw new IOException("Website focus was not associated with selected todo without a focus label");
            await Wait(()=>((Button)view.FindName("FocusPause")).IsVisible,"running website focus");
            widget.Activate();widget.UpdateLayout();await Task.Delay(250);
            Shot(Path.Combine(directory,"widget-shared-running.png"));
            Click((Button)view.FindName("FocusPause"));
            var paused=await Session("paused");
            await Wait(()=>Equals(((Button)view.FindName("FocusPause")).Content,"继续"),"paused in widget");
            widget.Activate();widget.UpdateLayout();await Task.Delay(250);
            Shot(Path.Combine(directory,"widget-shared-paused.png"));
            using var secondDevice=new HttpClient(new HttpClientHandler {UseProxy=false,AllowAutoRedirect=false})
                {BaseAddress=new Uri("https://haoduoyu.xyz/api/v1/")};
            secondDevice.DefaultRequestHeaders.Add("X-Public-Business","1");
            var deviceState=await secondDevice.GetFromJsonAsync<JsonElement>("focus/current");
            var observed=deviceState.GetProperty("data").GetProperty("session");
            if(observed.GetProperty("id").GetGuid()!=paused.GetProperty("id").GetGuid() || observed.GetProperty("status").GetString()!="paused")
                throw new IOException("Second device did not see the paused session");
            using var resume=await secondDevice.PostAsJsonAsync("focus/sessions/"+observed.GetProperty("id").GetGuid()+"/resume",
                new {version=observed.GetProperty("version"),device="合成第二设备"});
            resume.EnsureSuccessStatusCode();
            await Wait(()=>Equals(((Button)view.FindName("FocusPause")).Content,"暂停"),"resumed on another device");
            widget.Activate();widget.UpdateLayout();await Task.Delay(250);
            Shot(Path.Combine(directory,"widget-shared-resumed.png"));
            Click((Button)view.FindName("FocusEnd"));
            for(int n=0;;n++){
                var state=await evaluate("haoduoyuDesktop.focusCurrent()");
                if(state.GetProperty("session").ValueKind==JsonValueKind.Null)break;
                if(n>=60)throw new IOException("Website focus did not finish");
                await Task.Delay(200);
            }
            widget.Activate();widget.UpdateLayout();await Task.Delay(250);
            Shot(Path.Combine(directory,"widget-shared-ended.png"));
            File.WriteAllText(Path.Combine(directory,"widget-live-notes.txt"),"当天碎碎念经独立网站请求读回，失败时以原 ID 留存本机。");
            File.WriteAllText(Path.Combine(directory,"widget-live-focus.txt"),"挂件按待办启动并暂停专注，第二设备继续同一会话，挂件读回并结束。");
        } finally {widget.Close();}
    }

    private static async Task SplitEditors(Window main,Window widget,FrameworkElement view,TextBox input,string directory){
        var origin=widget.PointToScreen(new Point(0,0));
        var corner=widget.PointToScreen(new Point(widget.ActualWidth,widget.ActualHeight));
        area=System.Drawing.Rectangle.Intersect(System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(widget).Handle).Bounds,
            System.Drawing.Rectangle.FromLTRB((int)origin.X-12,(int)origin.Y-12,(int)corner.X+12,(int)corner.Y+12));
        foreach(var mode in new[]{"Light","Dark"}){
            var set=widget.GetType().GetMethod("SetAppearance")!;
            set.Invoke(widget,[Enum.Parse(set.GetParameters()[0].ParameterType,mode)]);
            Click((RadioButton)view.FindName("TodoTab"));input.Text="待办草稿";
            await Task.Delay(400);Shot(Path.Combine(directory,"08-todo-"+mode+".png"));

            widget.Hide();
            main.Activate();
            System.Windows.Forms.SendKeys.SendWait("^%n");
            await Wait(()=>widget.IsVisible && input.IsKeyboardFocusWithin && ((RadioButton)view.FindName("NoteTab")).IsChecked==true,"global note shortcut");
            if(input.Text.Length!=0)throw new IOException("Todo draft leaked into notes");
            // CopyFromScreen reads a composed frame, after the WPF focus and appearance transitions.
            await Task.Delay(400);Shot(Path.Combine(directory,"08-shortcut-"+mode+".png"));
            input.Text="想到一半";
            Click((RadioButton)view.FindName("TodoTab"));
            if(input.Text!="待办草稿")throw new IOException("Todo draft lost");
            input.Clear();Click((RadioButton)view.FindName("NoteTab"));
            if(input.Text!="想到一半")throw new IOException("Note draft lost");
            await Task.Delay(400);Shot(Path.Combine(directory,"08-note-draft-"+mode+".png"));
            Click((Button)view.FindName("CategoryChip"));await Task.Delay(400);
            Shot(Path.Combine(directory,"09-category-"+mode+".png"));Click((Button)view.FindName("CategoryChip"));
            input.Clear();
        }
    }
    internal static async Task Upgraded(Haoduoyu.OriginalUi.OriginalUiWindow main,string directory){
        main.Caption.Widget.IsChecked=true;await Wait(()=>Widget!=null,"upgraded widget");
        var widget=Widget!;var view=(FrameworkElement)widget.Content;
        T Find<T>(string id) where T:FrameworkElement=>(T)view.FindName(id);
        try{
            await Wait(()=>Find<ItemsControl>("TodoRows").Items.Count>0,"upgraded tasks");
            await SplitEditors(main,widget,view,Find<TextBox>("DraftBox"),directory);
            Click(Find<RadioButton>("TodoTab"));
            async Task Capture(string state){
                var method=widget.GetType().GetMethod("SetAppearance")!;
                foreach(var mode in new[]{"Light","Dark"}){
                    method.Invoke(widget,[Enum.Parse(method.GetParameters()[0].ParameterType,mode)]);
                    widget.UpdateLayout();
                    await Task.Delay(450);
                    Shot(Path.Combine(directory,$"11-{state}-{mode}.png"));
                }
            }
            var record = Find<Button>("RecordButton");
            var timer = Find<TextBlock>("RecordingClock");
            async Task RecordShots(string state) {
                var appearance = widget.GetType().GetMethod("SetAppearance")!;
                foreach (var mode in new[]{"Light","Dark"}) {
                    appearance.Invoke(widget,[Enum.Parse(appearance.GetParameters()[0].ParameterType,mode)]);
                    widget.UpdateLayout();
                    if (!record.IsVisible || !record.IsEnabled) throw new IOException("Missing widget recording control");
                    await Task.Delay(450);
                    Shot(Path.Combine(directory,$"12-{state}-{mode}.png"));
                }
            }
            await Capture("timed");
            var unlimited = Find<Button>("FocusUnlimited");
            Click(unlimited);
            if (Find<Button>("FocusLess").IsVisible || Find<TextBlock>("FocusDuration").IsVisible ||
                Find<Button>("FocusMore").IsVisible || !unlimited.IsVisible || !Equals(unlimited.Content,"不限时 ✓"))
                throw new IOException("Unlimited selection must hide the minute controls");
            await Capture("selected");
            var today=Find<TextBlock>("FocusToday").Text;
            Click(Find<Button>("FocusStart"));
            await Wait(()=>Find<TextBlock>("FocusClock").IsVisible && Find<TextBlock>("FocusClock").Text.StartsWith("已专注 00:"),"website count up");
            await Task.Delay(TimeSpan.FromSeconds(62));await Capture("running");
            Click(Find<Button>("FocusEnd"));
            await Wait(()=>Find<Button>("FocusStart").IsVisible && Find<TextBlock>("FocusToday").Text!=today,"website total increased");
            await Capture("stopped");
            Click(unlimited);
            await RecordShots("todo");
            Click(Find<RadioButton>("NoteTab"));
            await RecordShots("note");
            Click(record);
            await Wait(()=>timer.IsVisible && timer.Text.StartsWith("● 00:") && timer.Text!="● 00:00","widget recording timer");
            await RecordShots("recording");
            Click(record);
            await Wait(()=>System.Windows.Automation.AutomationProperties.GetName(record)=="开始录音" && record.IsEnabled,"widget recording saved");
            Click(Find<RadioButton>("TodoTab"));
        }finally{widget.Close();}
    }

    private sealed class EvidenceClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
        // Advancing the evidence clock advances monotonic time by the same amount.
        public override long GetTimestamp() => Now.UtcTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private static async Task FocusEvidence(Window main, Window widget, FrameworkElement view, string directory, string theme)
    {
        T Find<T>(string name) where T : FrameworkElement => (T)view.FindName(name);
        var clock = new EvidenceClock();
        var clockProperty = main.GetType().GetProperty("FocusClock", BindingFlags.Instance | BindingFlags.NonPublic)!;
        clockProperty.SetValue(main, clock);
        try {
            if (theme == "light") {
                Click(Find<Button>("More"));
                Click(Find<Button>("AppearanceLight"));
                await Task.Delay(300);
            }
            if (theme == "dark") {
                Click(Find<Button>("More"));
                Click(Find<CheckBox>("FocusSound"));
                Find<Popup>("MoreMenu").IsOpen = false;
            }
            Click(Find<Button>("FocusMore"));
            Click(Find<Button>("FocusLess"));
            if (Find<TextBlock>("FocusDuration").Text != "30 分钟") throw new Exception("Focus duration step failed");
            Shot(Path.Combine(directory, $"focus-{theme}-ready.png"));
            Click(Find<Button>("FocusStart"));
            clock.Now += TimeSpan.FromMinutes(12.5);
            await Wait(() => Find<TextBlock>("FocusClock").Text == "17:30", "running focus");
            await Task.Delay(150);
            Shot(Path.Combine(directory, $"focus-{theme}-running.png"));
            Click(Find<Button>("FocusPause"));
            clock.Now += TimeSpan.FromMinutes(8);
            if (!Equals(Find<Button>("FocusPause").Content, "继续")) throw new Exception("Pause failed");
            Click(Find<Button>("CollapseButton"));
            await Wait(() => Find<TextBlock>("CapsuleFocus").IsVisible, "focus capsule");
            if (!Find<TextBlock>("CapsuleFocus").Text.Contains("暂停 17:30")) throw new Exception("Paused capsule lost countdown");
            var collapse = widget.GetType().GetMethod("SetCollapsed")!;
            collapse.Invoke(widget, new object[]{false});
            Click(Find<Button>("FocusPause"));
            clock.Now += TimeSpan.FromMinutes(17.5);
            await Wait(() => Find<TextBlock>("FocusHeading").Text == "专注结束", "completed focus notification");
            await Task.Delay(250);
            Shot(Path.Combine(directory, $"focus-{theme}-finished.png"));
            Windows.UI.Notifications.ToastNotification? ReadToast() => Windows.UI.Notifications.ToastNotificationManager.History.GetHistory("HaoduoyuDesktopPreview")
                .FirstOrDefault(item => item.Tag == "widget-focus" &&
                    (((string?)System.Xml.Linq.XElement.Parse(item.Content.GetXml()).Element("audio")?.Attribute("silent") == "true") == (theme == "dark")));
            await Wait(() => ReadToast()?.Content.GetXml().Contains("专注结束") == true, "Windows notification history");
            var toast = ReadToast()!;
            File.WriteAllText(Path.Combine(directory, $"focus-{theme}-toast.xml"), toast.Content.GetXml());
            if (!Find<Button>("FocusAgain").IsVisible) throw new Exception("Finished focus did not offer five more minutes");
            Click(Find<Button>("FocusAgain"));
            await Wait(() => Find<TextBlock>("FocusClock").Text == "05:00" && Find<TextBlock>("FocusDuration").Text == "30 分钟", "five more minutes");
            if (Find<Button>("FocusAgain").IsVisible) throw new Exception("Five more minutes stayed visible while running");
            Click(Find<Button>("FocusEnd"));
            await Wait(() => Find<Button>("FocusStart").IsVisible, "ended extra focus");
            Click(Find<Button>("FocusMore"));
            Click(Find<Button>("FocusUnlimited"));
            if(Find<Button>("FocusMore").IsVisible || Find<Button>("FocusLess").IsVisible ||
                Find<TextBlock>("FocusDuration").IsVisible || !Equals(Find<Button>("FocusUnlimited").Content,"不限时 ✓"))throw new IOException("Invalid unlimited selection");
            await Task.Delay(200);Shot(Path.Combine(directory,$"11-unlimited-{theme}.png"));
            var previousTotal=Find<TextBlock>("FocusToday").Text;
            Click(Find<Button>("FocusStart"));clock.Now+=TimeSpan.FromSeconds(754);
            await Wait(()=>Find<TextBlock>("FocusClock").Text.Contains("00:12:34"),"unlimited elapsed time");
            Shot(Path.Combine(directory,$"11-running-{theme}.png"));
            Click(Find<Button>("FocusEnd"));
            await Wait(()=>Find<Button>("FocusStart").IsVisible && previousTotal!=Find<TextBlock>("FocusToday").Text,"elapsed time banked");
            Shot(Path.Combine(directory,$"11-ended-{theme}.png"));
            Click(Find<Button>("FocusUnlimited"));
            if(!Find<Button>("FocusMore").IsVisible || !Find<Button>("FocusLess").IsVisible ||
                !Find<TextBlock>("FocusDuration").IsVisible || Find<TextBlock>("FocusDuration").Text!="35 分钟" ||
                !Equals(Find<Button>("FocusUnlimited").Content,"不限时"))throw new IOException("Timed selection lost the previous minutes");
            Click(Find<Button>("FocusLess"));
        } finally { clockProperty.SetValue(main, TimeProvider.System); }
    }

    internal static async Task Run(Window main,Func<string,Task<JsonElement>> js,string directory)
    {
        const string toggle="chrome.webview.postMessage('haoduoyu-open-native-sticky')";
        await js(toggle);
        await Wait(()=>Widget!=null,"open");
        var window=Widget!;
        var view=(FrameworkElement)window.Content;
        T Find<T>(string name) where T:FrameworkElement => (T)view.FindName(name);
        var record=Find<Button>("RecordButton");
        if(!record.IsVisible || !record.IsEnabled || System.Windows.Automation.AutomationProperties.GetName(record)!="开始录音")
            throw new Exception("Installed widget has no accessible recording button");
        var rows=Find<ItemsControl>("TodoRows");
        try { await Wait(()=>rows.Items.Count>0 && rows.IsEnabled,"loaded tasks"); }
        catch (InvalidDataException) {
            var model=view.DataContext;
            Console.Error.WriteLine($"Widget projection count={rows.Items.Count}, enabled={rows.IsEnabled}, date={model.GetType().GetProperty("Date")?.GetValue(model)}, status={model.GetType().GetProperty("Status")?.GetValue(model)}");
            throw;
        }
        window.Left=105;window.Top=90;window.Width=350;window.Height=430;
        await Task.Delay(250);
        var origin=window.PointToScreen(new Point(0,0));
        var scale=PresentationSource.FromVisual(window)!.CompositionTarget!.TransformToDevice.M11;
        static int Even(double value)=>((int)Math.Ceiling(value)+1)/2*2; // H.264 needs even sizes
        area=new System.Drawing.Rectangle((int)origin.X-28,(int)origin.Y-28,Even(350*scale+56),Even(430*scale+56));
        var path=Path.Combine(directory,"widget-frames");
        Directory.CreateDirectory(path);
        var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(140)};
        int frames=0;
        timer.Tick+=(_,_)=>{
            try{Shot(Path.Combine(path,$"frame-{frames:D4}.png"));frames++;}
            catch(Exception){/* A skipped frame only shortens the recording. */}
        };
        timer.Start();
        try{
            await RefuseMaximize(window);
            Press(Find<Button>("Pin"));await Wait(()=>window.Topmost,"pinned");
            await Task.Delay(450);
            Snap(directory,"pinned");
            await FocusEvidence(main,window,view,directory,"light");
            Press(Find<Button>("More"));
            await Wait(()=>Find<Popup>("MoreMenu").IsOpen,"appearance choices");
            Snap(directory,"about-light");
            Press(Find<Button>("AppearanceDark"));
            await Wait(()=>Equals(window.GetType().GetProperty("Appearance")?.GetValue(window)?.ToString(),"Dark"),"dark theme");
            await Task.Delay(300);
            Snap(directory,"dark");
            await FocusEvidence(main,window,view,directory,"dark");
            var initial=rows.Items.Count;
            var draft=Find<TextBox>("DraftBox");
            var save=Find<Button>("SaveDraft");
            main.Hide(); // the same visibility state as closing the workbench to its tray
            draft.Text="挂件录屏合成待办";Press(save);
            await Wait(()=>draft.Text=="" && rows.Items.Count==initial+1,"saved while workbench hidden");
            Click(Find<RadioButton>("NoteTab"));
            await Wait(()=>Find<ItemsControl>("NoteRows").Items.Count>0,"notes from the main store");
            Press(Find<Button>("CategoryChip"));
            await Wait(()=>Equals(Prop(view.DataContext,"NoteWork"),true),"work note selected");
            draft.Text="挂件录屏工作碎碎念";await Task.Delay(250);Snap(directory,"note");
            Press(save);await Wait(()=>draft.Text=="","note saved");
            await js("window.haoduoyuCapture({kind:'note',id:crypto.randomUUID(),date:new Date(Date.now()+8*3600000).toISOString().slice(0,10),text:'主窗口合成碎碎念'})");
            await Wait(()=>Item(Find<ItemsControl>("NoteRows"),"主窗口合成碎碎念")!=null,"note-only change in the main window");
            Click(Find<RadioButton>("TodoTab"));
            await Wait(()=>Find<ScrollViewer>("TodoScroll").IsVisible,"back to todo capture");
            await Task.Delay(500);
            main.Show();
            var seen=await js("window.widgetEvidenceRead()");
            if(seen.GetProperty("note").GetString()!="挂件录屏工作碎碎念" || !seen.GetProperty("todo").GetBoolean())
                throw new Exception("Main local API did not observe widget records.");
            await js("window.haoduoyuCapture({kind:'todo',id:crypto.randomUUID(),date:new Date(Date.now()+8*3600000).toISOString().slice(0,10),text:'主窗口合成待办'})");
            await Wait(()=>rows.Items.Count==initial+2,"reverse sync");
            // A background refresh can rebuild the row views at any time; resolve the row again
            // after scrolling. A hover only decorates the snapshot, so it never fails the run.
            async Task Reveal(string text){
                for(int attempt=0;attempt<5;attempt++){
                    try{
                        ((FrameworkElement)RowView(rows,text)).BringIntoView();await Task.Delay(250);
                        Hover((FrameworkElement)RowView(rows,text));await Task.Delay(300);
                        return;
                    }catch(Exception e) when(e is InvalidOperationException or InvalidDataException){await Task.Delay(150);}
                }
                Console.Error.WriteLine("Widget row "+text+" kept re-rendering; snapshot taken without hover.");
            }
            await Reveal("主窗口合成待办");Snap(directory,"hover");
            object? model=view.DataContext;
            bool Idle()=>Equals(Prop(model,"Busy"),false);
            // Tick a row the way a mouse does; it leaves the pending tab and the main store sees it completed.
            await Wait(Idle,"idle before completing");
            Click(Descendants<CheckBox>(RowView(rows,"挂件录屏合成待办")).Single());
            await Wait(()=>Item(rows,"挂件录屏合成待办")==null && rows.Items.Count==initial+1,"completed row left the pending tab");
            await Task.Delay(300);
            // +1 on a counted row written by the main window.
            await js("window.widgetEvidenceCounted()");
            await Wait(()=>Equals(Prop(Item(rows,"挂件录屏计次"),"CanCount"),true) && Idle(),"counted row from the main window");
            Press(Descendants<Button>(RowView(rows,"挂件录屏计次")).Single(button=>Equals(button.Content,"+1")));
            await Wait(()=>Equals(Prop(Item(rows,"挂件录屏计次"),"Note"),"2/∞ 次"),"+1 counted");
            var counted=await js("window.widgetEvidenceRead()");
            if(!counted.GetProperty("completed").GetBoolean() || counted.GetProperty("counted").GetString()!="2/∞ 次")
                throw new Exception("Main local API did not observe the widget's completion or +1.");
            await Reveal("挂件录屏计次");Snap(directory,"count");
            var bounds=new Rect(window.Left,window.Top,window.ActualWidth,window.ActualHeight);
            window.Close(); await Wait(()=>Widget==null,"close");
            if(!main.IsVisible)throw new Exception("Closing widget hid the workbench");
            await js(toggle);await Wait(()=>Widget!=null,"reopen");
            await Task.Delay(350);
            var reopened=Widget!;
            if(!Equals(reopened.GetType().GetProperty("Appearance")?.GetValue(reopened)?.ToString(),"Dark"))throw new Exception("Widget appearance was lost.");
            if(!reopened.Topmost || Math.Abs(reopened.Left-bounds.Left)>3 || Math.Abs(reopened.Top-bounds.Top)>3 ||
                Math.Abs(reopened.ActualWidth-bounds.Width)>3 || Math.Abs(reopened.ActualHeight-bounds.Height)>3)
                throw new Exception("Widget bounds or pin did not survive reopening.");
            var reopenedView=(FrameworkElement)reopened.Content;
            Press((Button)reopenedView.FindName("CollapseButton"));
            await Wait(()=>reopened.ActualHeight<40,"collapsed before closing");
            reopened.Left=140; reopened.Top=120;
            await Task.Delay(250);
            var capsuleBounds=new Rect(reopened.Left,reopened.Top,reopened.ActualWidth,reopened.ActualHeight);
            reopened.Close();await Wait(()=>Widget==null,"closed capsule");
            await js(toggle);await Wait(()=>Widget!=null && Widget.ActualHeight is > 0 and < 40,"reopened capsule");
            var restored=Widget!;
            if(Math.Abs(restored.Left+restored.ActualWidth-capsuleBounds.Right)>3 || Math.Abs(restored.Top-capsuleBounds.Top)>3)
                throw new Exception("The capsule lost its saved position.");
            var restoredView=(FrameworkElement)restored.Content;
            var capsule=(FrameworkElement)restoredView.FindName("Capsule");
            capsule.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(capsule)!,0,System.Windows.Input.Key.Return){RoutedEvent=UIElement.KeyDownEvent});
            await Wait(()=>Math.Abs(restored.ActualWidth-bounds.Width)<3 && Math.Abs(restored.ActualHeight-bounds.Height)<3,"original expanded size");
            Press((Button)restoredView.FindName("More"));
            var menu=(Popup)restoredView.FindName("MoreMenu");
            await Wait(()=>menu.IsOpen,"placement menu");
            Snap(directory,"about-dark");
            var corner=(ComboBox)restoredView.FindName("CornerChoice");
            corner.SelectedIndex=4;
            Click((CheckBox)restoredView.FindName("DesktopChoice"));
            await Wait(()=>Equals(Prop(restored,"DesktopLayer"),true) && !restored.Topmost,"desktop layer clears pin");
            restored.Close();
            await Wait(()=>Widget==null,"desktop widget closed");
            await js(toggle);
            await Wait(()=>Widget is {IsVisible:true} && Equals(Prop(Widget,"DesktopLayer"),true) &&
                Prop(Widget,"Corner")?.ToString()=="BottomRight","desktop layer and corner restored");
            var desk=Widget!;
            Press((Button)((FrameworkElement)desk.Content).FindName("Pin"));
            await Wait(()=>desk.Topmost && Equals(Prop(desk,"DesktopLayer"),false),"pin leaves the desktop layer");
            desk.Close();
        }finally{timer.Stop();main.Show();}
    }
}
