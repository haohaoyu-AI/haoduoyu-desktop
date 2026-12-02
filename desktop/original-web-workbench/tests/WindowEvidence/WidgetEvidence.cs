using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    internal static async Task Run(Window main,Func<string,Task<JsonElement>> js,string directory)
    {
        const string toggle="chrome.webview.postMessage('haoduoyu-open-native-sticky')";
        await js(toggle);
        await Wait(()=>Widget!=null,"open");
        var window=Widget!;
        var view=(FrameworkElement)window.Content;
        T Find<T>(string name) where T:FrameworkElement => (T)view.FindName(name);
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
            var appearance=Find<Button>("AppearanceMenu");
            Press(appearance);await Wait(()=>appearance.ContextMenu?.IsOpen==true,"appearance choices");
            var dark=appearance.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"深色"));
            ((IInvokeProvider)new MenuItemAutomationPeer(dark).GetPattern(PatternInterface.Invoke)).Invoke();
            await Wait(()=>Equals(window.GetType().GetProperty("Appearance")?.GetValue(window)?.ToString(),"Dark"),"dark theme");
            await Task.Delay(300);
            Snap(directory,"dark");
            var initial=rows.Items.Count;
            var draft=Find<TextBox>("DraftBox");
            var save=Find<Button>("SaveDraft");
            main.Hide(); // the same visibility state as closing the workbench to its tray
            draft.Text="挂件录屏合成待办";Press(save);
            await Wait(()=>draft.Text=="" && rows.Items.Count==initial+1,"saved while workbench hidden");
            Press(Find<Button>("Kind"));await Wait(()=>Find<ListBox>("Labels").Items.Count>0,"labels from the main store");
            Find<RadioButton>("WorkCategory").IsChecked=true;
            Find<ListBox>("Labels").SelectedIndex=0;
            draft.Text="挂件录屏工作碎碎念";await Task.Delay(250);Snap(directory,"note");
            Press(save);await Wait(()=>draft.Text=="","note saved");
            Press(Find<Button>("Kind"));
            await Wait(()=>Find<FrameworkElement>("NoteOptions").Visibility!=Visibility.Visible,"back to todo capture");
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
            reopened.Close();
        }finally{timer.Stop();main.Show();}
    }
}
