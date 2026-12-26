using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Forms;
using Haoduoyu.OriginalUi;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Drawing=System.Drawing;
using PixelFormat=System.Drawing.Imaging.PixelFormat;
using WpfPoint=System.Windows.Point;

internal sealed class LiveCapture(OriginalUiWindow window,string directory)
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h,out Rect r);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h,IntPtr hdc,uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X,Y; public uint Data,Flags,Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public MouseInput Mouse; }
    [DllImport("user32.dll",SetLastError=true)] private static extern uint SendInput(uint count,Input[] events,int size);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll",SetLastError=true)]
    private static extern bool SetWindowPos(IntPtr hwnd,IntPtr insertAfter,int left,int top,int width,int height,uint flags);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    private IntPtr Handle=>new WindowInteropHelper(window).Handle;
    // The control instance never changes; a DPI change can briefly re-template the window, so keep the first one found.
    // The same harness also runs against previously released composition-based installers.
    private FrameworkElement? browser;
    private FrameworkElement Browser=>browser??=FindBrowser(window)??throw new Exception("Missing installed WebView2");
    private static FrameworkElement? FindBrowser(DependencyObject parent){
        if(parent is FrameworkElement element && element is IWebView2)return element;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=FindBrowser(VisualTreeHelper.GetChild(parent,i));if(child!=null)return child;}
        return null;
    }
    private readonly Stopwatch time=Stopwatch.StartNew();
    private readonly List<(long time,string name)> frames=[];
    private bool stop;
    internal void Mark(string message){
        Console.WriteLine(message);
        File.AppendAllText(Path.Combine(directory,"timeline.txt"),time.ElapsedMilliseconds+" ms  "+message+Environment.NewLine);
    }
    internal double Zoom => ((IWebView2)Browser).ZoomFactor;
    internal double NativeScale => GetDpiForWindow(Handle)/96d;
    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X,Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Placement { public int Length, Flags, Show; public Pt Min, Max; public Rect Normal; }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr window,ref Placement placement);
    internal void VerifyRestoredPosition(JsonElement saved){
        var p=new Placement{Length=Marshal.SizeOf<Placement>()};
        if(!GetWindowPlacement(Handle,ref p) || Math.Abs(p.Normal.Left-saved.GetProperty("Left").GetInt32())>2 ||
            Math.Abs(p.Normal.Top-saved.GetProperty("Top").GetInt32())>2 ||
            Math.Abs(p.Normal.Right-saved.GetProperty("Right").GetInt32())>2 ||
            Math.Abs(p.Normal.Bottom-saved.GetProperty("Bottom").GetInt32())>2)
            throw new InvalidDataException("Restored window bounds differ from saved workspace coordinates");
    }
    internal void Geometry(string state,bool check){
        var browser=Browser;var start=browser.PointToScreen(new WpfPoint(0,0));var end=browser.PointToScreen(new WpfPoint(browser.ActualWidth,browser.ActualHeight));
        var work=Screen.FromHandle(Handle).WorkingArea;
        Mark($"{state}: WebView2 {start}..{end}; monitor work area {work}; native DPI {GetDpiForWindow(Handle)}");
        if(check && (start.X<work.Left-1||start.Y<=work.Top||end.X>work.Right+1||end.Y>work.Bottom+1))
            throw new Exception("Maximized client crosses work area or native caption");
    }
    [DllImport("user32.dll")] private static extern void keybd_event(byte key,byte scan,uint flags,UIntPtr extra);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    internal async Task CheckSnap(){
        window.Activate();
        SetForegroundWindow(Handle);
        keybd_event(0x5B,0,0,UIntPtr.Zero); // Win+Left
        keybd_event(0x25,0,0,UIntPtr.Zero);
        keybd_event(0x25,0,2,UIntPtr.Zero);
        keybd_event(0x5B,0,2,UIntPtr.Zero);
        await Task.Delay(650);
        var screen=Screen.FromHandle(Handle).WorkingArea;
        GetWindowRect(Handle,out var actual);
        if (Math.Abs(actual.Left-screen.Left)<=12 && Math.Abs(actual.Right-actual.Left-screen.Width/2)<=16) {
            Geometry("Windows shell Win+Left snap",false);
            return;
        }
        Mark("Runner did not offer Windows shell snap; checking half-width layout separately.");

        var work=SystemParameters.WorkArea;
        window.Left=work.Left;window.Top=work.Top;window.Width=work.Width/2;window.Height=work.Height;
        await Task.Delay(250);
        Geometry("half-width work area",false);
    }
    private WpfPoint? pointer;
    internal void MoveCursor(double x,double y) => MoveSystemPointer(Browser.PointToScreen(new WpfPoint(x,y)));

    internal void LeaveClient(bool outsideWindow) {
        var client=Browser.PointToScreen(new WpfPoint());
        var monitor=Screen.FromHandle(Handle).Bounds;
        MoveSystemPointer(outsideWindow ? new WpfPoint(monitor.Right-10,monitor.Bottom-3) :
            new WpfPoint(client.X+Browser.ActualWidth/2,Math.Max(monitor.Top+1,client.Y-10)));
    }

    private void MoveSystemPointer(WpfPoint target) {
        var desktop=SystemInformation.VirtualScreen;
        var move=new MouseInput{
            X=(int)Math.Round((target.X-desktop.Left)*65535/(desktop.Width-1)),
            Y=(int)Math.Round((target.Y-desktop.Top)*65535/(desktop.Height-1)),
            Flags=0xC001 // MOVE | VIRTUALDESK | ABSOLUTE, through Windows hit testing
        };
        if(SendInput(1,new[]{new Input{Mouse=move}},Marshal.SizeOf<Input>())!=1)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        pointer=target;
    }
    // Use the installed control's actual screen origin, including overlay and DPI.
    internal void HoverAt(IWebView2 view,double cssX,double cssY){
        var screen=((FrameworkElement)view).PointToScreen(new WpfPoint(cssX*view.ZoomFactor,cssY*view.ZoomFactor));
        if(!SystemInformation.VirtualScreen.Contains((int)screen.X,(int)screen.Y))
            throw new IOException("Click outside the screen");
        MoveSystemPointer(screen);
    }
    internal void ClickCursor(){
        var buttons=new[]{new Input{Mouse=new MouseInput{Flags=2}},new Input{Mouse=new MouseInput{Flags=4}}};
        if(SendInput(2,buttons,Marshal.SizeOf<Input>())!=2)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }
    // PrintWindow supplies the real nonclient surface. WebView2 supplies its composited pixels.
    // GDI desktop grabbing alone is unreliable on a hosted runner without a visible desktop.
    private async Task<Bitmap> Capture(IWebView2? overlay=null,FrameworkElement? foreground=null){
        GetWindowRect(Handle,out var r);int w=Math.Max(1,r.Right-r.Left),h=Math.Max(1,r.Bottom-r.Top);
        var result=new Bitmap(w,h,PixelFormat.Format32bppRgb);
        using var g=Graphics.FromImage(result);
        var hdc=g.GetHdc();try{PrintWindow(Handle,hdc,2);}finally{g.ReleaseHdc(hdc);}
        if(window.Content is FrameworkElement root && root.ActualWidth>0 && root.ActualHeight>0){
            var location=root.PointToScreen(new WpfPoint());var dpi=VisualTreeHelper.GetDpi(root);
            var paint=new RenderTargetBitmap(Math.Max(1,(int)Math.Round(root.ActualWidth*dpi.DpiScaleX)),Math.Max(1,(int)Math.Round(root.ActualHeight*dpi.DpiScaleY)),
                dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
            paint.Render(root);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(paint));using var stream=new MemoryStream();encoder.Save(stream);stream.Position=0;
            using var native=new Bitmap(stream);g.DrawImageUnscaled(native,(int)location.X-r.Left,(int)location.Y-r.Top);
        }
        if(window.Ready.IsCompletedSuccessfully && Browser.IsVisible && (foreground!=null || !(window.Content is System.Windows.Controls.Grid layers && layers.Children.Count>1 && layers.Children[^1] is System.Windows.Controls.Border { IsVisible:true }))){
            using var stream=new MemoryStream();
            await (overlay?.CoreWebView2??window.Core).CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);stream.Position=0;
            using var web=new Bitmap(stream);
            var browser=(FrameworkElement?)overlay??Browser;var start=browser.PointToScreen(new WpfPoint());var end=browser.PointToScreen(new WpfPoint(browser.ActualWidth,browser.ActualHeight));
            // Preserve the live WPF card already painted above the browser surface.
            var clip=g.Save();
            if(foreground!=null){
                var top=foreground.PointToScreen(new WpfPoint());
                var bottom=foreground.PointToScreen(new WpfPoint(foreground.ActualWidth,foreground.ActualHeight));
                g.ExcludeClip(Drawing.Rectangle.FromLTRB((int)top.X-r.Left,(int)top.Y-r.Top,(int)bottom.X-r.Left,(int)bottom.Y-r.Top));
            }
            g.DrawImage(web,new Drawing.Rectangle((int)start.X-r.Left,(int)start.Y-r.Top,(int)Math.Round(end.X-start.X),(int)Math.Round(end.Y-start.Y)));
            g.Restore(clip);
        }
        if(pointer is {} p)Cursors.Default.Draw(g,new Drawing.Rectangle((int)p.X-r.Left,(int)p.Y-r.Top,24,24));
        return result;
    }
    internal async Task Still(string name,IWebView2? overlay=null,FrameworkElement? foreground=null){using var image=await Capture(overlay,foreground);image.Save(Path.Combine(directory,name+".png"),ImageFormat.Png);}
    internal async Task Record(){
        var frameDir=Path.Combine(directory,"frames");Directory.CreateDirectory(frameDir);
        while(!stop){
            var started=time.ElapsedMilliseconds;
            using var shot=await Capture();
            using var video=new Bitmap(1366,768,PixelFormat.Format24bppRgb);using var g=Graphics.FromImage(video);
            g.Clear(Drawing.Color.FromArgb(52,55,58));
            var screen=Screen.FromHandle(Handle).Bounds;double scale=Math.Min(1366d/screen.Width,768d/screen.Height);
            GetWindowRect(Handle,out var r);
            var dest=new Drawing.Rectangle((int)((r.Left-screen.Left)*scale),(int)((r.Top-screen.Top)*scale),(int)(shot.Width*scale),(int)(shot.Height*scale));
            g.InterpolationMode=InterpolationMode.HighQualityBilinear;g.DrawImage(shot,dest);
            var name=$"f{frames.Count:D5}.jpg";video.Save(Path.Combine(frameDir,name),ImageFormat.Jpeg);
            frames.Add((started,name));await Task.Delay(75);
        }
        if(frames.Count<12)throw new Exception("Too few live frames");
        using var list=File.CreateText(Path.Combine(frameDir,"list.txt"));
        for(int i=0;i<frames.Count;i++){
            list.WriteLine($"file '{frames[i].name}'");
            list.WriteLine(FormattableString.Invariant($"duration {((i+1<frames.Count?frames[i+1].time:time.ElapsedMilliseconds)-frames[i].time)/1000d:F3}"));
        }
        list.WriteLine($"file '{frames[^1].name}'");
    }
    internal async Task Stop(Task recording){stop=true;await recording;}
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hwnd,uint msg,IntPtr wParam,string lParam);
    internal async Task Matrix(CoreWebView2 core){
        pointer=null;
        using(var live=await Capture()){
            GetWindowRect(Handle,out var outer);
            var work=Screen.FromHandle(Handle).WorkingArea;
            var visible=Drawing.Rectangle.Intersect(new Drawing.Rectangle(outer.Left,outer.Top,live.Width,live.Height),work);
            visible.Offset(-outer.Left,-outer.Top);
            using var cropped=live.Clone(visible,PixelFormat.Format24bppRgb);
            cropped.Save(Path.Combine(directory,"actual-maximized.png"));
        }
        var monitor=Screen.FromHandle(Handle);
        using var settings=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        var previousTheme=settings.GetValue("AppsUseLightTheme");
        var originalDpi=GetDpiForWindow(Handle);
        ((IWebView2)Browser).ZoomFactor=1;
        async Task VerifyPageCaption(){
            if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000) || SystemParameters.HighContrast)return;
            var channels=JsonSerializer.Deserialize<int[]>(await core.ExecuteScriptAsync(
                """getComputedStyle(document.body).backgroundColor.match(/\d+/g).map(Number)"""))!;
            // Sample the native caption's left padding, before the icon. At high DPI
            // the middle of the caption may contain a command label.
            var target=Drawing.Color.FromArgb(channels[0],channels[1],channels[2]);
            var actual=Drawing.Color.Empty;
            for(int n=0;n<8;n++){
                GetWindowRect(Handle,out var outer);
                var point=window.Caption.PointToScreen(new WpfPoint(5,window.Caption.ActualHeight/2));
                using var frame=await Capture();
                actual=frame.GetPixel((int)point.X-outer.Left,(int)point.Y-outer.Top);
                if(Math.Abs(actual.R-target.R)<=2 && Math.Abs(actual.G-target.G)<=2 && Math.Abs(actual.B-target.B)<=2)return;
                await Task.Delay(90);
            }
            throw new Exception($"Painted native caption {actual}, page {target}");
        }
        async Task<bool> ApplyScale(int scale) {
            await RunnerDisplay.SetScale(scale);
            var expected=scale*96/100;
            for(int i=0;i<24;i++){
                var wpfDpi=VisualTreeHelper.GetDpi(Browser).PixelsPerInchX;
                var dpr=JsonSerializer.Deserialize<double>(await core.ExecuteScriptAsync("devicePixelRatio"));
                if(GetDpiForWindow(Handle)==expected && Math.Abs(wpfDpi-expected)<1 && Math.Abs(dpr-scale/100d)<.02){
                    Mark($"System scale {scale}%: Win32={expected}, WPF={wpfDpi}, WebView2 DPR={dpr}, app zoom={Zoom}");
                    return true;
                }
                await Task.Delay(100);
            }
            return false;
        }
        try {
            foreach(var (width,height) in new[]{(1366,768),(1920,1080)})
            foreach(var scale in new[]{125,150}){
                var restoreMode=RunnerDisplay.TrySize(monitor.DeviceName,width,height)
                    ?? throw new Exception($"Windows does not offer {width}x{height}");
                Action? restoreLargerMode=null;
                try{
                    await Task.Delay(600);
                    var kind="native";
                    if(!await ApplyScale(scale)){
                        // Windows clamps this runner's 768-line monitor to 125%. Keep real 144 DPI
                        // throughout the HWND, its nonclient frame, WPF and WebView2. Only constrain
                        // the available desktop area on the larger Windows display.
                        if((width,height,scale)!=(1366,768,150))
                            throw new Exception($"Windows did not apply {scale}% to the {width}x{height} window");
                        restoreLargerMode=RunnerDisplay.TrySize(monitor.DeviceName,1920,1080)
                            ?? throw new Exception("A larger display mode is required for real 144 DPI");
                        await Task.Delay(600);
                        if(!await ApplyScale(scale))throw new Exception("Windows failed to reach native 144 DPI");
                        kind="window";
                    }
                    foreach(var theme in new[]{"light","dark"}){
                        settings.SetValue("AppsUseLightTheme",theme=="light"?1:0);
                        SendMessage(Handle,0x1A,IntPtr.Zero,"ImmersiveColorSet");
                        core.Profile.PreferredColorScheme=theme=="dark"?CoreWebView2PreferredColorScheme.Dark:CoreWebView2PreferredColorScheme.Light;
                        await Task.Delay(350);
                        var current=Screen.FromHandle(Handle);
                        var area=current.Bounds;
                        if(kind=="window"){
                            // Model the available dimensions on the actual maximized HWND. Preserve
                            // the native nonclient margins and verify where its WebView2 really ends.
                            var workArea=current.WorkingArea;
                            area=new Drawing.Rectangle(workArea.Left,workArea.Top,width,height);
                            window.WindowState=WindowState.Normal;
                            window.WindowState=WindowState.Maximized;
                            await Task.Delay(150);
                            GetWindowRect(Handle,out var outer);
                            if(!SetWindowPos(Handle,IntPtr.Zero,outer.Left,outer.Top,
                                outer.Right-outer.Left-(workArea.Width-width),outer.Bottom-outer.Top-(workArea.Height-height),0x14))
                                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                            await Task.Delay(250);
                            var end=Browser.PointToScreen(new WpfPoint(Browser.ActualWidth,Browser.ActualHeight));
                            if(!IsZoomed(Handle) || Math.Abs(end.X-area.Right)>1 || Math.Abs(end.Y-area.Bottom)>1)
                                throw new Exception($"Maximized-window simulation did not reach {area}, WebView2 ends at {end}, maximized={IsZoomed(Handle)}");
                        }
                        if(area.Width!=width || area.Height!=height)throw new Exception($"Expected {width}x{height} {kind}, got {area}");
                        await VerifyPageCaption();
                        Geometry($"{kind} {width}x{height} {scale}% {theme}",true);
                        using var whole=await Capture();
                        using var screen=new Bitmap(width,height,PixelFormat.Format24bppRgb);
                        using var g=Graphics.FromImage(screen);
                        g.CopyFromScreen(area.Location,Drawing.Point.Empty,area.Size);
                        var work=current.WorkingArea;
                        g.SetClip(new Drawing.Rectangle(work.Left-area.Left,work.Top-area.Top,work.Width,work.Height));
                        GetWindowRect(Handle,out var r);
                        g.DrawImageUnscaled(whole,r.Left-area.Left,r.Top-area.Top);
                        screen.Save(Path.Combine(directory,$"{kind}-{width}x{height}-system{scale}-{theme}-{GetDpiForWindow(Handle)}dpi.png"));
                    }
                }finally{
                    restoreLargerMode?.Invoke();restoreMode();
                    await Task.Delay(400);
                }
            }
            // Even a future site theme change must reach the native frame without restarting Windows.
            await core.ExecuteScriptAsync("document.body.style.backgroundColor='rgb(31, 36, 42)'");
            await VerifyPageCaption();
            await core.ExecuteScriptAsync("document.body.style.removeProperty('background-color')");
            await VerifyPageCaption();
            Mark("Native caption matched the website and followed a page-theme change");
        }finally{
            await RunnerDisplay.SetScale((int)Math.Round(originalDpi*100d/96));
            for(int i=0;i<35 && GetDpiForWindow(Handle)!=originalDpi;i++)await Task.Delay(100);
            if(GetDpiForWindow(Handle)!=originalDpi)throw new Exception("Windows display scale was not restored");
            if(previousTheme is null)settings.DeleteValue("AppsUseLightTheme",false);
            else settings.SetValue("AppsUseLightTheme",previousTheme);
            SendMessage(Handle,0x1A,IntPtr.Zero,"ImmersiveColorSet");
        }
        // The runner owns a single display. Exercise CSS viewport and device pixel ratio in its real
        // maximized WebView2; record the actual native monitor separately, without inventing DPI evidence.
        foreach(var theme in new[]{"light","dark"})foreach(var size in new[]{(1366,768),(1920,1080)})foreach(var scale in new[]{1.25,1.5}){
            core.Profile.PreferredColorScheme=theme=="dark"?CoreWebView2PreferredColorScheme.Dark:CoreWebView2PreferredColorScheme.Light;
            await core.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia",JsonSerializer.Serialize(new{features=new[]{new{name="prefers-color-scheme",value=theme}}}));
            await core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",JsonSerializer.Serialize(new{
                width=(int)Math.Ceiling(size.Item1/scale),height=(int)Math.Ceiling(size.Item2/scale),deviceScaleFactor=scale,mobile=false}));
            await Task.Delay(180);
            var data=await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot",JsonSerializer.Serialize(new{
                format="png",captureBeyondViewport=true,clip=new{x=0,y=0,width=size.Item1/scale,height=size.Item2/scale,scale=1}}));
            using var doc=JsonDocument.Parse(data);var png=Convert.FromBase64String(doc.RootElement.GetProperty("data").GetString()!);
            using var image=new Bitmap(new MemoryStream(png));
            if(image.Width!=size.Item1 || image.Height!=size.Item2)throw new InvalidDataException($"Unexpected matrix dimensions {image.Width}x{image.Height}");
            File.WriteAllBytes(Path.Combine(directory,$"client-{size.Item1}x{size.Item2}-{scale*100}-{theme}.png"),png);
        }
        await core.CallDevToolsProtocolMethodAsync("Emulation.clearDeviceMetricsOverride","{}");
    }
}
