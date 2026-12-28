#if DESKTOP_PRODUCTION
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
    private const int CaptureId = 0x41d1;
    private QuickCaptureWindow? captureWindow;
    private Key captureKey = Key.Space;
    private HwndSource? captureSource;
    private string CaptureSetting => Path.Combine(profileDirectory, "quick-capture-key.txt");
    #if DESKTOP_NATIVE_STICKY_CANDIDATE
    private const int NoteId=0x41d2, RecordId=0x41d3;
    private Key recordKey=Key.R;
    private string RecordSetting=>Path.Combine(profileDirectory,"record-key.txt");
    private bool BindRecorder(Key key)=>RegisterHotKey(captureSource!.Handle,RecordId,0x4003,(uint)KeyInterop.VirtualKeyFromKey(key));
    private bool recordTaken,noteTaken;
    private bool SetRecordKey(Key key)
    {
        if(captureSource==null)return false;
        UnregisterHotKey(captureSource.Handle,RecordId);
        if(!BindRecorder(key)){recordTaken=!BindRecorder(recordKey);return false;}
        try {File.WriteAllText(RecordSetting,key.ToString());recordKey=key;recordTaken=false;return true;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){UnregisterHotKey(captureSource.Handle,RecordId);recordTaken=!BindRecorder(recordKey);return false;}
    }
    private async Task FocusWidgetNote()
    {
        if(LiveWebsite && loginPage){ShowWorkspace();return;}
        if(stickyWindow==null)await OpenNativeStickyAsync(noteOnly:LiveWebsite);
        if(stickyWindow is not {} window)return;
        window.Show();window.SetCollapsed(false);window.Activate();
        ((Haoduoyu.NativeSticky.GlassTodoView)window.Content).FocusNote();
    }
#endif
    private bool captureTaken;
    private static string Shortcut(Key key)=>"Ctrl+Alt+"+(key==Key.Space?"空格":key.ToString());
    /// <summary>哪些快捷键被别的程序占着、现在按了没用。没有就是空的。</summary>
    private string ShortcutProblems()
    {
        var taken=new List<string>();
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        if(recordTaken)taken.Add($"录音快捷键 {Shortcut(recordKey)} 被其他程序占用，现在按了没用，请换一个。");
#endif
        if(captureTaken)taken.Add($"快速记录快捷键 {Shortcut(captureKey)} 被其他程序占用，现在按了没用，请换一个。");
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        if(noteTaken)taken.Add("挂件碎碎念快捷键 Ctrl+Alt+N 被其他程序占用，现在按了没用。");
        if(readingTaken)taken.Add("阅读小窗快捷键 Ctrl+Alt+B 被其他程序占用，现在按了没用。");
#endif
        return string.Join("\n",taken);
    }
    private void InstallCapture()
    {
        captureSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        if (captureSource is null) return;
        captureSource.AddHook(CaptureHook);
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        try {
            if(File.Exists(RecordSetting) && Enum.TryParse<Key>(File.ReadAllText(RecordSetting),out var saved) && saved is (Key.R or Key.M or Key.F9))recordKey=saved;
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ }
        recordTaken=!BindRecorder(recordKey);
        noteTaken=!RegisterHotKey(captureSource.Handle,NoteId,0x4003,0x4e);
        Closed+=(_,_)=>{UnregisterHotKey(captureSource.Handle,NoteId);UnregisterHotKey(captureSource.Handle,RecordId);};
#endif
        try {
            if (File.Exists(CaptureSetting) && Enum.TryParse<Key>(File.ReadAllText(CaptureSetting), out var key)
                && QuickCaptureWindow.Keys.Contains(key)) captureKey = key;
        } catch (IOException) { }
        captureTaken = !BindCapture(captureKey);
        Closed += (_, _) => {
            UnregisterHotKey(captureSource.Handle, CaptureId);
            captureSource.RemoveHook(CaptureHook);
            captureWindow?.Shutdown();
        };
    }
    private bool BindCapture(Key key) => RegisterHotKey(captureSource!.Handle, CaptureId, 0x4003,
        (uint)KeyInterop.VirtualKeyFromKey(key));
    private bool ChangeCaptureKey(Key key)
    {
        if (captureSource is null) return false;
        UnregisterHotKey(captureSource.Handle, CaptureId);
        if (!BindCapture(key)) { captureTaken = !BindCapture(captureKey); return false; }
        try { File.WriteAllText(CaptureSetting, key.ToString()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            UnregisterHotKey(captureSource.Handle, CaptureId); captureTaken = !BindCapture(captureKey); return false;
        }
        captureKey = key; captureTaken = false; return true;
    }
    private IntPtr CaptureHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312 && wParam.ToInt32() == CaptureId) { handled = true; OpenCapture(); }
        #if DESKTOP_NATIVE_STICKY_CANDIDATE
        if(msg==0x0312 && wParam.ToInt32()==NoteId){handled=true;_=FocusWidgetNote();}
        if(msg==0x0312 && wParam.ToInt32()==RecordId && widgetRecorder!=null){handled=true;_=ToggleRecordingFromShortcut();}
#endif
        // WM_APPCOMMAND 的「返回」：键盘和鼠标上的返回键在网页外按下时从这里来。
        if(msg==0x0319 && LiveWebsite && (((long)lParam>>16)&0xFFF)==1){handled=true;GoBack("command");return 1;}
        return IntPtr.Zero;
    }
    private void OpenCapture()
    {
        if(LiveWebsite && (loginPage || !websiteReady)){ShowWorkspace();return;}
        if (failed || flushingClose || !ready.Task.IsCompletedSuccessfully) return;
        captureWindow ??= new QuickCaptureWindow(SaveCaptureAsync);
        captureWindow.ShowEditor();
    }
    private async Task<bool> SaveCaptureAsync(string kind, string text, Guid id, string date)
    {
        if (LiveWebsite)
        {
            if (failed || flushingClose || !websiteReady) return false;
            var receipt = kind == "todo" ? await WebsiteCallAsync("createTodo",new {id,date,text}) :
                await WebsiteCallAsync("createNote",new {id,date,text,category="life",labels=new[]{"生活"}});
            return receipt.GetProperty("id").GetGuid()==id && receipt.GetProperty("date").ToString()==date && receipt.GetProperty("text").ToString()==text;
        }
        if (failed || flushingClose || !RequestPolicy.IsDocumentNavigation(Core.Source)) return false;
        var input = JsonSerializer.Serialize(new {kind,text,id,date});
        var response = await Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            JsonSerializer.Serialize(new {expression = $"globalThis.haoduoyuCapture({input})", awaitPromise = true, returnByValue = true}));
        using var json = JsonDocument.Parse(response);
        return json.RootElement.GetProperty("result").TryGetProperty("value", out var saved) && saved.ValueKind == JsonValueKind.True;
    }
}
#endif
