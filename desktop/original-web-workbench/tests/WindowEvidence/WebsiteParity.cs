using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class WebsiteParity
{
    internal static async Task Compare(CoreWebView2 desktop, string evidence)
    {
        // Same runtime, same DPI, same isolated workspace. The comparison browser has no desktop scripts.
        var browser = new WebView2();
        var reference = new Window {Title="网站对照", Width=1100, Height=760, Content=browser,ShowActivated=false};
        reference.Show();
        try {
            await browser.EnsureCoreWebView2Async(desktop.Environment);
            foreach(var core in new[]{desktop,browser.CoreWebView2}) {
                await core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",
                    """{"width":1024,"height":660,"deviceScaleFactor":1,"mobile":false}""");
                core.Navigate("https://haoduoyu.xyz/?page=todos");
            }
            async Task<string> Snapshot(CoreWebView2 core,string file) {
                const string layout="""
                  (()=>{const text=document.querySelector('#todo-text'),rows=[...document.querySelectorAll('.daily-todo-row')];
                    if(!text || !rows.some(row=>row.innerText.includes("核对本周复盘指标")) ||
                       document.querySelectorAll(".todo-due-row").length < 2)return null;
                    return [...document.querySelectorAll('#site-nav,.workspace,#main,#todo-text,.daily-todo-row')].map(el=>{
                      const r=el.getBoundingClientRect(),s=getComputedStyle(el);
                      return [el.id||el.className,r.x,r.y,r.width,r.height,s.font,s.color,s.backgroundColor,el.matches('.daily-todo-row')?el.innerText:''];
                    });})()
                  """;
                for(int n=0;n<100;n++) {
                    if(await core.ExecuteScriptAsync(layout)!="null")break;
                    await Task.Delay(150);
                }
                await core.ExecuteScriptAsync("document.fonts.ready");
                var data=await core.ExecuteScriptAsync(layout);
                if(data=="null")throw new IOException("Synthetic todo page did not finish rendering");
                var screenshot=await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot","""{"format":"png","captureBeyondViewport":false}""");
                using var json=JsonDocument.Parse(screenshot);
                File.WriteAllBytes(Path.Combine(evidence,file+".png"),Convert.FromBase64String(json.RootElement.GetProperty("data").GetString()!));
                return data;
            }
            var expected=await Snapshot(browser.CoreWebView2,"网站今日页");
            var actual=await Snapshot(desktop,"桌面今日页");
            // Cached todos may render before the date toolbar finishes applying network state.
            // Compare both browsers again after repaint, preserving the full equality assertion.
            for(int i=0;i<5 && actual!=expected;i++){
                await Task.Delay(350);
                expected=await Snapshot(browser.CoreWebView2,"网站今日页");
                actual=await Snapshot(desktop,"桌面今日页");
            }
            if(await browser.CoreWebView2.ExecuteScriptAsync("typeof window.haoduoyuDesktop")!="\"undefined\"")
                throw new IOException("Ordinary website unexpectedly received the desktop bridge");
            File.WriteAllText(Path.Combine(evidence,"website-layout.txt"),expected+"\n"+actual);
            if(actual!=expected)throw new IOException("Website and desktop todo geometry, fonts or contents differ");
        } finally {
            reference.Close();
            browser.Dispose();
        }
    }
}
