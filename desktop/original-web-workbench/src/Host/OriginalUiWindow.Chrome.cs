using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    // The system owns the entire non-client area, including resize, drag, snap and caption buttons.
    private readonly Grid windowSurface = new();
    // 开屏沿用图标的暖白底，标题栏跟随网站皮肤。
    private readonly Border splash = CreateSplash();
    private static Border CreateSplash()
    {
        Brush paper=SystemParameters.HighContrast?SystemColors.WindowBrush:new SolidColorBrush(Color.FromRgb(250,247,239));
        var brand=new StackPanel { HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
            Margin=new Thickness(0,16,0,0) }; // 下面那行字占 32，鱼仍在原来的高度
        brand.Children.Add(new PencilFish());
        return new Border {Background=paper,Child=brand};
    }
    // 开屏等久了才出现的一行字，位置一直留着，出现时鱼不会跳。
    private readonly TextBlock splashText=new(){Height=24,Margin=new Thickness(0,8,0,0),FontSize=14,HorizontalAlignment=HorizontalAlignment.Center,
        Visibility=Visibility.Hidden,Foreground=SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(98,94,86))};
    private bool revealed;
    private bool surfaceClosed;
    private int userZoom=100;
    private int pageRgb=0xF7F6F2; // Website --color-background (sketch skin) until its stylesheet has loaded.
    private static readonly int[] ZoomLevels=[75,85,100,110,125,150,175,200];
    private string WindowFile => Path.Combine(Path.GetDirectoryName(profileDirectory)!,"window-placement.json");
    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X,Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Placement { public int Length,Flags,Show; public Pt Min,Max; public Rect Normal; }
    private sealed record SavedWindow(int Left,int Top,int Right,int Bottom,bool Maximized,int Zoom);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hwnd,ref Placement p);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hwnd,ref Placement p);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);

    private bool loadingOffscreen;
    /// <summary>The workbench has not been on screen this session (widget-only sign-in), so there is
    /// no new position, size or maximized state to remember.</summary>
    private bool workbenchUnseen;
    private Placement? deferredPlacement;
    private System.Windows.Point? visibleOrigin;
    /// <summary>Load the workbench unseen: off-screen, without a taskbar button or focus. Its page,
    /// local database and sync start as usual; the window itself appears only when asked for.</summary>
    internal void LoadOffscreen()
    {
        loadingOffscreen=true; workbenchUnseen=true; ShowActivated=false; ShowInTaskbar=false;
        visibleOrigin=new System.Windows.Point(Left,Top);
        Left=SystemParameters.VirtualScreenLeft-Width-400; Top=SystemParameters.VirtualScreenTop-Height-400;
    }
    /// <summary>Leave the off-screen load: back where its first show belongs, with a taskbar button.</summary>
    private void EndOffscreen(bool placed=false)
    {
        if(!loadingOffscreen)return;
        loadingOffscreen=false;
        // A remembered placement already moved the window; the default position would only flash.
        if(visibleOrigin is {} origin && !placed){Left=origin.X;Top=origin.Y;}
        visibleOrigin=null;
        ShowActivated=true; ShowInTaskbar=true;
    }
    /// <summary>Hide the loaded off-screen workbench until it is asked for.</summary>
    private void ParkOffscreenWindow()
    {
        if(!loadingOffscreen)return;
        Hide();
        EndOffscreen();
    }
    /// <summary>Apply the remembered placement before the workbench first appears (after a widget-only
    /// launch). A hidden window is moved while still hidden, so it never shows at the default position.</summary>
    private bool ApplyDeferredPlacement()
    {
        if(deferredPlacement is not {} p)return false;
        deferredPlacement=null;
        var hwnd=new WindowInteropHelper(this).Handle;
        if(hwnd==IntPtr.Zero)return false;
        if(IsVisible){SetWindowPlacement(hwnd,ref p);return true;}
        var maximized=p.Show==3;
        p.Show=0; // SW_HIDE: set the restored bounds without showing anything yet.
        SetWindowPlacement(hwnd,ref p);
        if(maximized)WindowState=WindowState.Maximized;
        return true;
    }

    private void InitializeWindowSurface(UIElement content)
    {
        if (content is DockPanel dock) { DockPanel.SetDock(caption, Dock.Top); dock.Children.Insert(0, caption); }
        // The caption row stays usable while the page loads: the startup surface starts below it.
        splash.Margin = new Thickness(0, WorkbenchCaption.RowHeight, 0, 0);
        ((Panel)splash.Child).Children.Add(splashText);
        windowSurface.Children.Add(content);windowSurface.Children.Add(splash);Content=windowSurface;
        InstallCaption();
        Background=splash.Background;
        browser.DefaultBackgroundColor=SystemParameters.HighContrast
            ? System.Drawing.SystemColors.Window : System.Drawing.Color.FromArgb(255,247,246,242);
        SourceInitialized+=(_,_)=>{
            ApplyCaptionMaterial();
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            source?.AddHook(OnCaptionSettingsChanged);
            if(recoveryWorkspace is not null || !File.Exists(WindowFile))return;
            try {
                var saved=JsonSerializer.Deserialize<SavedWindow>(File.ReadAllText(WindowFile));
                if(saved is null || saved.Right<=saved.Left || saved.Bottom<=saved.Top)return;
                if(ZoomLevels.Contains(saved.Zoom))userZoom=saved.Zoom;
                var p=new Placement{Length=Marshal.SizeOf<Placement>(),Show=saved.Maximized?3:1,
                    Normal=new Rect{Left=saved.Left,Top=saved.Top,Right=saved.Right,Bottom=saved.Bottom}};
                // WINDOWPLACEMENT uses workspace coordinates. Windows relocates a disconnected monitor.
                // A workbench loading unseen (widget-only launch) applies it on its first real show.
                if(loadingOffscreen)deferredPlacement=p;
                else SetWindowPlacement(new WindowInteropHelper(this).Handle,ref p);
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){}
        };
        Closing+=(_,_)=>SavePlacement();
        SystemParameters.StaticPropertyChanged+=OnSystemLookChanged;
        Closed += (_, _) => {
            surfaceClosed = true;
            SystemParameters.StaticPropertyChanged -= OnSystemLookChanged;
        };
    }
    private IntPtr OnCaptionSettingsChanged(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int settingChanged = 0x001A, themeChanged = 0x031A;
        if (message is settingChanged or themeChanged) ApplyCaptionMaterial();
        return IntPtr.Zero;
    }

    private void OnSystemLookChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e)=>Dispatcher.InvokeAsync(ApplyCaptionMaterial);
    private void ApplyCaptionMaterial(){
        var hwnd=new WindowInteropHelper(this).Handle;
        int red=pageRgb>>16, green=(pageRgb>>8)&255, blue=pageRgb&255;
        bool systemColors=SystemParameters.HighContrast;
        caption.ApplyPalette(Color.FromRgb((byte)red,(byte)green,(byte)blue),systemColors);
        if(hwnd==IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10,0,17763))return;
        int dark=!systemColors && red*299+green*587+blue*114<128000 ? 1 : 0;
        int darkAttribute=OperatingSystem.IsWindowsVersionAtLeast(10,0,19041)?20:19;
        DwmSetWindowAttribute(hwnd,darkAttribute,ref dark,sizeof(int));
        if (OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)) {
            int caption=systemColors ? -1 : red | (green<<8) | (blue<<16);
            DwmSetWindowAttribute(hwnd,35,ref caption,sizeof(int)); // DWMWA_CAPTION_COLOR uses COLORREF.
        }
        if (OperatingSystem.IsWindowsVersionAtLeast(10,0,22621)) {
            int material=systemColors || SystemParameters.IsRemoteSession?1:2;
            DwmSetWindowAttribute(hwnd,38,ref material,sizeof(int));
        }
    }
    private void SavePlacement(){
        // A session that never showed the workbench must not overwrite its remembered placement.
        if(recoveryWorkspace is not null || workbenchUnseen || loadingOffscreen || deferredPlacement is not null)return;
        var p=new Placement{Length=Marshal.SizeOf<Placement>()};
        if(!GetWindowPlacement(new WindowInteropHelper(this).Handle,ref p))return;
        try{
            var r=p.Normal;var s=new SavedWindow(r.Left,r.Top,r.Right,r.Bottom,p.Show==3 || p.Show==2 && (p.Flags&2)!=0,userZoom);
            var tmp=WindowFile+".tmp";Directory.CreateDirectory(Path.GetDirectoryName(WindowFile)!);
            File.WriteAllText(tmp,JsonSerializer.Serialize(s));File.Move(tmp,WindowFile,true);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
    }
    private async Task RevealLoadedPageAfterTimeoutAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (!surfaceClosed && !Dispatcher.HasShutdownStarted) RevealContent();
    }
    private bool revealing;
    private void RevealContent(){
        if(surfaceClosed || failed)return;
        // Native WebView2 windows always paint over WPF siblings, regardless of Panel.ZIndex.
        // Keep the editor and retry buttons visible throughout offline recovery, including reloads.
        var covered=false;
#if DESKTOP_PRODUCTION
        covered=websiteError is not null;
#endif
        if(!covered && !revealed && windowSurface.Children.Contains(splash)){
            if(!revealing)_=RevealFirstFrameAsync();
            return;
        }
        CompleteReveal(covered);
    }
    private void CompleteReveal(bool covered=false){
        browser.Margin=default;
        browser.Visibility=covered ? Visibility.Hidden : Visibility.Visible;
        if(revealed)return;
        revealed=true;
        _=ShowWidgetTipSoonAsync();
        windowSurface.Children.Remove(splash);
    }
    // Resolves once the browser reports that real content has been presented, not merely that the DOM is ready.
    private const string FirstFrame = """
        new Promise(done => {
          const drawn = () => performance.getEntriesByName('first-contentful-paint').length > 0;
          const settle = () => requestAnimationFrame(() => requestAnimationFrame(() => done(true)));
          if (drawn()) return settle();
          new PerformanceObserver((_, watch) => { if (drawn()) { watch.disconnect(); settle(); } }).observe({ type: 'paint', buffered: true });
        })
        """;
    /// <summary>网页是原生窗口，一显示就盖住开屏，而它隐藏时一帧也不画。先让它在窗口可视区外画出第一帧，再换上来，中间不露空白。
    /// 两秒还没画出来（例如窗口最小化）就照旧直接显示，不把主人挡在开屏外。</summary>
    private async Task RevealFirstFrameAsync(){
        revealing=true;
        try {
            var aside=SystemParameters.VirtualScreenWidth+1;
            browser.Margin=new Thickness(-aside,0,aside,0);
            browser.Visibility=Visibility.Visible;
            windowSurface.UpdateLayout();
            var request=JsonSerializer.Serialize(new { expression=FirstFrame, awaitPromise=true, returnByValue=true });
            for(var end=Environment.TickCount64+2000; !surfaceClosed && !failed && !revealed;){
                var left=end-Environment.TickCount64;
                if(left<=0)break;
                try {
                    var reply=await Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",request).WaitAsync(TimeSpan.FromMilliseconds(left));
                    using var answer=JsonDocument.Parse(reply);
                    if(answer.RootElement.GetProperty("result").TryGetProperty("value",out var drawn) && drawn.ValueKind==JsonValueKind.True)break;
                } catch(Exception ex) when(ex is not OutOfMemoryException) {
                    // The page may be navigating. Ask the new document.
                }
                await Task.Delay(30);
            }
            if(surfaceClosed || failed || revealed)return;
            // From here on this is the ordinary reveal, with a page that already has something to show.
            CompleteReveal();
        } finally { revealing=false; }
    }
    private async Task ShowWidgetTipSoonAsync(){
        // Let the page settle on screen first; a widget-only launch shows it on the first ShowWorkspace.
        await Task.Delay(1200);
        if(!surfaceClosed && !Dispatcher.HasShutdownStarted)MaybeShowWidgetTip();
    }
    private void ShowChromeFailureContent(UIElement content){
        // Keep the caption (title, version, drag area) above the explanation.
        (caption.Parent as Panel)?.Children.Remove(caption);
        var failure=new DockPanel();DockPanel.SetDock(caption,Dock.Top);failure.Children.Add(caption);failure.Children.Add(content);
        windowSurface.Children.Clear();windowSurface.Children.Add(failure);
    }
    private static void OpenExternal(string url){
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme is not ("https" or "http") ||
            uri.Host=="haoduoyu.original-ui.invalid" || uri.UserInfo.Length>0)return;
        try{Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});}catch(System.ComponentModel.Win32Exception){}
    }
    private void ConnectWindowSurface(CoreWebView2 core){
        if(IsWorkbenchBundle)core.Settings.IsWebMessageEnabled=true;
        core.Settings.IsZoomControlEnabled=false;core.Settings.IsPinchZoomEnabled=false;
        browser.ZoomFactor=userZoom/100d;
        if (IsWorkbenchBundle) {
            ConnectCloseState(core);
            browser.MouseLeave += async (_, _) => {
                if (surfaceClosed || flushingClose || failed || !IsVisible || Dispatcher.HasShutdownStarted ||
                    !ready.Task.IsCompletedSuccessfully) return;
                try {
                    // Clear Chromium's hit target, including nested links and cards, on crossing the HWND.
                    await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                        """{"type":"mouseMoved","x":-1,"y":-1}""");
                } catch (Exception) {
                    // Hover cleanup is best effort. A failed renderer call must not escape the WPF event.
                }
            };
        }
