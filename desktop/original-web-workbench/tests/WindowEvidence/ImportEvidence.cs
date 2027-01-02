using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Haoduoyu.OriginalUi;
using Microsoft.Web.WebView2.Wpf;

// 装好的窗口配带「导入、进度窗口、来源、标签」的那版网站（事项 193），原生录音页、宿主、网站一起走一遍。
// 合成数据、临时库、只连本机。只把选文件的窗口弹出来再关掉：不选文件，不传录音。
internal static class ImportEvidence
{
    const string Imported="19300000-0000-4000-8000-000000000001",Archive="archive:import-dedao";
    delegate bool EnumProc(IntPtr hwnd,IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback,IntPtr state);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder name,int max);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int max);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint process);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);

    // 系统的选文件窗口：顶层、看得见、类名 #32770。记下标题和是哪个进程开的。
    static Dictionary<IntPtr,string> Dialogs()
    {
        var found=new Dictionary<IntPtr,string>();
        EnumWindows((hwnd,_)=>{
            if(!IsWindowVisible(hwnd))return true;
            var name=new StringBuilder(64);
            GetClassName(hwnd,name,64);
            if(name.ToString()!="#32770")return true;
            var title=new StringBuilder(256);
            GetWindowText(hwnd,title,256);
            GetWindowThreadProcessId(hwnd,out var pid);
            string process;
            try{process=System.Diagnostics.Process.GetProcessById((int)pid).ProcessName;}catch(Exception){process="?";}
            found[hwnd]=title+" ("+process+")";
            return true;
        },IntPtr.Zero);
        return found;
    }
    static async Task CloseDialogs(IEnumerable<IntPtr> opened)
    {
        foreach(var hwnd in opened)PostMessage(hwnd,0x0010,IntPtr.Zero,IntPtr.Zero); // WM_CLOSE：等于点「取消」
        for(int i=0;i<30 && opened.Any(hwnd=>Dialogs().ContainsKey(hwnd));i++)await Task.Delay(100);
        foreach(var hwnd in opened.Where(hwnd=>Dialogs().ContainsKey(hwnd)))PostMessage(hwnd,0x0111,(IntPtr)2,IntPtr.Zero); // WM_COMMAND IDCANCEL
        for(int i=0;i<30 && opened.Any(hwnd=>Dialogs().ContainsKey(hwnd));i++)await Task.Delay(100);
    }
    static string Row(string id)=>"[data-recording-id=\"site:"+id+"\"]";
    static async Task<string> Eval(IWebView2 page,string body)=>
        await page.CoreWebView2.ExecuteScriptAsync("(()=>{const q=s=>document.querySelector(s),all=s=>[...document.querySelectorAll(s)];"+body+"})()");
    static async Task Reach(IWebView2 page,string condition,string what,int seconds=30)
    {
        for(int i=0;i<seconds*10;i++){
            if(await Eval(page,"return "+condition)=="true")return;
            await Task.Delay(100);
        }
        throw new IOException(what+" · "+await Eval(page,"return JSON.stringify({notice:q('#notice')?.textContent,catalog:q('#catalogNotice')?.textContent,"+
            "labels:q('#labels')?.textContent,badge:q('#transferBadge')?.textContent,ids:all('[data-recording-id]').map(n=>n.dataset.recordingId)})"));
    }

    internal static async Task Check(OriginalUiWindow window,string output,LiveCapture capture,
        Func<string,Task<string>> js,Func<string,Task> wait,Func<string,IWebView2?,bool,bool,Task> target)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        var temp=Environment.GetEnvironmentVariable("RUNNER_TEMP")!;
        string uploaded=Path.Combine(temp,"import-unexpected-upload"),failLabels=Path.Combine(temp,"import-labels-fail");
        object? Field(string name)=>typeof(OriginalUiWindow).GetField(name,flags)!.GetValue(window);
        async Task Until(Func<bool> ready,string what,int seconds=20){
            for(int i=0;i<seconds*10;i++){if(ready())return;await Task.Delay(100);}
            throw new IOException(what);
        }
        // 不经 ExecuteScriptAsync 看网站页这会儿算不算「本人刚点过」（调试接口不带许可地读，读本身不会改变它）。
        async Task<bool> Active(){
            using var doc=JsonDocument.Parse(await window.Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                JsonSerializer.Serialize(new {expression="navigator.userActivation.isActive",returnByValue=true})));
            return doc.RootElement.GetProperty("result").GetProperty("value").GetBoolean();
        }
        // 等到网站页不再算「刚点过」。往网站页里跑一次脚本（测试自己跑、宿主平时跑都算）就又算点过几秒，
        // 所以每次先静等 7.5 秒再现读一次；碰巧又被碰过就再等一轮。
        async Task<bool> Quiet(){
            for(int i=0;i<5;i++){
                await Task.Delay(7500);
                if(!await Active())return true;
            }
            return false;
        }
        async Task<KeyValuePair<IntPtr,string>[]> Opened(Dictionary<IntPtr,string> known){
            for(int i=0;i<100;i++){
                await Task.Delay(100);
                var found=Dialogs().Where(pair=>!known.ContainsKey(pair.Key)).ToArray();
                if(found.Length>0)return found;
            }
            return [];
        }
        async Task<JsonElement> Saved(){
            await js("window.savedLabels=null;fetch('/__fixture/recording-labels',{cache:'no-store'}).then(r=>r.json()).then(rows=>window.savedLabels=rows)");
            await wait("window.savedLabels");
            return JsonSerializer.Deserialize<JsonElement>(await js("window.savedLabels"));
        }
        string Labels(JsonElement rows,string id)=>!rows.TryGetProperty(id,out var row)?"(没有)":
            string.Join("|",row.GetProperty("labels").EnumerateArray().Select(name=>name.GetString()))+" 来源="+(row.GetProperty("origin").GetString() ?? "没记");
        async Task<IWebView2> OpenLibrary(){
            await target("#site-nav [data-desktop-recordings]",null,true,true);
            await Until(()=>Field("recordingPage") is IWebView2 {CoreWebView2:not null},"录音页没有打开");
            var opened=(IWebView2)Field("recordingPage")!;
            await Reach(opened,"!q('#import').hidden && q('#transfers').hidden && !!q('"+Row(Imported)+"') && !!q('"+Row(Archive)+"')",
                "原生录音页没有拿到这版网站的导入、来源和标签");
            return opened;
        }
        const string progressWindow="document.querySelector('#rl-transfer-layer .rl-transfer')?.offsetWidth>0 && "+
            "document.querySelector('#rl-transfer-layer .rl-tf-pick')?.offsetWidth>0 && document.querySelector('#notes-recordings')?.offsetWidth>0 && "+
            "!document.documentElement.hasAttribute('data-desktop-recordings-open')";

        // 0 这版网站的桥上有新接口；装一个记数的：选文件窗口被取消时网页会收到 cancel。
        await wait("document.documentElement.hasAttribute('data-desktop-library-ready') && "+
            "['recordingIndex','openRecordingTools','recordingLabels','recordingTransfers'].every(k=>typeof window.haoduoyuDesktop?.[k]==='function')");
        capture.Mark("Website build "+await js("document.querySelector('meta[name=haoduoyu-web-build]')?.content")+" exposes import, labels and transfers on the desktop bridge");
        await js("window.importCancels=0;document.addEventListener('cancel',e=>{if(e.target?.matches?.('.rl-import-file'))window.importCancels++},true)");

        // 1 原生录音页：导入入口、来源、标签都来自真网站的回执。
        var page=await OpenLibrary();
        var listed=JsonSerializer.Deserialize<string>(await Eval(page,"""
            const ids=()=>all('[data-recording-id]').map(n=>n.dataset.recordingId).sort().join('|');
            const openFilter=()=>q('#tools button:last-child').click();
            openFilter();
            const options=all('#panel .filter-chip').map(o=>o.textContent).join('|');
            const from=label=>{if(!q('#panel .filter-chip'))openFilter();all('#panel .filter-chip').find(b=>b.textContent===label).click();return ids();};
            const imported=from('导入'),dedao=from('得到大脑'),ours=from('好多鱼');from('全部');
            const card=q('IMPORTED');
            q('#byTag').click();
            const filter=all('#rail .tags-nav button').map(n=>n.textContent.replace(/\d+$/,'').trim()).filter(t=>t!=='全部'&&t!=='未标注').sort().join('|');
            q('#byDate').click();
            return JSON.stringify({imported,dedao,ours:ours.split('|').filter(id=>id.startsWith('site:')).length,
              tags:[...card.querySelectorAll('.tags .tag')].map(n=>n.textContent).join('|'),status:card.querySelector('small:last-of-type').textContent,
              filter,badge:q('#transferBadge').hidden?'':q('#transferBadge').textContent,options});
            """.Replace("IMPORTED",Row(Imported))))!;
        capture.Mark("Recording page with the website's receipt: "+listed);
        using(var seen=JsonDocument.Parse(listed)){
            string Text(string name)=>seen.RootElement.GetProperty(name).GetString()!;
            if(Text("imported")!="site:"+Imported || Text("dedao")!="site:"+Archive || seen.RootElement.GetProperty("ours").GetInt32()<1 ||
                Text("tags")!="上课" || !Text("status").StartsWith("导入 · ",StringComparison.Ordinal) ||
                Text("filter")!=string.Join("|",new[]{"上课","采访"}.OrderBy(name=>name,StringComparer.Ordinal)) ||
                Text("badge")!="" || Text("options")!="全部|好多鱼|得到大脑|导入")
                throw new IOException("Unexpected sources or labels on the recording page: "+listed);
        }
        await capture.Still("import-1-library",page);
        LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"screen-import-1-library.png"));

        // 2 贴标签：录音页 → 宿主 → 网站真的保存。先让网站存不上一次，再存上。
        await Eval(page,"q('"+Row(Imported)+"').click();return true");
        await Reach(page,"q('#status').textContent.startsWith('导入 · ') && !!q('#labelEdit')","导入的录音上没有标签入口");
        await Eval(page,"q('#labelEdit').click();return true");
        await Reach(page,"!!q('#labelNew') && !q('#labelNew').disabled","标签编辑没有打开");
        await Eval(page,"window.kept=q('#labelNew');return true");
        const string pressed="[...q('#labels').querySelectorAll('[aria-pressed=true]')].map(n=>n.textContent).join('|')";
        File.WriteAllText(failLabels,"1");
        try{
            await Eval(page,"q('#labelNew').value='合成新标签';q('#labelAdd').click();return true");
            await Reach(page,"q('#notice').textContent.includes('标签没存上') && window.kept===q('#labelNew') && !q('#labelNew').disabled && "+
                "q('#labelNew').value==='合成新标签' && "+pressed+"==='上课'","网站存不上时没有提示、草稿丢了，或冒充存上了");
        }finally{File.Delete(failLabels);}
        var refused=Labels(await Saved(),Imported);
        if(refused!="上课 来源=import")throw new IOException("A refused label save changed the website: "+refused);
        await capture.Still("import-2-label-refused",page);
        await Eval(page,"q('#labelAdd').click();return true");
        await Reach(page,pressed+"==='上课|合成新标签' && window.kept===q('#labelNew') && q('#labelNew').value==='' && q('#notice').textContent===''",
            "标签没有经宿主存进网站");
        var saved=await Saved();
        if(Labels(saved,Imported)!="上课|合成新标签 来源=import" || Labels(saved,Archive)!="采访 来源=没记")
            throw new IOException("Website labels after saving: "+Labels(saved,Imported)+" / "+Labels(saved,Archive));
        capture.Mark("Label saved through host and website, origin kept: "+Labels(saved,Imported));
        await capture.Still("import-3-label-saved",page);

        // 3 空闲时没有进度按钮。模拟一条正在处理的回执，再用真实菜单打开进度窗口。
        page.CoreWebView2.PostWebMessageAsJson("""{"transfers":{"sending":0,"sent":1,"attention":0,"processing":1,"percent":0}}""");
        await Reach(page,"!q('#transfers').hidden && q('#transferBadge').textContent==='处理中'","处理中的进度入口没有出现");
        var before=Dialogs();
        await target("#transfers",page,true,true);
        await Until(()=>Field("recordingPage")==null,"点了导入进度，录音页没有让位给网站");
        await wait(progressWindow);
        await Task.Delay(1500);
        var stray=Dialogs().Where(pair=>!before.ContainsKey(pair.Key)).ToArray();
        if(stray.Length>0){
            await CloseDialogs(stray.Select(pair=>pair.Key));
            throw new IOException("「导入进度」不该弹出选文件窗口: "+string.Join(", ",stray.Select(pair=>pair.Value)));
        }
        capture.Mark("Import progress opens the website's progress window with its own import button, no file dialog");
        await capture.Still("import-4-progress-window");

        // 4 分清是谁让选文件窗口弹得出来。网站页静下来以后不再算「本人刚点过」；这时不带许可去叫，Chromium 不给弹，
        //   进度窗口里的「导入录音」就是备用的那条路。
        await Task.Delay(6000);
        bool idle=await Active();
        await js("1");
        bool afterScript=await Active();
        capture.Mark($"Website page counts as just clicked: after 6 s of nothing={idle}, right after ExecuteScriptAsync={afterScript}");
        bool quiet=await Quiet();
        var call=typeof(OriginalUiWindow).GetMethod("WebsiteCallAsync",flags,null,new[]{typeof(string),typeof(object),typeof(bool)},null)
            ?? throw new MissingMethodException("WebsiteCallAsync(string,object,bool)");
        before=Dialogs();
        var silent=await (Task<JsonElement>)call.Invoke(window,new object?[]{"openRecordingTools",new {transfers=true,pick=true},false})!;
        await Task.Delay(2000);
        stray=Dialogs().Where(pair=>!before.ContainsKey(pair.Key)).ToArray();
        await CloseDialogs(stray.Select(pair=>pair.Key));
        capture.Mark($"Without the click permit (page idle={quiet}): website answered {silent.GetRawText()}, file dialogs opened={stray.Length}");
        if(!quiet)throw new IOException("The website page never went idle, so the call without the click permit proves nothing");
        if(stray.Length>0)throw new IOException("A file dialog opened without the owner's click: "+string.Join(", ",stray.Select(pair=>pair.Value)));
        await wait(progressWindow);

        //   备用的路：进度窗口里网站自己的「导入录音」，本人在网站页上点一下，选文件窗口照样弹。只关掉，不选文件。
        before=Dialogs();
        await target("#rl-transfer-layer .rl-tf-pick",null,true,true);
        var fallback=await Opened(before);
        capture.Mark($"Click on the progress window's own 导入录音: file dialogs opened={fallback.Length} "+string.Join(", ",fallback.Select(pair=>pair.Value)));
        try{
            if(fallback.Length>0){
                await Task.Delay(600);
                LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"screen-import-4b-fallback-file-dialog.png"));
            }
        }finally{await CloseDialogs(fallback.Select(pair=>pair.Key));}
        if(fallback.Length!=1 || Dialogs().Keys.Any(hwnd=>fallback.Any(pair=>pair.Key==hwnd)))
            throw new IOException("The progress window's own 导入录音 must open one file dialog that closes again, got "+fallback.Length);
        await wait(progressWindow);

        // 5 原生一击：在原生录音页点「导入录音」，宿主带着「本人点的」去叫网站，系统的选文件窗口直接弹出。只关掉，不选文件。
        //   先用进度窗口自己的「收起」关掉它（它带一层遮罩，盖着左边的导航）。
        await target("#rl-transfer-layer .rl-tf-close",null,true,true);
        await wait("!(document.querySelector('#rl-transfer-layer .rl-transfer')?.offsetWidth>0) && document.querySelector('#site-nav [data-desktop-recordings]')?.offsetWidth>0");
        page=await OpenLibrary();
        bool stale=!await Quiet(); // 等上面那些点击和脚本留下的「刚点过」过期，这一下只靠宿主带去的许可
        before=Dialogs();
        await target("#import",page,true,true);
        var picker=await Opened(before);
        capture.Mark($"Native click on 导入录音 (website activation before the click={stale}): file dialogs opened={picker.Length} "+string.Join(", ",picker.Select(pair=>pair.Value)));
        try{
            if(picker.Length>0){
                await Task.Delay(600);
                LatestWebsiteEvidence.ShotAround(window,Path.Combine(output,"screen-import-5-file-dialog.png"));
            }
        }finally{await CloseDialogs(picker.Select(pair=>pair.Key));}
        if(Dialogs().Keys.Any(hwnd=>picker.Any(pair=>pair.Key==hwnd)))throw new IOException("The file dialog did not close");
        await Until(()=>Field("recordingPage")==null,"点了导入录音，录音页没有让位给网站");
        await wait(progressWindow);
        await Task.Delay(500);
        capture.Mark("File dialog cancelled, website cancel events="+await js("window.importCancels"));
        await capture.Still("import-6-after-cancel");
        if(stale)throw new IOException("The website page never went idle before the native click, so it does not show what the click permit does");
        if(picker.Length!=1)throw new IOException("Native 导入录音 must open exactly one file dialog, got "+picker.Length);
        if(File.Exists(uploaded))throw new IOException("This walkthrough must not upload: "+File.ReadAllText(uploaded));
        capture.Mark("No recording upload was attempted");

        // 6 原生 WebView2 + C# loadMoreSite 实测：首屏 partial=true 且 next=null，一次点击请求 0 和 25，下一次请求 50 到同日两条，52 条唯一、末页停止。
        await target("#rl-transfer-layer .rl-tf-close",null,true,true);
        await wait("!(document.querySelector('#rl-transfer-layer .rl-transfer')?.offsetWidth>0) && document.querySelector('#site-nav [data-desktop-recordings]')?.offsetWidth>0");
        await js("""
            (()=>{
              const orig=window.haoduoyuDesktop;
              window.__origDesktopBridge=orig;
              window.__loadMoreCalls=[];
              const mk=(n,day,hh)=>({id:'diary-'+String(n).padStart(3,'0'),source:'app',mode:'diary',title:'合成日记 '+n,business_day:day,started_at:Date.parse(day+'T'+hh+':00Z'),duration_ms:120000,status:'done',status_label:'已整理',origin:'haoduoyu'});
              const p1=Array.from({length:25},(_,i)=>mk(i+1,'2026-12-'+String(31-i).padStart(2,'0'),'01:00'));
              const p2=Array.from({length:25},(_,i)=>mk(i+26,'2026-11-'+String(30-i).padStart(2,'0'),'01:00'));
              const p3=[mk(51,'2026-10-15','00:30'),mk(52,'2026-10-15','12:30')];
              const patched=Object.assign({},orig,{
                recordingIndex:async arg=>{
                  if(!arg || !arg.earlier)return {items:p1,partial:true,next:null,labels:'ready',import:true};
                  window.__loadMoreCalls.push(arg.offset);
                  if(arg.offset===0)return {items:p1,partial:true,next:25};
                  if(arg.offset===25)return {items:p2,partial:true,next:50};
                  if(arg.offset===50)return {items:p3,partial:false,next:null};
                  return {items:[],partial:false,next:null};
                }
              });
              Object.defineProperty(window,'haoduoyuDesktop',{value:patched,configurable:true,writable:true});
            })()
            """);
        try{
            await target("#site-nav [data-desktop-recordings]",null,true,true);
            await Until(()=>Field("recordingPage") is IWebView2 {CoreWebView2:not null},"录音页没有打开（翻页实测）");
            var page2=(IWebView2)Field("recordingPage")!;
            await Reach(page2,"!!q('#tabDiary') && !q('#import').hidden","原生录音页未就绪（翻页实测）");
            await Eval(page2,"q('#tabDiary').click();return true");
            await Reach(page2,"!!q('.load-earlier')","首屏 partial=true 且 next=null 未显示更早入口");
            await Eval(page2,"q('.load-earlier').click();return true");
            await Reach(page2,"all('#list [data-recording-id]').length>=50 && !!q('.load-earlier') && !q('.load-earlier').disabled","首次点击更早未自动跳过重叠页到达 50 条");
            var afterFirst=await js("JSON.stringify(window.__loadMoreCalls)");
            await Eval(page2,"q('.load-earlier').click();return true");
            await Reach(page2,"all('#list [data-recording-id]').length>=52 && !q('.load-earlier')","第二次点击更早未到达 52 条或末页未隐藏按钮");
            var afterSecond=await js("JSON.stringify(window.__loadMoreCalls)");
            capture.Mark($"Native WebView2 loadMoreSite calls: afterFirst={afterFirst}, afterSecond={afterSecond}");
            if(afterFirst!="\"[0,25]\"" || afterSecond!="\"[0,25,50]\"")
                throw new IOException($"Unexpected native loadMoreSite sequence: first={afterFirst} second={afterSecond}");
            await capture.Still("import-7-earlier-pagination",page2);
            await Eval(page2,"q('#back').click();return true");
            await Until(()=>Field("recordingPage")==null,"翻页实测后录音页未关闭");
        }finally{
            await js("if(window.__origDesktopBridge){Object.defineProperty(window,'haoduoyuDesktop',{value:window.__origDesktopBridge,configurable:true,writable:true});delete window.__origDesktopBridge;}");
        }
    }
}
