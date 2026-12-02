using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Haoduoyu.OriginalUi;
using Microsoft.Web.WebView2.Core;

// Run the installed recorder, page, bridge and WPF close/tray logic. Only microphone
// acquisition, the media tracks and the recognition service are simulated.
internal static class InstalledDictationEvidence
{
    internal const string Draft = "听写中的合成草稿";
    internal static async Task Run(OriginalUiWindow window,string directory,Func<string,Task> until)
    {
        var core=window.Core;
        var setup=await core.ExecuteScriptAsync("""
            (()=>{
              const host=chrome.webview, send=host.postMessage.bind(host);
              const f=window.speechProbe={starts:0,stops:0,cancels:0,hold:true,uploads:0};
              function route(message){
                const [kind,id]=Array.isArray(message)?message:[];
                if(kind==='haoduoyu:speech-start'){f.starts++;f.id=id;return;}
                if(kind==='haoduoyu:speech-cancel'){f.cancels++;return;}
                if(kind==='haoduoyu:speech-stop')return;
                if(kind==='haoduoyu:voice-send'){f.uploads++;return;}
                send(message);
              }
              Object.defineProperty(host,'postMessage',{configurable:true,value:route});
              host.addEventListener('message',({data})=>{
                if(data?.kind==='system-settings')f.resident=data.resident;
                if(data?.type==='haoduoyu:voice-stop')f.hostStops=(f.hostStops??0)+1;
              });
              const stream=()=>({getTracks:()=>[{stop(){f.stops++;}}]});
              navigator.mediaDevices.getUserMedia=async()=>f.hold?new Promise(resolve=>{f.permit=()=>resolve(stream());}):stream();
              window.MediaRecorder=class {
                static isTypeSupported(){return true;}
                state='inactive'; mimeType='audio/webm';
                start(){this.state='recording';}
                stop(){this.state='inactive';queueMicrotask(()=>this.onstop?.());}
              };
              return host.postMessage===route && window.__haoduoyuDesktopLocalSpeech===true;
            })()
            """);
        if(setup!="true")throw new Exception("Could not isolate recognition and audio in the installed preview");

        async Task ClickMic(){
            const string point="(()=>{const b=document.querySelector('[data-voice-target=todo]');b.scrollIntoView({block:'center'});const r=b.getBoundingClientRect();return [r.x+r.width/2,r.y+r.height/2];})()";
            var xy=JsonSerializer.Deserialize<double[]>(await core.ExecuteScriptAsync(point))!;
            foreach(var type in new[]{"mousePressed","mouseReleased"})
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",JsonSerializer.Serialize(new{type,x=xy[0],y=xy[1],button="left",clickCount=1}));
        }
        // What the page saw, for the failure report: a dropped click looks the same as a broken recorder.
        async Task<string> PageState()=>await core.ExecuteScriptAsync("""
            JSON.stringify({visibility:document.visibilityState,focus:document.hasFocus(),
              activation:navigator.userActivation?.isActive??null,probe:window.speechProbe,
              mic:document.querySelector('[data-voice-target=todo]')?.className??null,
              pressed:document.querySelector('[data-voice-target=todo]')?.getAttribute('aria-pressed')??null,
              toasts:[...document.querySelectorAll('.toast,[role=status]')].map(e=>e.textContent.trim()).filter(Boolean).slice(-4)})
            """);
        var retries="";
        async Task<string> Start(int count){
            // A window shown again repaints its page first; a click before that can be dropped by the recorder,
            // which ignores clicks without fresh user activation. Wait for the page, and click again only
            // when no recording began, so one click can never stop a recording the other one started.
            await until("document.visibilityState==='visible'");
            for(var attempt=1;;attempt++){
                await ClickMic();
                var started=false;
                for(var n=0;n<40 && !started;n++){
                    started=await core.ExecuteScriptAsync($"speechProbe.starts==={count}")=="true";
                    if(!started)await Task.Delay(75);
                }
                if(started)break;
                var recording=await core.ExecuteScriptAsync("document.querySelector('[data-voice-target=todo]')?.getAttribute('aria-pressed')==='true'")=="true";
                if(attempt>=2 || recording){
                    var detail=await PageState();
                    File.WriteAllText(Path.Combine(directory,"speech-start-timeout.txt"),$"start {count}, attempt {attempt}: {detail}");
                    throw new Exception($"Close probe did not reach speechProbe.starts==={count} after {attempt} click(s): {detail}");
                }
                retries+=$"Start {count}: the first click after re-show was not taken ({await PageState()}); clicked again.\n";
            }
            var id=JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("speechProbe.id"))!;
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new{type="haoduoyu:speech",id,@event="ready"}));
            return id;
        }
        void Hypothesis(string id,string text)=>core.PostWebMessageAsJson(JsonSerializer.Serialize(new{type="haoduoyu:speech",id,@event="hypothesis",text}));
        async Task SetResident(bool value){
            string enabled=value?"true":"false";
            await core.ExecuteScriptAsync($"chrome.webview.postMessage('haoduoyu:system:resident:{enabled}')");
            await until($"speechProbe.resident==={enabled}");
        }
        await SetResident(true);
        await ClickMic();
        await until("typeof speechProbe.permit==='function'");
        window.Close();
        if(window.IsVisible)throw new Exception("Resident close did not hide while waiting for microphone");
        // Wait for the real host-stop message before resolving the synthetic permission request.
        await until("speechProbe.hostStops>0");
        await core.ExecuteScriptAsync("speechProbe.permit()");
        await until("speechProbe.stops===1 && speechProbe.starts===0");
        window.Show();window.Activate();
        await core.ExecuteScriptAsync("speechProbe.hold=false");
        var first=await Start(1);
        Hypothesis(first,Draft);
        const string tracked="document.querySelector('#todo-text')?.value==='听写中的合成草稿' && window.haoduoyuDesktopClose.snapshot().some(e=>e.text==='听写中的合成草稿')";
        await until(tracked);
        foreach(var (key,code) in new[]{("2","Digit2"),("n","KeyN")}){
            foreach(var type in new[]{"keyDown","keyUp"})
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",JsonSerializer.Serialize(new{type,key,code,modifiers=2,windowsVirtualKeyCode=(int)char.ToUpperInvariant(key[0])}));
            await until(tracked);
        }
        window.Close();
        if(window.IsVisible)throw new Exception("Resident close did not hide during dictation");
        await until("speechProbe.cancels===1 && speechProbe.stops>=2 && !document.querySelector('.voice-listening')");
        Hypothesis(first,"隐藏后的过期结果");
        window.Show();window.Activate();
        await until(tracked);
        await SetResident(false);
        var second=await Start(2);
        Hypothesis(second,"，继续");
        await until("window.haoduoyuDesktopClose.snapshot().some(e=>e.text==='听写中的合成草稿，继续') && speechProbe.uploads===0");
        File.WriteAllText(Path.Combine(directory,"speech-integration.txt"),
            "Pending microphone permission + tray hide: late stream released without starting recognition.\n"+
            "Ctrl+2 and Ctrl+N protected interim text. Resident close stopped capture and retained the on-screen draft.\n"+
            "Reopening allowed another dictation session. No website audio upload was requested.\n"+retries);
    }
}
