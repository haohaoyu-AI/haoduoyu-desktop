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
    private void InstallCapture()
    {
        captureSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        if (captureSource is null) return;
        captureSource.AddHook(CaptureHook);
        try {
            if (File.Exists(CaptureSetting) && Enum.TryParse<Key>(File.ReadAllText(CaptureSetting), out var key)
                && QuickCaptureWindow.Keys.Contains(key)) captureKey = key;
        } catch (IOException) { }
        if (!BindCapture(captureKey)) SetWebsiteSyncStatus("快速记录快捷键已被占用。可从 Ctrl+K 打开快速记录，在设置页更换快捷键。");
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
        if (!BindCapture(key)) { BindCapture(captureKey); return false; }
        try { File.WriteAllText(CaptureSetting, key.ToString()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            UnregisterHotKey(captureSource.Handle, CaptureId); BindCapture(captureKey); return false;
        }
        captureKey = key; return true;
    }
    private IntPtr CaptureHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312 && wParam.ToInt32() == CaptureId) { handled = true; OpenCapture(); }
        return IntPtr.Zero;
    }
    private void OpenCapture()
    {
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