#if DEBUG
        PreviewKeyDown += (_, e) => {
            if (e.Key == System.Windows.Input.Key.F12) { core.OpenDevToolsWindow(); e.Handled = true; }
        };
#endif
        core.ContextMenuRequested+=(_,e)=>{
            if(!e.ContextMenuTarget.IsEditable){e.Handled=true;return;}
            for(int i=e.MenuItems.Count-1;i>=0;i--)
                if(e.MenuItems[i].Name is not ("cut" or "copy" or "paste" or "selectAll" or "undo" or "redo"))e.MenuItems.RemoveAt(i);
        };
        core.WebMessageReceived+=(_,e)=>{
            if(e.Source!=core.Source || !RequestPolicy.IsDocumentNavigation(e.Source))return;
            var msg=e.WebMessageAsJson;
            if(msg.StartsWith("\"app-caption:",StringComparison.Ordinal) && msg.EndsWith('"') &&
                int.TryParse(msg.AsSpan(13,msg.Length-14),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out int rgb) && rgb is >=0 and <=0xFFFFFF && pageRgb!=rgb) {
                pageRgb=rgb;
                ApplyCaptionMaterial();
            }
            if(msg=="\"app-ready\"")RevealContent();
            if(msg=="\"app-refresh\""){
#if DESKTOP_PRODUCTION
                WakeWebsiteSync();
#endif
            }
            if(msg.StartsWith("\"app-zoom:",StringComparison.Ordinal) && msg.EndsWith('"') &&
                int.TryParse(msg.AsSpan(10,msg.Length-11),out var zoom) && ZoomLevels.Contains(zoom)){
                userZoom=zoom;browser.ZoomFactor=zoom/100d;SavePlacement();
            }
            if(msg=="\"app-zoom:get\"")core.PostWebMessageAsJson(JsonSerializer.Serialize(new {kind="app-zoom",value=userZoom}));
        };
    }
}
