#if DESKTOP_PRODUCTION
using System.Text.Json;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

/// <summary>
/// 鼠标侧键、Alt+←、键盘上的返回键和 Esc 都走网站自己的返回（window.__haoduoyuBack）。
/// 键盘在网页里接，因为焦点在网页里时只有网页看得到完整的按键和输入法状态。
/// 鼠标在 WPF 里接，网页区域的鼠标消息本来就是从这里转进去的，在这里拦下，浏览器就不会自己再退一次。
/// </summary>
internal sealed partial class OriginalUiWindow
{
    // 同一下按键，Windows 可能再补一条系统返回命令（WM_APPCOMMAND）。来路不同又挨得很近的，只认先到的。
    private const int RepeatedBackMilliseconds = 400;
    private string backSource = "";
    private long backAt;

    private const string BackScript = """
        if(self===top && location.origin==='https://haoduoyu.xyz'){
          let source='',at=-1e9;
          const library=()=>!!document.documentElement?.hasAttribute('data-desktop-recordings-open');
          const back=from=>{
            const now=performance.now();
            if(from!==source && now-at<400)return;
            source=from;at=now;
            if(library())chrome.webview.postMessage('close-recordings');
            else window.__haoduoyuBack?.();
          };
          Object.defineProperty(window,'__desktopBack',{value:back});
          // Esc 只收网站自己还没有接 Esc 的几层，按完绝不换页。菜单、弹窗和输入法先用。
          const layers='#rl-dialog-layer [data-rl-action="cancel"],.rl-drop [data-rl-action="drop-no"],'+
            '#rl-rec-layer [data-rl-action="collapse"],.shell.menu-open,.module-menu[open]';
          let layer=null;
          addEventListener('keydown',e=>{
            layer=e.key==='Escape' && !document.querySelector('#overlay>*,.popover')?document.querySelector(layers):null;
          },true);
          addEventListener('keydown',e=>{
            if(!e.isTrusted || e.defaultPrevented || e.isComposing || e.keyCode===229 || e.repeat)return;
            if(e.key==='BrowserBack' || e.key==='ArrowLeft' && e.altKey && !e.ctrlKey && !e.shiftKey){
              e.preventDefault();back('key');return;
            }
            if(e.key!=='Escape')return;
            if(library()){
              if(!e.target.closest?.('input,textarea,[contenteditable=true]'))back('key');
              return;
            }
            const open=layer;
            if(open)setTimeout(()=>{if(document.querySelector(layers)===open && !document.querySelector('#overlay>*,.popover'))back('key')},0);
          });
        }
        """;

    private async Task InstallBackInputAsync(CoreWebView2 core)
    {
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BackScript);
        PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.XButton1) e.Handled = true; };
        PreviewMouseUp += (_, e) => {
            if (e.ChangedButton != MouseButton.XButton1) return;
            e.Handled = true;
            GoBack("mouse");
        };
    }

    /// <summary>记下刚才是谁返回的。返回 true 表示这是同一下操作的第二次通知。</summary>
    private bool RepeatedBack(string source)
    {
        var now = Environment.TickCount64;
        if (source != backSource && now - backAt < RepeatedBackMilliseconds) return true;
        backSource = source;
        backAt = now;
        return false;
    }

    internal async void GoBack(string source)
    {
        if (surfaceClosed || failed || !LiveWebsite || RepeatedBack(source)) return;
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        if (recordingPage is not null)
        {
            // 录音库先收它自己打开的小窗，再关上整页。还没画好时直接关。
            if (recordingPageReady) PostRecording(new { back = true }); else CloseRecordings();
            return;
        }
#endif
        if (!websiteReady || browser.CoreWebView2 is null) return;
        try { await Core.ExecuteScriptAsync("window.__desktopBack?.(" + JsonSerializer.Serialize(source) + ")"); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }
}
#endif
