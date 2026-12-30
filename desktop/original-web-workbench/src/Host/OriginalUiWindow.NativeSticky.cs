#if DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Haoduoyu.NativeSticky;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
#if DESKTOP_PRODUCTION
    private Recorder.WidgetRecorder? widgetRecorder;
#endif
    private GlassTodoWindow? stickyWindow;
    private Action? refreshWidget;
    /// <summary>The expanded rectangle, pin, appearance and whether the widget was folded into its capsule.
    /// A folded widget keeps its capsule at the expanded rectangle's top-right corner.</summary>
    private sealed record WidgetPlacement(int Left,int Top,int Right,int Bottom,bool Pinned, WidgetAppearance Appearance=WidgetAppearance.System, bool Collapsed=false, WidgetCorner Corner=WidgetCorner.Free,string? Monitor=null,bool DesktopLayer=false,bool ScreenPixels=false,bool AutoSnapped=false);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);
    private void RememberWidget(GlassTodoWindow window)
    {
        var file=Path.Combine(Path.GetDirectoryName(profileDirectory)!,"widget-placement.json");
        var placement=new Placement { Length=Marshal.SizeOf<Placement>(),Show=1 };
        var handle=new WindowInteropHelper(window);
        void Restore(WidgetPlacement saved)
        {
            if (saved.Right<=saved.Left || saved.Bottom<=saved.Top) return;
            if(saved.ScreenPixels){
                SetWindowPos(handle.Handle,0,saved.Left,saved.Top,saved.Right-saved.Left,saved.Bottom-saved.Top,0x14);
                return;
            }
            placement.Normal=new Rect { Left=saved.Left, Top=saved.Top, Right=saved.Right, Bottom=saved.Bottom };
            placement.Show=1;
            SetWindowPlacement(handle.Handle,ref placement);
        }
        WidgetPlacement? ReadPlacement()
        {
            Rect r;
            if(window.DesktopLayer){
                if(!GetWindowRect(handle.Handle,out r))return null;
            } else {
                if(!GetWindowPlacement(handle.Handle,ref placement))return null;
                r=placement.Normal;
            }
            if (!window.Collapsed) return new(r.Left,r.Top,r.Right,r.Bottom,window.Topmost,window.Appearance,false,window.Corner,window.MonitorName,window.DesktopLayerWanted,window.DesktopLayer,window.AutoSnapped);
            // Folded: save the size to open again, anchored at the capsule's top-right corner.
            var (width,height)=window.ExpandedPixels;
            return new(r.Right-width,r.Top,r.Right,r.Top+height,window.Topmost,window.Appearance,true,window.Corner,window.MonitorName,window.DesktopLayerWanted,window.DesktopLayer,window.AutoSnapped);
        }
        window.SourceInitialized+=(_,_)=>{
            try {
                if(File.Exists(file) && JsonSerializer.Deserialize<WidgetPlacement>(File.ReadAllText(file)) is {} saved) {
                    window.Topmost=saved.Pinned;
                    window.SetAppearance(saved.Appearance);
                    Restore(saved);
                    if (saved.Collapsed) window.SetCollapsed(true);
                    window.PlaceCorner(saved.Corner,saved.Monitor,saved.AutoSnapped);
                    if(saved.DesktopLayer)window.RestoreDesktopLayer();
                    window.EnsureOnScreen();
                }
            } catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) {}
            // The workbench stays a top-level HWND when the widget belongs to Explorer.
            var source=PresentationSource.FromVisual(this) as HwndSource;
            source?.AddHook(DisplayChanged);
            window.Closed+=(_,_)=>source?.RemoveHook(DisplayChanged);
        };
        IntPtr DisplayChanged(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            if(message is 0x007E or 0x02E0 or 0x001A)window.Dispatcher.InvokeAsync(window.DisplayLayoutChanged);
            return IntPtr.Zero;
        }
        void Save()
        {
            if (ReadPlacement() is not {} saved) return;
            try {
                File.WriteAllText(file+".tmp",JsonSerializer.Serialize(saved));
                File.Move(file+".tmp",file,true);
            } catch(Exception e) when(e is IOException or UnauthorizedAccessException) {}
        }
        window.Closing+=(_,_)=>Save();
        // Save as soon as a move, resize, pin or appearance change ends, not only on close:
        // a shutdown or crash must not lose the place the owner chose.
        window.Loaded+=(_,_)=>{ window.AppearanceChanged+=(_,_)=>Save(); window.PlacementChanged+=(_,_)=>Save(); };
    }
    private void EnableNativeStickyEntry(CoreWebView2 core)
    {
#if DESKTOP_PRODUCTION
        InitializeFocus();
#endif
        core.Settings.IsWebMessageEnabled = true;
        // The caption's 「挂件」 button: always visible once the page can serve the widget, from any page.
        caption.ShowWidgetButton(true);
        caption.Widget.IsEnabled = false;
        caption.WidgetToggleRequested += async () =>
        {
            try { await ToggleWidgetAsync(); }
            finally { UpdateWidgetButton(); }
        };
        Ready.ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully) Dispatcher.InvokeAsync(() => { caption.Widget.IsEnabled = WidgetDocument(); UpdateWidgetButton(); });
        }, TaskScheduler.Default);
        core.WebMessageReceived += async (_, message) =>
        {
            if (RequestPolicy.IsNativeStickyOpenRequest(message.WebMessageAsJson, message.Source, core.Source))
                await ToggleWidgetAsync();
            // The main window's own edits, and website notes the page has just read (shown read-only in the widget).
            else if (message.WebMessageAsJson is "\"haoduoyu:todo-local-change\"" or "\"haoduoyu:website-readonly-changed\"" &&
                message.Source==core.Source && RequestPolicy.IsDocumentNavigation(core.Source)) refreshWidget?.Invoke();
        };
    }

    /// <summary>The caption button, Ctrl+K and the tray all toggle here. A widget hidden from its own menu
    /// counts as closed: the next toggle shows it again.</summary>
    private Task ToggleWidgetAsync()
    {
        if (stickyWindow is null) return OpenNativeStickyAsync();
        if (!stickyWindow.IsVisible)
        {
            stickyWindow.Show();
            stickyWindow.Activate();
            UpdateWidgetButton();
            return Task.CompletedTask;
        }
        stickyWindow.Close();
        UpdateWidgetButton();
        return Task.CompletedTask;
    }

    /// <summary>The caption button is highlighted exactly while the widget is on screen.</summary>
    private void UpdateWidgetButton() => caption.SetWidgetOpen(stickyWindow is { IsVisible: true });
    internal bool WidgetOpen => stickyWindow is { IsVisible: true };

    private bool WidgetDocument() =>
