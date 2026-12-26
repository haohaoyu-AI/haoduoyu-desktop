using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Haoduoyu.OriginalUi;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;

internal static partial class Program {
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr extra);
    [DllImport("user32.dll")] static extern void keybd_event(byte key,byte scan,uint flags,UIntPtr extra);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Drawing.Point p);
    static async Task Interaction(OriginalUiWindow owner,WebView2 view,string root,Haoduoyu.OriginalUi.Recorder.WidgetRecorder recorder){
        var handle=new WindowInteropHelper(owner).Handle;
        var site=owner.Core;
        var problems=new List<string>();
        void Check(string name,bool passed){
            Trace(new{stage="interaction",name,passed});
            if(!passed)problems.Add(name);
        }
        void Front(){
            if(GetForegroundWindow()!=handle)throw new IOException("Foreground changed");
        }
        async Task Press(Point p){
            Front();
            if(!Forms.Screen.PrimaryScreen!.Bounds.Contains((int)p.X,(int)p.Y)||!SetCursorPos((int)p.X,(int)p.Y))throw new IOException("Out of viewport");
            await Task.Delay(160);
            mouse_event(2,0,0,0,UIntPtr.Zero);await Task.Delay(75);mouse_event(4,0,0,0,UIntPtr.Zero);
            await Task.Delay(430);
        }
        async Task Button(CoreWebView2 core,FrameworkElement v,string sel){
            var result=await core.ExecuteScriptAsync("(()=>{const el=document.querySelector("+JsonSerializer.Serialize(sel)+");if(!el?.offsetWidth)return null;const r=el.getBoundingClientRect();return [r.left+r.width/2,r.top+r.height/2]})()");
            var pt=JsonSerializer.Deserialize<double[]>(result)??throw new IOException("Missing "+sel);
            var zoom=((IWebView2)v).ZoomFactor;
            await Press(v.PointToScreen(new Point(pt[0]*zoom,pt[1]*zoom)));
        }
        async Task Return(string key){
            Front();
            if(key=="side"){
                mouse_event(0x80,0,0,1,UIntPtr.Zero);await Task.Delay(65);mouse_event(0x100,0,0,1,UIntPtr.Zero);
            }else{
                var code=(byte)(key=="esc"?27:key=="alt-left"?37:0x41);
                if(key=="alt-left"){keybd_event(18,0,0,UIntPtr.Zero);await Task.Delay(50);}
                keybd_event(code,0,key=="alt-left"?1u:0,UIntPtr.Zero);await Task.Delay(55);
                keybd_event(code,0,key=="alt-left"?3u:2,UIntPtr.Zero);
                if(key=="alt-left")keybd_event(18,0,2,UIntPtr.Zero);
            }
            await Task.Delay(840);
        }
        var main=Children<WebView2CompositionControl>(owner).Single(b=>b.CoreWebView2==site);
        WebView2? Active()=>Children<WebView2>(owner).SingleOrDefault(c=>c.CoreWebView2?.Source?.Contains("library.recordings.invalid")==true);
        async Task<WebView2> Open(){
            await Button(site,main,"#site-nav [data-desktop-recordings]");
            await Task.Delay(3700);
            return Active()??throw new IOException("No reopened recording library");
        }
        async Task Close(){
            if(Active() is {} current){
                await Button(current.CoreWebView2,current,"#back");
                await Task.Delay(650);
            }
            if(Active()!=null)throw new IOException("Reader did not close");
        }
        await site.ExecuteScriptAsync("window.__backs=0;const beforeBack=window.__haoduoyuBack;window.__haoduoyuBack=(...a)=>{window.__backs++;return beforeBack?.(...a)}");
        // On this isolated profile only, a resident close must hide, not clear, the active long result.
        async Task Resident(bool value){
            var state=value?"true":"false";
            await site.ExecuteScriptAsync("chrome.webview.postMessage('desktop-settings/resident/"+state+"')");
            await Task.Delay(900);
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var tray=typeof(OriginalUiWindow).GetField("tray",flags)!.GetValue(owner) as Forms.NotifyIcon;
            if(tray?.Visible!=value)throw new IOException("No resident setting acknowledgment");
        }
        if(Environment.GetEnvironmentVariable("INPUT_ONLY")!="1"){
            const string rightItem="document.querySelector('#list [aria-current=true]')?.textContent.includes('听懂讲座20200202') && document.querySelector('#historyTranscript')?.textContent.length===180004 && document.querySelector('#historyTranscript')?.textContent.endsWith('最后一句')";
            Check("long result before hide",await view.CoreWebView2.ExecuteScriptAsync(rightItem)=="true");
            await Resident(true);
            var x=Children<Button>(owner.Caption).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="关闭");
            await Press(x.PointToScreen(new Point(x.ActualWidth/2,x.ActualHeight/2)));
            await Task.Delay(500);
            Check("resident close hides window",!owner.IsVisible && owner.IsLoaded);
            owner.ShowWorkspace();
            await Task.Delay(1600);
            Front();
            Check("resident retains reader and selected result",Active()==view && await view.CoreWebView2.ExecuteScriptAsync(rightItem)=="true");
            Screen(owner,"08-long-after-resident",Now);
            await Resident(false);
        }
        var clientHeight=view.ActualHeight;
        var msi=Directory.GetFiles(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"desktop-package","msi"),"*.msi").Single();
        var source=new UpdateReleaseFixture(msi,"3.11.8","3.11.9"){Newer=true};
        using var http=new HttpClient(source);
        int handoffs=0;
        bool explicitInstall=false,savedBeforeHandoff=false;
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        bool Closing()=> (bool)recorder.GetType().GetField("closing",flags)!.GetValue(recorder)!;
        bool Authorized()=> (bool)typeof(OriginalUiWindow).GetField("closeAuthorized",flags)!.GetValue(owner)!;
        owner.WatchUpdates(Path.Combine(root,"card"),http,new Version(3,11,8),update=>{
            handoffs++;
            savedBeforeHandoff=explicitInstall && Authorized() && Closing() && update.Version==new Version(3,11,9);
            Trace(new{stage="intercepted-update-after-close",handoffs,explicitInstall,savedBeforeHandoff,version=update.Version.ToString()});
        });
        var card=((Grid)owner.Content).Children.OfType<UpdateCard>().Single();
        var install=(Button)card.FindName("Install");var dismiss=(Button)card.FindName("Dismiss");
        for(int i=0;i<75 && !install.IsVisible;i++)await Task.Delay(240);
        await Task.Delay(1100);
        Point Middle(FrameworkElement c)=>c.PointToScreen(new Point(c.ActualWidth/2,c.ActualHeight/2));
        bool WpfButton(Button b){
            var m=Middle(b);
            return b.IsVisible && b.IsEnabled && WindowFromPoint(new Drawing.Point((int)m.X,(int)m.Y))==handle;
        }
        bool Room(WebView2 v)=>v.IsVisible && v.ActualHeight>0 && v.ActualHeight<clientHeight &&
            v.PointToScreen(new Point(0,v.ActualHeight)).Y<=card.PointToScreen(new Point()).Y && WpfButton(install) && WpfButton(dismiss);
        Screen(owner,"09-card-with-toast",Now);
        Trace(new{stage="at-notification",buttonsUncovered=Room(view)});
        // Let the genuine Windows toast expire. Do not change app visibility or hit tests.
        await Task.Delay(8000);
        Check("card after reader",Room(view));
        Screen(owner,"09-card-after-library",Now);
        await Close();
        Screen(owner,"10-card-before-opening",Now);
        view=await Open();
        Check("card before reader",Room(view));
        Screen(owner,"11-card-on-reopen",Now);
        await Press(Middle(dismiss));await Task.Delay(650);
        Check("native pointer dismiss and restore",!card.IsVisible && view.ActualHeight==clientHeight && Active()==view);
        Trace(new {stage="card-geometry",clientHeight,restored=view.ActualHeight});
        Screen(owner,"12-card-dismissed",Now);
        var core=view.CoreWebView2;
        await Button(core,view,"#search");
        await Return("A");
        Check("focused search typing",await core.ExecuteScriptAsync("document.hasFocus()&&document.activeElement.id==='search'&&document.activeElement.value.toLowerCase()==='a'")=="true");
        await Return("esc");
        Check("escape clears search only",Active()==view && await core.ExecuteScriptAsync("document.querySelector('#search').value===''")=="true");
        await Close();
        foreach(var key in new[]{"side","alt-left","esc"}){
            view=await Open();core=view.CoreWebView2;
            await Button(core,view,"h1");
            await core.ExecuteScriptAsync("document.querySelector('#confirmDelete').showModal();");
            await Task.Delay(450);
            Check(key+" focused modal",await core.ExecuteScriptAsync("document.hasFocus()&&!!document.querySelector('dialog[open]')")=="true");
            Screen(owner,"13-"+key+"-modal",Now);
            if(key=="side")await core.ExecuteScriptAsync("window.__input=[];for(const t of ['pointerdown','pointerup','mousedown','mouseup','auxclick','keydown'])addEventListener(t,e=>window.__input.push([t,e.button,e.isTrusted]),true)");
            await Return(key);
            if(key=="side" && Active()==view)Trace(new{stage="input-sources",events=await core.ExecuteScriptAsync("window.__input")});
            Screen(owner,"14-"+key+"-dismiss",Now);
            bool once=Active()==view && await core.ExecuteScriptAsync("!document.querySelector('dialog[open]')")=="true";
            Check(key+" modal closed only",once);
            if(!once && Active()==view)await core.ExecuteScriptAsync("document.querySelector('dialog[open]')?.close()");
            if(Active()==view)await Return(key);
            Check(key+" reader closed only",Active()==null && await site.ExecuteScriptAsync("window.__backs===0 && !!document.querySelector('#todo-text')")=="true");
            Screen(owner,"15-"+key+"-site",Now);
            await Close();
            await Button(site,main,"#todo-text");await Return("A");
            Check(key+" main text immediately usable",await site.ExecuteScriptAsync("document.hasFocus()&&document.activeElement.id==='todo-text'&&document.activeElement.value.toLowerCase()==='a'")=="true");
            await site.ExecuteScriptAsync("(()=>{const n=document.querySelector('#todo-text');n.value='';n.dispatchEvent(new Event('input',{bubbles:true}))})()");
        }
        main.ZoomFactor=0.75;
        await Task.Delay(1200);
        var end=await Open();
        await Task.Delay(500);
        double nav=JsonSerializer.Deserialize<double>(await site.ExecuteScriptAsync("document.querySelector('#site-nav').getBoundingClientRect().right"));
        var left=end.PointToScreen(new Point(0,0)).X-main.PointToScreen(new Point(0,0)).X;
        Trace(new{stage="wide",nav,left,main.ZoomFactor});
        Check("visible wide sidebar",nav>120 && Math.Abs(left-nav*main.ZoomFactor)<2);
        Screen(owner,"16-open-wide",Now);
        Check("native title control",owner.Caption.Widget.IsVisible && owner.Caption.Widget.IsEnabled &&
              WindowFromPoint(new Drawing.Point((int)Middle(owner.Caption.Widget).X,(int)Middle(owner.Caption.Widget).Y))==handle);
        var maximize=Children<Button>(owner.Caption).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="最大化");
        await Press(Middle(maximize));await Task.Delay(1200);
        Check("maximize from title",owner.WindowState==WindowState.Maximized && Active()==end);
        Screen(owner,"17-maximized",Now);
        await Press(Middle(maximize));await Task.Delay(900);
        Check("restore from title",owner.WindowState==WindowState.Normal && Active()==end);
        await Button(site,main,"#site-nav [data-nav=settings]");await Task.Delay(1800);
        Screen(owner,"18-sidebar-settings",Now);
        Check("sidebar changes page and removes reader", Active()==null && await site.ExecuteScriptAsync("!!document.querySelector('#site-nav .nav-item.active[data-nav=settings]')&&!document.documentElement.hasAttribute('data-desktop-recordings-open')")=="true");
        await Close();
        // Reopen the cached update card, press the actual WPF install button and stop at the existing injected handoff.
        var last=await Open();
        await site.ExecuteScriptAsync("chrome.webview.postMessage('desktop-settings/check-update')");
        for(int i=0;i<80 && !install.IsVisible;i++)await Task.Delay(240);
        await Task.Delay(1500);
        if(!Room(last)||handoffs!=0||Closing()||Authorized())throw new IOException("Update was not ready for a single install click");
        Screen(owner,"19-before-update",Now);
        var closed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.Closed+=(_,_)=>closed.SetResult(true);
        explicitInstall=true;
        Trace(new{stage="before-update-close",closing=Closing(),authorized=Authorized()});
        await Press(Middle(install));
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Trace(new{stage="window-closed",closing=Closing(),authorized=Authorized()});
        Check("native install saved before isolated handoff",savedBeforeHandoff && handoffs==1);
        Trace(new{stage="input-conclusion",problems});
        if(problems.Count!=0)throw new IOException("Interaction failed: "+string.Join(", ",problems));
    }
}
