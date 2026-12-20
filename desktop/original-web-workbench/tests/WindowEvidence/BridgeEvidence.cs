using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Haoduoyu.OriginalUi;
using Microsoft.Web.WebView2.Wpf;

// Installed MSI, pinned web build and disposable D1 on the isolated Windows runner.
internal static class BridgeEvidence
{
    internal static async Task Check(OriginalUiWindow window,string output,string scope,LiveCapture capture,
        Func<string,Task<string>> js,Func<string,Task> wait,Func<string,WebView2CompositionControl?,bool,bool,Task> target)
    {
        var core=window.Core;
        Task Click(string selector,WebView2CompositionControl? page=null)=>target(selector,page,true,true);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        object? Field(string name)=>typeof(OriginalUiWindow).GetField(name,flags)!.GetValue(window);
        async Task Until(Func<bool> ready,string name,int attempts=150){
            for(int n=0;n<attempts;n++){if(ready())return;await Task.Delay(100);}
            throw new IOException("Missing "+name);
        }
        const string ready="window.__haoduoyuRecordingSettings===true && document.documentElement.hasAttribute('data-desktop-library-ready') && typeof window.haoduoyuDesktop?.recordingIndex==='function'";
        await wait(ready);
        await js("window.beforeBridgeReload=true");
        core.Reload();
        await wait("!window.beforeBridgeReload && "+ready);
        await Click("#site-nav [data-nav=settings]");
        await Click("[data-action=settings-tab][data-tab=todo]");
        const string button="[data-rl-action=desktop-settings]";
        await wait("document.querySelector('[data-rl-action=desktop-settings]')?.offsetWidth && [...document.querySelectorAll('button')].filter(el=>el.offsetWidth && el.textContent.trim()==='Windows 录音设置与用量').length===1");
        await target(button,null,false,true);
        await capture.Still("01-settings");
        await Click(button);
        Window? Settings()=>Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible && w.Title=="录音设置");
        await Until(()=>Settings()!=null,"recording settings dialog");
        await Task.Delay(350);
        LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"02-windows-settings.png"));
        Settings()!.Close();
        window.Activate();
        await Click("#site-nav [data-nav=diary]");
        await Click(".dj-acts [data-dj=calendar]");
        await wait("document.querySelector('.dj-calendar')?.offsetWidth");
        await Task.Delay(400);
        await capture.Still("03-calendar");
        capture.Mark("Calendar geometry "+await js("JSON.stringify([innerWidth,innerHeight,document.querySelector('.dj-calendar').getBoundingClientRect()])"));
        await Click(".dj-calendar [data-dj=unpick]");

        int signals=0;
        core.WebMessageReceived+=(_,e)=>{if(e.Source==core.Source && e.WebMessageAsJson=="\"focus-changed\"")signals++;};
        await Task.Delay(1100);
        await js("window.haoduoyuDesktop.focusStart({plannedMinutes:15}).then(()=>window.started=true)");
        await Until(()=>signals>0 && Field("websiteFocusSession") is JsonElement {ValueKind:JsonValueKind.Object},"focus-changed and host session",50);
        await capture.Still("04-focus");
        await js("haoduoyuDesktop.focusCurrent().then(({session})=>haoduoyuDesktop.focusFinish(session))");
        await Until(()=>signals>=2 && Field("websiteFocusSession") is JsonElement {ValueKind:JsonValueKind.Null},"ended session",50);
        capture.Mark("Focus started and ended via web bridge, both changes received in Windows");

        await js("""
            (()=>{
              const open=indexedDB.open('haoduoyu-recording-outbox',1);
              open.onupgradeneeded=()=>open.result.createObjectStore('pending',{keyPath:'id'});
              open.onsuccess=()=>{
                const db=open.result,tx=db.transaction('pending','readwrite'),recordingId=crypto.randomUUID();
                tx.objectStore('pending').put({id:recordingId+':1',recordingId,pick:'pending',seq:1,
                  title:'合成网页待归类',startedAt:Date.now(),durationMs:1000,owner:JSON.stringify(['login','SCOPE']),
                  blob:new Blob(['fixture'],{type:'audio/webm'})});
                tx.oncomplete=()=>{db.close();window.seeded=true};
              };
            })()
            """.Replace("SCOPE",scope));
        await wait("window.seeded");
        async Task<WebView2CompositionControl> Open(){
            await Click("#site-nav [data-desktop-recordings]");
            await Until(()=>Field("recordingPage") is WebView2CompositionControl {CoreWebView2:not null},"library");
            var page=(WebView2CompositionControl)Field("recordingPage")!;
            for(int n=0;n<150;n++){
                if(await page.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('[data-recording-id]').length===5")== "true")return page;
                await Task.Delay(100);
            }
            await capture.Still("missing-cards",page);
            throw new IOException("Missing local or web recording cards");
        }
        var page=await Open();
        await capture.Still("05-catalog",page);
        await Click("[data-filter=pending]",page);
        if(await page.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('[data-recording-id]').length===2")!="true")
            throw new IOException("Expected both local and web pending cards");
        await capture.Still("06-pending",page);
        await Click("[data-filter]",page);
        await page.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('[data-recording-id]')].find(b=>b.textContent.includes('合成读书会纪要')).click()");
        await Click("#remote",page);
        await wait("!document.documentElement.hasAttribute('data-desktop-recordings-open') && document.querySelector('.rl-detail')?.innerText.includes('合成读书会纪要')");
        await capture.Still("07-detail");
        page=await Open();
        await Click("#history",page);
        await wait("!document.documentElement.hasAttribute('data-desktop-recordings-open') && document.querySelector('#notes-recordings')?.offsetWidth");
        await capture.Still("08-tools");
    }
}