#if DESKTOP_PRODUCTION
        LiveWebsite ? websiteReady && !loginPage && IsWebsite(Core.Source) :
#endif
        RequestPolicy.IsDocumentNavigation(Core.Source);

    private async Task OpenNativeStickyAsync(StickyViewModel? recovered=null,bool noteOnly=false)
    {
        if (!SupportsNativeData || recoveryStaging || failed || flushingClose || !noteOnly && (!ready.Task.IsCompletedSuccessfully || !WidgetDocument())) return;
        if (stickyWindow is not null) { stickyWindow.Activate(); return; }
        bool IsCurrent() => !failed && !flushingClose && !recoveryStaging && WidgetDocument();
        ILocalTodoTransport transport =
#if DESKTOP_PRODUCTION
            LiveWebsite ? new WebsiteStickyTransport(this) :
#endif
            new StickyTransport(GetDataBridge, IsCurrent, profileDirectory, async path =>
        {
            if (!IsCurrent()) return;
#if DESKTOP_PRODUCTION
            WakeWebsiteSync();
#endif
            var changeEvent=path.StartsWith("/note-entries/",StringComparison.Ordinal) ? "haoduoyu:native-note-committed" : "haoduoyu:native-todo-committed";
            await Core.ExecuteScriptAsync($"window.dispatchEvent(new Event('{changeEvent}'))")
                .WaitAsync(TimeSpan.FromSeconds(2));
        });
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var model = recovered ?? new StickyViewModel(new LocalTodoClient(transport), today);
        var window = new GlassTodoWindow(model) { Title = "好多鱼 · 桌面挂件" };
        window.OpenRequested += async (_, row) => {
#if DESKTOP_PRODUCTION
            ShowWorkspace();
#else
            Show(); if (WindowState==WindowState.Minimized) WindowState=WindowState.Normal; Activate();
#endif
            if (row is null || !IsCurrent()) return;
#if DESKTOP_PRODUCTION
            if (LiveWebsite) {
                try { await WebsiteCallAsync("openTodo", new { id=row.Id }); }
                catch (Exception ex) { MessageBox.Show(this,ex.Message); }
                return;
            }
#endif
            var detail=JsonSerializer.Serialize(new { id=row.Id, date=row.Date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture) });
            try { await Core.ExecuteScriptAsync($"window.dispatchEvent(new CustomEvent('haoduoyu:open-widget-row',{{detail:{detail}}}))"); }
            catch (InvalidOperationException) { /* Main window may be closing. */ }
        };
        ((GlassTodoView)window.Content).SetVersion(WorkbenchCaption.VersionLabel);
        ((GlassTodoView)window.Content).ReviewRequested += async (_, _) => {
#if DESKTOP_PRODUCTION
            if(LiveWebsite){
                var view=(GlassTodoView)window.Content;
                view.Feedback("正在重试…");
                await ReplayWidgetNotes();
                view.Feedback(WidgetSyncMessage(),transient:widgetFailures.Count==0);
                return;
            }
            ShowWorkspace();
#else
            Show(); if(WindowState==WindowState.Minimized) WindowState=WindowState.Normal; Activate();
#endif
            if (IsCurrent()) await Core.ExecuteScriptAsync("window.dispatchEvent(new Event('haoduoyu:review-widget-notes'))");
        };
#if DESKTOP_PRODUCTION
        AttachFocus((GlassTodoView)window.Content);
        widgetRecorder?.Attach(window);

#endif
        RememberWidget(window);
        stickyWindow = window;
#if DESKTOP_PRODUCTION
        window.IsVisibleChanged += (_, _) => {
            if(window.IsVisible && LiveWebsite && websiteReady && !loginPage)ScheduleFocusRefresh();
        };
#endif
        window.IsVisibleChanged += (_, _) => UpdateWidgetButton();
        // Changes are announced: the main page's own edits, website sync, the first website download and a
        // returning connection all call refreshWidget. The day token reads the local store, so it is read
        // only after such a notice, at midnight, or once a minute as a safety net (not every 2 seconds).
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        var polling = false;
        var noticed = true;
        var lastProbe = DateTime.MinValue;
        string? observed = null;
        long revision = 0, observedRevision = -1;

        async void RefreshIfChanged()
        {
            if (polling || model.Busy || !IsCurrent() || !window.IsVisible) return;
            var day = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
            if (!noticed && model.Date == day && DateTime.UtcNow - lastProbe < TimeSpan.FromMinutes(1)) return;
            polling = true;
            try
            {
                var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (model.Date != day) {
                    if (!await model.ChangeDateAsync(day)) return;
                    observed=null;
                }
                noticed = false;
                lastProbe = DateTime.UtcNow;
                var requestedRevision = revision;
                var token =
#if DESKTOP_PRODUCTION
                    LiveWebsite ? DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) :
#endif
                    await GetDataBridge().TryReadStickyDayTokenAsync(date);
                if (token is null) { noticed = true; return; }
                if ((token == observed && requestedRevision == observedRevision) || stickyWindow != window || !IsCurrent()) return;
                if (await model.RefreshAsync()) { observed = token; observedRevision = requestedRevision; }
                else noticed = true;
            }
            catch (Exception) { noticed = true; /* An unavailable read probe is retried on a later tick. */ }
            finally { polling = false; }
        }
        timer.Tick+=(_,_)=>RefreshIfChanged();
        // Note changes can leave the todo token unchanged, including changes announced during a read.
        refreshWidget=()=>{ revision++; noticed = true; RefreshIfChanged(); };
        window.Closed += (_, _) => {
            timer.Stop(); stickyWindow = null; refreshWidget=null;
            UpdateWidgetButton();
            if(window.DesktopLayerWanted && !window.CloseWasRequested && !Dispatcher.HasShutdownStarted && IsCurrent()){
                // Explorer destroyed the child HWND. Retain the model, draft and pending receipt.
                _ = Dispatcher.InvokeAsync(async ()=>await OpenNativeStickyAsync(model));
                return;
            }
#if DESKTOP_PRODUCTION
            if (closeWhenWidgetCloses && !IsVisible && readingWindow is null && roomWindow is null && !readingKept) {
                closeWhenWidgetCloses=false; exiting=true;
                Dispatcher.InvokeAsync(Close);
            }
#endif
        };
        try
        {
            window.Show();
        }
        catch (InvalidOperationException)
        {
            stickyWindow = null;
            UpdateWidgetButton();
            MessageBox.Show(this, "暂时无法打开桌面挂件。", "桌面挂件", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        UpdateWidgetButton();
#if DESKTOP_PRODUCTION
        if(LiveWebsite)await ConfigureWidgetEditors((GlassTodoView)window.Content);
        if (offline) NotifyWidgetConnection();
#endif
        await model.RefreshAsync();
        if (stickyWindow == window) timer.Start();
    }

#if DESKTOP_PRODUCTION
    /// <summary>Open the widget as soon as the page is ready (a widget-only launch, or its signal arriving
    /// before the page finished loading).</summary>
    private bool openWidgetWhenReady;
    /// <summary>Started by 「登录 Windows 时只显示桌面挂件」: the workbench loads unseen and only the
    /// widget appears. Closing the widget then exits, unless the tray keeps the workbench resident.</summary>
    internal void LaunchForWidget()
    {
        openWidgetWhenReady = true;
        LoadOffscreen();
        // A page that is slow or never ready must not leave an invisible process behind: show the
        // workbench, and still open the widget once the page is ready.
        var fallback = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        fallback.Tick += (_, _) => { fallback.Stop(); if (loadingOffscreen && !ready.Task.IsCompleted) ShowWorkspace(); };
        fallback.Start();
    }
    private async Task OpenWidgetWhenReadyAsync()
    {
        if (!openWidgetWhenReady) return;
        openWidgetWhenReady = false;
        try { await OpenNativeStickyAsync(); }
        catch (Exception) { /* Falls back to the workbench below. */ }
        // The owner asked for the workbench meanwhile (start menu, tray, the other sign-in entry): keep it.
        if (!loadingOffscreen) return;
        if (stickyWindow is null || failed) { ShowWorkspace(); return; }
        ParkOffscreenWindow();
        closeWhenWidgetCloses = !(tray is not null && preferences.Resident);
    }
    /// <summary>A widget-only launch while running: show the widget, leave the workbench as it is.</summary>
    internal void OpenWidgetFromLaunch()
    {
        if(loginPage){ShowWorkspace();return;}
        if (stickyWindow is not null) stickyWindow.Activate();
        else if (ready.Task.IsCompletedSuccessfully) _ = OpenNativeStickyAsync();
        else if (!ready.Task.IsCompleted) openWidgetWhenReady = true;
    }
#endif

    private bool TryCloseNativeSticky()
    {
        stickyWindow?.Close();
        if (stickyWindow is null) return true;
        stickyWindow.Activate();
        return false;
    }

    private sealed class StickyTransport(Func<TodoImportBridge> getBridge, Func<bool> isCurrent, string profile, Func<string,Task> notifyCommitted)
        : ILocalTodoTransport
    {
        private readonly string binding = profile + "|" + Guid.NewGuid().ToString("N");
        public string WorkspaceToken => isCurrent() ? binding : "";

        public async Task<JsonElement> CallAsync(string path, string method, JsonElement? body, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!isCurrent()) throw new LocalTodoApiException("WORKSPACE_CHANGED", true);
            try
            {
                var value = await getBridge().CallStickyTodoAsync(path, method, body);
                if (method != "GET")
                {
                    try { await notifyCommitted(path); }
                    catch { /* A paint notification cannot invalidate a committed transaction. */ }
                }
                return value;
            }
            catch (TodoImportException error) when (error.Code == "IDEMPOTENCY_CONFLICT")
            { throw new LocalTodoApiException("VERSION_CONFLICT", true); }
            catch (TodoImportException error) when (error.Code == "IMPORT_NOT_SENT")
            { throw new LocalTodoApiException("NOT_SENT", true); }
            // Each of these is a definite refusal: the local API or controller wrote nothing.
            catch (TodoImportException error) when (error.Code is "VERSION_CONFLICT" or "RECORD_DELETED" or
                "VALIDATION_ERROR" or "LOCAL_STORAGE_FAILURE" or "IMPORT_BAD_REQUEST" or "IMPORT_BUSY" or
                "NOTES_TODAY_ONLY" or "NOTES_LIMIT" or "NOT_FOUND" or "LABEL_UNAVAILABLE" or "LOCAL_NOT_SAVED")
            { throw new LocalTodoApiException(error.Code, true); }
        }
    }
}
#endif
