#if DESKTOP_PRODUCTION
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    // Set only by the installed assembly's friend test harness. No launch argument or environment override.
    internal bool IsolatedWebsiteFixture { get; init; }
    private const string WebsiteHome = "https://haoduoyu.xyz/";
    private bool websiteReady;
    private int websiteGeneration;
    private Border? websiteError;
#if DESKTOP_NATIVE_STICKY_CANDIDATE
    private string WebsiteDraft => Path.Combine(WidgetRoot, "断网草稿.json");
#else
    private string WebsiteDraft => Path.Combine(Path.GetDirectoryName(profileDirectory)!, "断网草稿.json");
#endif
    private sealed record OfflineDraft(Guid Id, string Date, string Text);

    private static bool IsWebsite(string? source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.IdnHost == "haoduoyu.xyz" && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    private async Task InitializeWebsiteAsync()
    {
        var environment = await CoreWebView2Environment.CreateAsync(null, profileDirectory,
            new CoreWebView2EnvironmentOptions(IsolatedWebsiteFixture
                ? "--use-fake-device-for-media-stream --no-proxy-server --host-resolver-rules=\"MAP haoduoyu.xyz 127.0.0.1, MAP * ~NOTFOUND\"" : "")
            { ExclusiveUserDataFolderAccess = true, AllowSingleSignOnUsingOSPrimaryAccount = false });
        await browser.EnsureCoreWebView2Async(environment);
        var core = Core;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsBuiltInErrorPageEnabled = false;
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        // 网站打开登录以后，录音整理、语音转写这些电脑端自己发的网站请求借这里的登录（见 SiteLogin）。
        SiteLogin.Cookies = () => Dispatcher.InvokeAsync(async () => surfaceClosed ? null :
            SiteLogin.Header((await core.CookieManager.GetCookiesAsync(WebsiteHome)).Select(c => (c.Name, c.Value)))).Task.Unwrap();
        SiteLogin.Rejected = () => Dispatcher.InvokeAsync(VerifyExpiredSession);
        SiteLogin.RecordingRejected=epoch=>Dispatcher.InvokeAsync(()=>{
            if(epoch==Interlocked.Read(ref SiteLogin.RecordingEpoch))VerifyExpiredSession();
        });
        try {
            await BackupLegacyAsync(core, environment);
#if DESKTOP_NATIVE_STICKY_CANDIDATE
            CarryLegacyWidgetDrafts();
#endif
        } catch (Exception ex) {
            legacyWarning = "旧资料备份或交接未完成，原库已保留，下次启动会重试。\n" + ex.Message;
            System.Diagnostics.Trace.TraceWarning(legacyWarning);

        }
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        try {ReadNativeScope();}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException){
            caption.QueueNotice=" · 工作区记录未能读取，已暂停补传";
        }
        var noteTimer=new DispatcherTimer {Interval=TimeSpan.FromMinutes(1)};
        noteTimer.Tick+=async (_,_)=>await ReplayWidgetNotes();
        Closed+=(_,_)=>noteTimer.Stop();
        noteTimer.Start();
#endif
        InstallCachedNavigation(core, environment);

        core.NavigationStarting += (_, e) => {
            if (!IsWebsite(e.Uri)) { e.Cancel = true; return; }
            websiteReady = false;
            loginPage=false;
#if DESKTOP_NATIVE_STICKY_CANDIDATE
            // 刷新和重新载入多半还是同一个账号：正在录的接着往本机录，核对完再上传。
            PauseNativeQueues(keepRecording:true);
            caption.Widget.IsEnabled=false;
#endif
            if(e.Uri!=cachedNavigation)cacheTried=false;
            reconnectTimer.Stop();
            _ = WatchWebsiteAsync(++websiteGeneration);
        };
        core.NewWindowRequested += (_, e) => { e.Handled = true; if (e.IsUserInitiated) OpenExternal(e.Uri); };
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.DownloadStarting += OnWebsiteDownload;
        core.FrameCreated += (_, frame) => frame.Frame.PermissionRequested += (_, e) => {
            e.SavesInProfile = false;
            e.State = CoreWebView2PermissionState.Deny;
            e.Handled = true;
        };
        core.PermissionRequested += (_, e) => {
            e.SavesInProfile = false;
            // 一段长录音分几个文件下载时会问「允许多个文件」，每个文件仍然单独选存到哪里。
            e.State = e.PermissionKind is CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.MultipleAutomaticDownloads &&
                IsWebsite(e.Uri) && IsWebsite(core.Source)
                ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            e.Handled = true;
        };
        core.ServerCertificateErrorDetected += (_, e) => e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        core.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        core.ClientCertificateRequested += (_, e) => { e.Cancel = true; e.Handled = true; };
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        // Revoke before the POST leaves WebView2. The site can sign out successfully
        // and then lose the response without changing the DOM or clearing its cookie.
        core.AddWebResourceRequestedFilter(WebsiteHome+"api/v1/auth/*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested+=(_,e)=>{
            if(!surfaceClosed && e.Request.Method=="POST" && IsWebsite(e.Request.Uri) &&
                new Uri(e.Request.Uri).AbsolutePath is "/api/v1/auth/logout" or "/api/v1/auth/sign-out" or "/api/v1/auth/sign-out-everywhere"){
                LockNativeLogin();
                logoutGeneration=websiteGeneration;
                _=RecheckLogoutAsync(websiteGeneration);
            }
        };
        var toggleToken=Guid.NewGuid().ToString("N");
#endif
        core.WebMessageReceived += (_, e) => {
            if (!IsWebsite(e.Source) || core.Source != e.Source) return;
            var raw = e.WebMessageAsJson;
            if(raw=="\"desktop-mouse-back\""){ GoBack("web-mouse"); return; }
            if(raw=="\"desktop-page\""){ _=CheckWebsitePage(); return; }
#if DESKTOP_NATIVE_STICKY_CANDIDATE
            if(raw=="\"desktop-rejected\""){
                if(!loginPage)_=ReturnToLogin();
                return;
            }
            if(raw=="\"desktop-switch\"" || raw=="\"desktop-lock\""){
                LockNativeLogin();
                if(raw=="\"desktop-switch\"")_=CheckWebsitePage();
                return;
            }
            if(raw.Length<120 && raw.StartsWith("\"desktop-settings/",StringComparison.Ordinal)){
                DesktopSetting(JsonSerializer.Deserialize<string>(raw)!["desktop-settings/".Length..]);return;
            }
            if(raw=="\"recording-notice-changed\""){
                if(websiteReady && !loginPage && recordingPageReady)_=RefreshRecordingNotice();
                return;
            }
            if(raw=="\"recording-settings\""){
                var generation=websiteGeneration;
                _=Dispatcher.InvokeAsync(()=>{
                    if(!surfaceClosed && generation==websiteGeneration && websiteReady && !loginPage &&
                        IsWebsite(core.Source))widgetRecorder?.Settings(this);
                });
                return;
            }
            if(raw=="\"focus-changed\""){
                if(websiteReady && !loginPage)ScheduleFocusRefresh();
                PassFocus(core);
                return;
            }
            if (raw == JsonSerializer.Serialize(toggleToken)) {
                // 正在录的随时能停，开始录要等账号核实。
                if(widgetRecorder is {} recorder && (recorder.IsRecording || websiteReady && !loginPage))_=ToggleRecordingFromPage(recorder);
                return;
            }
            if (raw == JsonSerializer.Serialize(toggleToken+":pause")) { _=widgetRecorder?.TogglePause(); return; }
            if (raw == "\"record-state\"") { PaintSidebarRecorder(); return; }
            if (raw == "\"fit-recordings\"") { FitRecordingPage(); return; }
            // Only refresh the affordance. RecordingAction checks the live site again on click.
            if (raw is "\"site-history-on\"" or "\"site-history-off\"") {
                PostRecording(new {history=raw=="\"site-history-on\""});
                return;
            }
            if (raw == "\"open-recordings\"") {
                if(recordingLibrary==null)caption.QueueNotice=" · 请先登录并核实录音账号";
                else ShowRecordings(null);
                return;
            }
            if (raw == "\"close-recordings\"") { RepeatedBack("key"); CloseRecordings(); return; }
            if (raw == "\"widget-changed\"") { refreshWidget?.Invoke(); return; }
#endif
            if (raw.Length > 1024 * 1024 || !raw.StartsWith("[\"app-edit-state\",", StringComparison.Ordinal)) return;
            try {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.GetArrayLength() == 2) ReadEditedFields(doc.RootElement[1]);
            } catch (JsonException) { }
        };
        core.NavigationCompleted += async (_, e) => {
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            if (!e.IsSuccess) {
                // 点链接下载文件时，换页也算「失败」，但原来的页面还在。等一下，看是不是变成了下载。
                var attempt = websiteGeneration;
                if (downloadGeneration != attempt) await Task.Delay(300);
                if (surfaceClosed || attempt != websiteGeneration) return;
                if (downloadGeneration != attempt) { await TryWebsiteRecovery(attempt); return; }
            }
            await CheckWebsitePage();
        };
        core.ProcessFailed += (_, e) => {
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) ShowWebsiteRecovery();
        };
        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            "if(self===top && location.origin==='https://haoduoyu.xyz')Object.defineProperty(window,'__haoduoyuDesktopVersion',{value:1})");
        await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
            if(self===top && location.origin==='https://haoduoyu.xyz'){
              // Observe the site's session transition before an old reader can survive a 401
              // or the logout veil. A reply from an earlier page generation cannot revoke a new one.
              let generation=0, signingOut=0;
              Object.defineProperty(window,'__desktopSigningOut',{get:()=>signingOut>0});
              const original=window.fetch;
              window.fetch=async function(input,...args){
                const url=new URL(input instanceof Request?input.url:input,location.href);
                const api=url.origin===location.origin && url.pathname.startsWith('/api/v1/');
                const mine=generation;
                const logout=api && ['/api/v1/auth/logout','/api/v1/auth/sign-out','/api/v1/auth/sign-out-everywhere'].includes(url.pathname)
                  && (args[0]?.method??input.method??'GET').toUpperCase()==='POST';
                if(logout)++signingOut;
                let response;
                try{response=await original.call(this,input,...args);}
                finally{if(logout)--signingOut;}
                if(api && response.status===401 && mine===generation && document.querySelector('.shell[data-user]'))
                  chrome.webview.postMessage('desktop-rejected');
                return response;
              };
              document.addEventListener('DOMContentLoaded',()=>{
                let previous=0,account;
                const check=()=>{
                  const state={{PageState}};
                  const shell=document.querySelector('.shell[data-user]');
                  const next=state===1?JSON.stringify([shell.dataset.user,shell.dataset.session]):null;
                  if(previous===1 && next!==account){
                    ++generation;
                    chrome.webview.postMessage(state===1?'desktop-switch':'desktop-lock');
                  }
                  if(state && state!==previous)chrome.webview.postMessage('desktop-page');
                  account=next;
                  previous=state;
                };
                new MutationObserver(check).observe(document.querySelector('#app')||document.body,
                  {subtree:true,childList:true,attributes:true,attributeFilter:['data-user','data-session','aria-hidden']});
                check();
              },{once:true});
            }
            """);
        InstallCapture();
        InstallSystemTray();
        await InstallBackInputAsync(core);
        browser.ZoomFactor=userZoom/100d;
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        await core.AddScriptToExecuteOnDocumentCreatedAsync("""
            if(self===top && location.origin==='https://haoduoyu.xyz') {
              Object.defineProperty(window,'__haoduoyuRecordingSettings',{value:true});
              window.addEventListener('online',()=>chrome.webview.postMessage('focus-changed'));
              // Bind before site scripts run. A synthetic click or a plain web message cannot open the native mic.
              const toggle=chrome.webview.postMessage.bind(chrome.webview,'__TOGGLE__');
              const togglePause=chrome.webview.postMessage.bind(chrome.webview,'__TOGGLE__:pause');
              let state={};
              const sharedLibrary='.library-link[data-rl-action=open-library]:enabled';
              const historyButton=()=>document.querySelector(sharedLibrary) ||
                document.querySelector('#daily-notes [data-notes-view=recordings]:enabled');
              chrome.webview.addEventListener('message',({data})=>{
                if(data?.kind==='open-site-history')historyButton()?.click();
              });
              const paint=()=>{
                const button=document.querySelector('[data-desktop-record]');
                if(!button)return;
                const label=state.busy && !state.active?'请稍候':state.active?'停止':'开始录音';
                document.documentElement.toggleAttribute('data-desktop-library-ready',state.locked===false);
                // 刷新页面、账号还没核实时，正在录的也要能停。
                button.disabled=!!state.busy || !!state.locked && !state.active;
                button.dataset.active=String(!!state.active);
                button.title=state.active?'停止并保存录音'+(state.hint?' · '+state.hint:''):state.locked?'请先登录并核实录音账号':'开始录音 · 录完再归类';
                button.setAttribute('aria-label',state.active?'停止录音 '+state.clock+(state.paused?' 已暂停':''):label);
                const text=button.querySelector('span');
                if(text.textContent!==label)text.textContent=label;
                const clock=button.querySelector('time'),value=state.active?state.clock:'';
                if(clock.textContent!==value)clock.textContent=value;
                if(!state.active || state.paused)paintLevel(null);
                const pause=document.querySelector('[data-desktop-record-pause]');
                if(pause){
                  pause.hidden=!state.active;pause.disabled=!!state.busy;
                  const action=state.paused?'继续录音':'暂停录音';
                  if(pause.textContent!==action)pause.textContent=action;
                }
                const note=document.querySelector('[data-desktop-record-note]'),said=state.note||'';
                if(note){note.hidden=!said;if(note.textContent!==said)note.textContent=said;}
              };
              // 音量条：读不到音量时不显示。
              const paintLevel=level=>{
                const button=document.querySelector('[data-desktop-record]');
                if(!button)return;
                button.toggleAttribute('data-desktop-level',level!==null);
                if(level!==null)button.querySelector('i b').style.transform='scaleX('+level+')';
              };
              const attach=()=>{
                // Keep the semantic heading and form names. Only the native caption supplies branding.
                const heading=document.querySelector('#main.minimal-login .login-brand h1.brand-title');
                if(heading?.textContent==='好多鱼工作台'){
                  const form=document.querySelector('#main.minimal-login :is(#login-form,#setup-form)');
                  const purpose=form?.getAttribute('aria-label') || (form?.id==='login-form'?'登录':'设置用户名和密码');
                  heading.textContent=purpose;
                  heading.closest('.login-brand').dataset.desktopPurpose='';
                }
                const nav=document.querySelector('#site-nav .nav-list');
                if(!nav)return;
                const settings=document.querySelector('#site-nav .sidebar-bottom [data-nav=settings]');
                if(settings && !settings.parentNode.querySelector('[data-desktop-record]')){
                  const button=document.createElement('button');
                  button.type='button';button.dataset.desktopRecord='';
                  button.innerHTML='<svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" aria-hidden="true"><path d="M9 11V6a3 3 0 0 1 6 0v5a3 3 0 0 1-6 0M5 11a7 7 0 0 0 14 0M12 18v3"/><rect x="6" y="6" width="12" height="12" rx="2" fill="currentColor"/></svg><span></span><time></time><i aria-hidden="true"><b></b></i>';
                  button.addEventListener('click',e=>{if(e.isTrusted){e.stopPropagation();toggle();}});
                  const pause=document.createElement('button');
                  pause.type='button';pause.dataset.desktopRecordPause='';pause.hidden=true;
                  pause.addEventListener('click',e=>{if(e.isTrusted){e.stopPropagation();togglePause();}});
                  const note=document.createElement('p');
                  note.dataset.desktopRecordNote='';note.hidden=true;note.setAttribute('role','status');
                  settings.before(note,pause,button);paint();chrome.webview.postMessage('record-state');
                }
                const existing=nav.querySelector('[data-desktop-recordings]');
                const diary=nav.querySelector('[data-nav=diary],[data-nav=ideas]');
                if(existing){
                  if(diary && diary.nextElementSibling!==existing)diary.after(existing);
                  const history=!!document.querySelector('#notes-recordings:not([hidden])');
                  const active=history || document.documentElement.hasAttribute('data-desktop-recordings-open');
                  existing.classList.toggle('active',active);
                  // The website replaces the whole bottom bar when the recording flag arrives.
                  const bar=document.querySelector('.mobile-nav.workbench-navigation');
                  if(bar){
                    let local=bar.querySelector('[data-desktop-compact-library]');
                    if(!local){
                      local=document.createElement('button');
                      local.type='button';local.className='mobile-nav-item';
                      local.dataset.desktopCompactLibrary='';
                      local.innerHTML=existing.innerHTML;
                      local.onclick=existing.onclick;
                      const after=bar.querySelector('[data-nav=diary],[data-nav=ideas]');
                      if(after)after.after(local);else bar.append(local);
                    }
                    local.classList.toggle('active',active);
                  }
                  return;
                }
                const link=document.createElement('a');
                link.className='nav-item';
                link.dataset.desktopRecordings='';link.href='#recordings';link.title='录音库';link.setAttribute('aria-label','录音库');
                link.innerHTML='<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" aria-hidden="true"><path d="M3 10v4m4-8v12m5-15v18m5-14v10m4-7v4"/></svg><span class="nav-label">录音库</span>';
                link.onclick=e=>{e.preventDefault();e.stopPropagation();
                  if(state.locked!==false && historyButton())historyButton().click();
                  else chrome.webview.postMessage('open-recordings')};
                link.classList.toggle('active',document.documentElement.hasAttribute('data-desktop-recordings-open'));
                if(diary)diary.after(link);else nav.append(link);
                const update=document.createElement('a');
                update.className='nav-item';update.dataset.desktopUpdate='';update.href='#update';
                update.innerHTML='<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true"><path d="M12 3v12m-5-5 5 5 5-5M5 21h14"/></svg><span class="nav-label"></span>';
                update.onclick=e=>{e.preventDefault();e.stopPropagation();chrome.webview.postMessage('desktop-settings/update-install')};
                nav.append(update);paintUpdate();
              };
              let updateVersion=null;
              const paintUpdate=()=>{
                const update=document.querySelector('[data-desktop-update]');if(!update)return;
                update.hidden=!updateVersion;update.style.display=updateVersion?'':'none';
                const text='有可用更新'+(updateVersion?' '+updateVersion:'');
                update.title=text;update.setAttribute('aria-label',text);
                update.querySelector('.nav-label').textContent=text;
                update.style.color='var(--accent, var(--color-primary))';
              };
              chrome.webview.addEventListener('message',({data})=>{
                if(data?.kind==='desktop-record'){state=data;paint();return;}
                if(data?.kind==='desktop-record-level'){paintLevel(typeof data.level==='number'?data.level:null);return;}
                if(data?.kind!=='desktop-update')return;
                updateVersion=typeof data.version==='string' && data.version?data.version:null;paintUpdate();
              });
              // 录音库打开时，侧栏只高亮「录音库」；点侧栏其他模块就收起录音页。
              document.addEventListener('click',e=>{
                if(!document.documentElement)return;
                const item=e.target.closest?.('#site-nav .nav-item, #site-nav .brand');
                if(!item || item.matches('[data-desktop-recordings],[data-desktop-update]'))return;
                if(document.documentElement.hasAttribute('data-desktop-recordings-open'))chrome.webview.postMessage('close-recordings');
              },true);
              document.addEventListener('DOMContentLoaded',()=>{
                // documentElement only exists once parsing starts, so observe it here, not at document creation.
                // The site can finish loading its recording flag, or replace its navigation,
                // while the local library is already open.
                // The site's persistent storage warning sits outside #app, beneath the WPF overlay.
                let lastNotice='';
                new MutationObserver(()=>{
                  const text=document.getElementById('rl-held-notice')?.textContent || '';
                  if(text===lastNotice)return;
                  lastNotice=text;
                  if(document.documentElement.hasAttribute('data-desktop-recordings-open'))
                    chrome.webview.postMessage('recording-notice-changed');
                }).observe(document.body,{childList:true,subtree:true,characterData:true});
                let historyAvailable;
                const syncHistory=()=>{
                  if(!document.documentElement.hasAttribute('data-desktop-recordings-open')){
                    historyAvailable=undefined;
                    return;
                  }
                  const available=!!historyButton();
                  if(available===historyAvailable)return;
                  historyAvailable=available;
                  chrome.webview.postMessage(available?'site-history-on':'site-history-off');
                };
                new MutationObserver(()=>{
                  syncHistory();
                  const open=document.documentElement.hasAttribute('data-desktop-recordings-open');
                  const active=open || !!document.querySelector('#notes-recordings:not([hidden])');
                  document.querySelectorAll('[data-desktop-recordings],[data-desktop-compact-library]').forEach(n=>n.classList.toggle('active',active));
                }).observe(document.documentElement,{attributes:true,attributeFilter:['data-desktop-recordings-open']});
                // Browser zoom can cross the mobile breakpoint without resizing the WPF window.
                window.addEventListener('resize',()=>{
                  if(document.documentElement.hasAttribute('data-desktop-recordings-open'))chrome.webview.postMessage('fit-recordings');
                });
                // The website enforces style-src 'self'. Use a constructed sheet rather
                // than inline style elements, without changing the site's policy.
                const sheet=new CSSStyleSheet();
                sheet.replaceSync(`html[data-desktop-recordings-open] #site-nav .nav-item.active:not([data-desktop-recordings]){background:transparent;color:var(--ink-2)}html[data-desktop-recordings-open] #site-nav .nav-item.active:not([data-desktop-recordings])>svg{color:inherit}
                  #site-nav .sidebar-brand .brand,#app .mobile-brand,#app .mobile-bar .mobile-build-info{display:none}
                  #app #main.minimal-login .login-brand[data-desktop-purpose] .brand-mark{display:none}
                  #app [data-desktop-compact-library]{display:none}
                  html[data-desktop-library-ready]:has(#site-nav [data-desktop-recordings]):has(.mobile-nav [data-desktop-compact-library]):has(.library-link[data-rl-action=open-library]:enabled) #app [data-notes-view=recordings]{display:none}
                  @media(max-width:767px){
                    html[data-desktop-library-ready] #app .mobile-nav:has([data-desktop-compact-library]){
                      grid-template-columns:none;grid-auto-flow:column;grid-auto-columns:minmax(0,1fr)}
                    html[data-desktop-library-ready] #app .mobile-nav [data-desktop-compact-library]{
                      display:flex;background:transparent;color:var(--ink-2);border:0;font-family:inherit;cursor:pointer}
                    html[data-desktop-library-ready] #app .mobile-nav [data-desktop-compact-library].active{color:var(--accent);background:var(--accent-weak)}
                    html[data-desktop-library-ready] #app .mobile-nav:has([data-desktop-compact-library]) .library-link{display:none}
                  }
                  @media(min-width:768px){
                    html:not([data-desktop-library-ready]) #site-nav:has(.library-link:enabled) [data-desktop-recordings]{display:none}
                    html[data-desktop-library-ready]:has(#site-nav [data-desktop-recordings]) :is(#site-nav .library-link,#app .rl-new[data-rl-action=record]){display:none}
                    #app #daily-notes .notes-daycard:not(:has(#daily-score,.diary-title-card)){
                      grid-template-columns:minmax(0,1fr) auto;padding-inline-end:0;border-inline-end:0}
                    #app #daily-notes .notes-daycard .notes-entry-toolbar{justify-self:end}
                    #app .review-quadrant-figure .review-trend-chart:has(svg[height="270"]:not([viewBox])){
                      max-width:900px;margin-inline:auto}
                  }
                  @media(min-width:768px){#site-nav .sidebar-brand{display:none}}
                  /* The site replaces the group on navigation, losing its horizontal scroll position. */
                  #app #main>.page-tabs:has([data-action=settings-tab]){
                    display:flex;flex-wrap:wrap;margin-inline:auto;width:100%;max-width:980px;box-sizing:border-box}
                  @media(max-width:420px){
                    #app #main>.page-tabs:has([data-action=settings-tab]){
                      display:grid;grid-template-columns:repeat(2,minmax(0,1fr));overflow:visible}
                    #app #main>.page-tabs>[data-action=settings-tab]{
                      min-width:0;min-height:44px;white-space:normal;overflow-wrap:anywhere}
                  }
                  #site-nav [data-desktop-record]{display:flex;align-items:center;justify-content:flex-start;gap:10px;width:100%;min-height:42px;padding:8px 12px;margin:0 0 4px;
                    color:var(--color-text,currentColor);background:transparent;border:0;border-radius:var(--skin-radius-control,12px);
                    font:inherit;font-variant-numeric:tabular-nums;cursor:pointer}
                  #site-nav [data-desktop-record]:hover{background:var(--color-surface-muted,rgba(128,128,128,.1))}
                  #site-nav [data-desktop-record][data-active=true]{color:var(--color-danger,#ad4132)}
                  [data-desktop-record][data-active=true] path,[data-desktop-record][data-active=false] rect{display:none}
                  [data-desktop-record] svg{flex:none}
                  [data-desktop-record] span{white-space:nowrap}
                  [data-desktop-record] time:empty{display:none}
                  #site-nav [data-desktop-record]{position:relative}
                  [data-desktop-record] i{display:none;position:absolute;left:12px;right:12px;bottom:3px;height:3px;border-radius:2px;overflow:hidden;background:var(--color-surface-muted,rgba(128,128,128,.2))}
                  [data-desktop-record][data-desktop-level] i{display:block}
                  [data-desktop-record] i b{display:block;height:100%;background:currentColor;transform:scaleX(0);transform-origin:left}
                  #site-nav [data-desktop-record-pause]{display:block;width:100%;min-height:34px;padding:4px 12px;margin:0 0 4px;text-align:center;
                    color:var(--color-text,currentColor);background:var(--color-surface-muted,rgba(128,128,128,.1));border:0;border-radius:var(--skin-radius-control,12px);font:inherit;cursor:pointer}
                  #site-nav [data-desktop-record-note]{margin:0 0 6px;padding:0 4px;color:var(--color-danger,#ad4132);font-size:12px;line-height:1.5;overflow-wrap:anywhere}
                  #site-nav :is([data-desktop-record-pause],[data-desktop-record-note])[hidden]{display:none}
                  #site-nav .sidebar-bottom{container-type:inline-size}
                  @container (max-width:132px){
                    #site-nav [data-desktop-record]{flex-direction:column;justify-content:center;gap:1px;padding:3px 0;font-size:min(12px,20cqi);line-height:1.2}
                    #site-nav [data-desktop-record] svg{width:22px;height:22px}
                    #site-nav [data-desktop-record][data-active=true] span{display:none}
                    #site-nav [data-desktop-record-pause]{padding:4px 0;font-size:min(12px,20cqi)}
                    #site-nav [data-desktop-record-note]{padding:0;font-size:11px}
                  }
                `);
                document.adoptedStyleSheets.push(sheet);
                attach();
                new MutationObserver(changes=>{
                  if(changes.some(change=>change.type==='childList'))attach();
                  syncHistory();
                }).observe(document.querySelector('#app') || document.body,{childList:true,subtree:true,attributeFilter:['disabled']});
                chrome.webview.postMessage('desktop-settings/update-read');
              },{once:true});
            }
            """.Replace("__TOGGLE__",toggleToken));
        await core.AddScriptToExecuteOnDocumentCreatedAsync(SettingsScript);
        EnableNativeStickyEntry(core);
        await InstallReadingEntryAsync(core, environment);
#endif
        await InstallWebsiteFollowAsync(core);
        InstallReconnect();
        core.Navigate(WebsiteHome);
    }
    private const string PageState = """
        (() => {
          if (!document.querySelector('meta[name=haoduoyu-shell-version]') || document.querySelector('#app[aria-hidden=true]')) return 0;
          if (document.querySelector('#main.minimal-login #login-form,#main.minimal-login #setup-form')) return 2;
          return document.querySelector('.shell[data-user] #main') ? 1 : 0;
        })()
        """;
    private bool loginPage;
    private int pageProbe;
    private async Task CheckWebsitePage()
    {
        if(surfaceClosed || !IsWebsite(Core.Source))return;
        int generation=websiteGeneration, probe=++pageProbe;
        try {
            var state=await Core.ExecuteScriptAsync(PageState);
            if(generation!=websiteGeneration || surfaceClosed || probe!=pageProbe || offlineDraftUnsaved)return;
            if(state=="2"){
                if(!loginPage)EnterLoginPage();
                return;
            }
            if(state!="1" || websiteReady)return;
#if DESKTOP_NATIVE_STICKY_CANDIDATE
            if(logoutGeneration==generation){
                // A stale shell cannot restore a permit. Even an online 200 while
                // the sign-out POST is in flight is not a final login decision.
                if(await Core.ExecuteScriptAsync("window.__desktopSigningOut===true")!="false")return;
                if(surfaceClosed || generation!=websiteGeneration || probe!=pageProbe)return;
                RecordingSession user;
                try{user=await RecordingUser();}
                catch(Exception){user=new(null,"");}
                if(surfaceClosed || generation!=websiteGeneration || probe!=pageProbe)return;
                if(user.Rejected){_=ReturnToLogin();return;}
                if(user.Offline || user.Owner==null){caption.QueueNotice=LogoutNotice;return;}
                ClearLogoutNotice();
            }
#endif
            loginPage=false;
            // 开屏时网站已有装好的新版：先换上，主人看到的第一页就是新版。
            if (!revealed && await FollowAtStartupAsync(generation)) return;
            if (generation != websiteGeneration || surfaceClosed || offlineDraftUnsaved || probe!=pageProbe) return;
            websiteReady = true;
            try { await RememberWebsiteVersion(generation); } catch (IOException) { /* The live page remains usable. */ }
            if (generation!=websiteGeneration || surfaceClosed)return;
            ClearWebsiteRecovery();
            RevealContent();
            PublishUpdateState();
#if DESKTOP_NATIVE_STICKY_CANDIDATE
            _=ResumeNativeQueues(generation);
#else
            ready.TrySetResult();
#endif
            _ = CarryPendingTodosAsync();
            _ = FollowAfterLoadAsync(generation);
#if !DESKTOP_NATIVE_STICKY_CANDIDATE
            await OfferWebsiteDraftAsync();
#endif
        } catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    private void VerifyExpiredSession()
    {
        if(surfaceClosed || !websiteReady)return;
        _=ReturnToLogin();
    }

    private async Task ReturnToLogin()
    {
        EnterLoginPage();
        var generation=websiteGeneration;
        // Let the website finish forgetting the old session before falling back to a reload.
        await Task.Delay(1500);
        if(surfaceClosed || generation!=websiteGeneration || !loginPage)return;
        try {
            if(await Core.ExecuteScriptAsync(PageState)!="2" && generation==websiteGeneration && loginPage)
                Core.Navigate(WebsiteHome);
        } catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    private void EnterLoginPage()
    {
        loginPage=true;
        websiteReady=false;
        ++websiteGeneration; // Cancel recovery and invalidate replies from the old workbench.
        websiteWorkReminders=[];workRemindersDay=null;
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        ClearLogoutNotice();
        PauseNativeQueues();
        ForgetRecordingSession();
        websiteFocusSession=default;websiteFocusKnown=false;focusReadAt=default;
        caption.Widget.IsEnabled=false;
        if(stickyWindow?.Content is Haoduoyu.NativeSticky.GlassTodoView view)view.RequireLogin(true);
        // 只剩书房或小窗在屏幕上时，关掉它就什么都看不到了，把登录页拿出来。
        bool onlyReading=!IsVisible && (readingWindow is {IsVisible:true} || roomWindow is not null || closeWhenRoomCloses);
        CloseReading();
        CloseRoom();
        if(onlyReading)ShowWorkspace();
#endif
        ClearWebsiteRecovery();
        RevealContent();
        if(loadingOffscreen)ShowWorkspace();
    }

#if DESKTOP_NATIVE_STICKY_CANDIDATE
    private const string LogoutNotice=" · 退出未完成，请联网后重试";
    private int logoutGeneration=-1;
    private void ClearLogoutNotice()
    {
        if(caption.QueueNotice==LogoutNotice)caption.QueueNotice="";
    }
    private async Task RecheckLogoutAsync(int generation)
    {
        while(!surfaceClosed && generation==websiteGeneration && !websiteReady){
            await Task.Delay(TimeSpan.FromSeconds(3));
            if(surfaceClosed || generation!=websiteGeneration || websiteReady)return;
            await CheckWebsitePage();
        }
    }

    private void LockNativeLogin()
    {
        ClearLogoutNotice();
        ++websiteGeneration;
        websiteReady=false;
        ForgetRecordingSession();
        PauseNativeQueues();
        caption.Widget.IsEnabled=false;
        if(stickyWindow?.Content is Haoduoyu.NativeSticky.GlassTodoView pane)pane.RequireLogin(true);
        CloseReading();
        CloseRoom();
    }

    private bool nativeQueuesReady;
    /// <summary>账号没核实前停下本机队列和录音库。keepRecording 时正在录的接着往本机录，核对完账号再说。</summary>
    private void PauseNativeQueues(bool keepRecording=false)
    {
        Interlocked.Increment(ref SiteLogin.RecordingEpoch);
        _=StopHistoryDownloads();
        nativeQueuesReady=false;
        recordingIdentity=Haoduoyu.OriginalUi.Recorder.RecordingIdentity.Locked;
        recordingLibrary=null;
        CloseRecordings();
        widgetRecorder?.PauseForLogin(keepRecording);
    }

    private async Task ResumeNativeQueues(int generation)
    {
        bool first=true;
        while(!surfaceClosed && websiteReady && generation==websiteGeneration){
            string? scope=null;
            RecordingSession account=new(null,"");
            try {
                scope=await CurrentWebsiteScope();
                if(surfaceClosed || !websiteReady || generation!=websiteGeneration)return;
                account=await RecordingUser();
            } catch(Exception) { /* No verified reader. Leave audio untouched. */ }
            if(surfaceClosed || !websiteReady || generation!=websiteGeneration)return;
            if(account.Rejected){_=ReturnToLogin();return;}
            if(generation==logoutGeneration && (account.Offline || account.Owner==null || scope==null)){
                caption.QueueNotice=LogoutNotice;
                await Task.Delay(TimeSpan.FromSeconds(3));
                continue;
            }
            ClearLogoutNotice();
            if(account.Owner==null)ForgetRecordingSession();
            else widgetRecorder?.ConfirmOwner(account.Owner);
            bool granted=false;
            try{
                if(scope!=null && !account.Offline){
                    // Separate drafts even when the server exposes one shared workspace alias.
                    nativeQueuesReady=UseNativeScope(account.Owner??scope);
                    if(nativeQueuesReady && account.Owner!=null)granted=UseRecordingSession(account,scope);
                }else if(account.Offline && scopeLoaded && nativeScope!=null){
                    granted=UseRecordingSession(account,nativeScope);
                }
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or JsonException){
                caption.QueueNotice=" · 账号未能核实，原音仍在本机";
            }
            if(!granted && recordingIdentity!=Haoduoyu.OriginalUi.Recorder.RecordingIdentity.Locked){
                // 这一轮只是没问清楚是谁（网站出错或断续联网），不是换了账号：正在录的接着往本机录。
                PauseNativeQueues(keepRecording:true);
                ForgetRecordingSession();
                caption.Widget.IsEnabled=false;
                if(stickyWindow?.Content is Haoduoyu.NativeSticky.GlassTodoView covered)covered.RequireLogin(true);
                first=true;
            }
            if(scope==null && scopeLoaded)ready.TrySetResult();
            if((first && granted) || nativeQueuesReady){
                first=false;
                caption.Widget.IsEnabled=true;
                ready.TrySetResult();
                if(stickyWindow?.Content is Haoduoyu.NativeSticky.GlassTodoView view)view.RequireLogin(false);
                refreshWidget?.Invoke();
                _=OpenWidgetWhenReadyAsync();
                OfferWaitingClassification();
            }
            if(nativeQueuesReady){
                if(File.Exists(OriginFile))_=ShowSkippedItems(nativeScope!,generation);
                widgetRecorder?.ResumeAfterLogin();
                _=ReplayWidgetNotes();
                for(int i=0;i<pendingFocus.Count;i++)
                    if(Owns(pendingFocus[i].Scope))pendingFocus[i]=pendingFocus[i] with {RetryAt=default};
                _=PollWebsiteFocus();
                _=OfferWebsiteDraftAsync();
                return;
            }
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
    }
#endif

    private async Task WatchWebsiteAsync(int generation)
    {
        await Task.Delay(TimeSpan.FromSeconds(45));
        if (!surfaceClosed && !websiteReady && generation == websiteGeneration) await TryWebsiteRecovery(generation);
    }
    private bool cacheTried;
    private async Task TryWebsiteRecovery(int generation)
    {
        if(!cacheTried && !offlineDraftUnsaved){
            cacheTried=true;
            try {if(await NavigateLastCacheAsync(generation))return;} catch(Exception){ }
        }
        if(!surfaceClosed && generation==websiteGeneration && !websiteReady)ShowWebsiteRecovery();
    }
    private sealed class WebsiteRequestException(int status, string? code) : InvalidOperationException("网站未确认操作，请核对原记录。")
    {
        public int Status { get; } = status;
        public string? Code { get; } = code;
    }

    private Task<JsonElement> WebsiteCallAsync(string method, object? input) => WebsiteCallAsync(method, input, false);

    /// <summary>userGesture：这次调用是主人刚点了按钮引起的。网站要打开「选文件」这类只认本人操作的窗口时才用。</summary>
    private async Task<JsonElement> WebsiteCallAsync(string method, object? input, bool userGesture)
    {
        if (!IsWebsite(Core.Source) || !websiteReady) throw new InvalidOperationException("网站尚未就绪");
        // 有调用在等网站回话时不重新载入页面（见 OriginalUiWindow.WebsiteFollow.cs）。
        websiteCalls++;
        try { return await CallWebsiteAsync(method, input, userGesture); }
        finally { websiteCalls--; }
    }

    private async Task<JsonElement> CallWebsiteAsync(string method, object? input, bool userGesture = false)
    {
        var generation = websiteGeneration;
        var call = "location.origin==='https://haoduoyu.xyz' && self===top && window.haoduoyuDesktop[" +
            JsonSerializer.Serialize(method) + "](" + JsonSerializer.Serialize(input) + ")";
        if(method=="widgetServerNotes"){
            call="location.origin==='https://haoduoyu.xyz' && self===top && (async ({date,category})=>{"+
                "const r=await fetch('/api/v1/note-entries?'+new URLSearchParams({date,category}),{cache:'no-store',headers:{'X-Note-Labels-Version':'3'}});"+
                "if(!r.ok)throw Object.assign(new Error(),{status:r.status,code:(await r.json()).error?.code});return (await r.json()).data;})("+JsonSerializer.Serialize(input)+")";
        }
        if(method=="createLabel"){
            call="location.origin==='https://haoduoyu-desktop' || location.origin==='https://haoduoyu.xyz' ? self===top && (async ({name,save_id})=>{"+
                "const r=await fetch('/api/v1/note-entries/labels',{method:'POST',headers:{'Content-Type':'application/json','X-Note-Labels-Version':'3','X-Note-Labels-Archive':'1'},body:JSON.stringify({name,save_id})});"+
                "if(!r.ok)throw Object.assign(new Error(),{status:r.status,code:(await r.json()).error?.code});return (await r.json()).data;})("+JsonSerializer.Serialize(input)+") : Promise.reject(new Error('ORIGIN'))";
        }
        // Runtime.evaluate omits custom Error fields on rejected promises. Keep the site's HTTP status and code.
        var expression = "Promise.resolve(" + call + ").then(value=>({value}), error=>({status:error?.status??0,code:error?.code??null}))";
        var result = await Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            JsonSerializer.Serialize(new { expression, awaitPromise = true, returnByValue = true, userGesture }));
        using var doc = JsonDocument.Parse(result);
        // A definite rejection can arrive just after loginLost has begun navigating.
        if(doc.RootElement.TryGetProperty("result",out var resultNode) && resultNode.TryGetProperty("value",out var envelope)
            && envelope.ValueKind==JsonValueKind.Object && envelope.TryGetProperty("status",out var httpStatus)
            && httpStatus.GetInt32()==401 && envelope.GetProperty("code").GetString()=="LOGIN_REQUIRED"){
            if(generation==websiteGeneration && !surfaceClosed && !loginPage){
                _=ReturnToLogin();
            }
            throw new WebsiteRequestException(401,"LOGIN_REQUIRED");
        }
        if (generation != websiteGeneration || doc.RootElement.TryGetProperty("exceptionDetails", out _))
            throw new InvalidOperationException("网站未确认操作，请核对原记录。");
        var reply = doc.RootElement.GetProperty("result").GetProperty("value");
        if (reply.TryGetProperty("status", out var status))
            throw new WebsiteRequestException(status.GetInt32(), reply.GetProperty("code").GetString());
        return reply.TryGetProperty("value", out var value) ? value.Clone() : default;
    }
    private OfflineDraft? ReadOfflineDraft()
    {
        FileSystemTrust.RejectLinksInExistingPath(WebsiteDraft);
        return File.Exists(WebsiteDraft) ? JsonSerializer.Deserialize<OfflineDraft>(File.ReadAllText(WebsiteDraft)) : null;
    }
    private bool offeringDraft;
    private bool offlineDraftUnsaved;
    private async Task OfferWebsiteDraftAsync()
    {
        if (offeringDraft || !IsVisible || loadingOffscreen) return;
        offeringDraft = true;
        try {
            var draft = ReadOfflineDraft();
            if (draft == null || string.IsNullOrWhiteSpace(draft.Text)) return;
            if (MessageBox.Show(this, draft.Text, "将断网草稿交给网站，添加为待办？",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var result = await WebsiteCallAsync("createTodo", new {id = draft.Id, date = draft.Date, text = draft.Text});
            if (result.GetProperty("id").GetGuid() == draft.Id && result.GetProperty("text").GetString() == draft.Text.Trim() &&
                result.GetProperty("date").GetString() == draft.Date && ReadOfflineDraft() == draft)
                File.Delete(WebsiteDraft);
        } catch (Exception ex) { MessageBox.Show(this, "断网草稿仍在本机。\n" + ex.Message); }
        finally { offeringDraft = false; }
    }
    private void ShowWebsiteRecovery()
    {
        if (surfaceClosed) return;
        if (websiteError != null) { WebsiteAttemptFailed(); return; }
        websiteReady = false;
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        PauseNativeQueues(keepRecording:true);
#endif
        var panel = new StackPanel { Margin = new Thickness(32), MaxWidth = 600 };
        panel.Children.Add(new TextBlock { Text = "网站暂时打不开", FontSize = 24 });
        panel.Children.Add(new TextBlock { Text = "可以先记一条待办，联网后确认提交。", Margin = new Thickness(0,12,0,8) });
        var draft = new OfflineDraft(Guid.NewGuid(), DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd"), "");
        var draftReadable=true;
        try { draft=ReadOfflineDraft() ?? draft; }
        catch (Exception ex) {
            draftReadable=false;
            panel.Children.Add(new TextBlock { Text="旧草稿未能读取，原文件已保留。"+ex.Message,TextWrapping=TextWrapping.Wrap });
        }
        var editor = new TextBox { IsReadOnly=!draftReadable, Text = draft.Text, MaxLength = 500, MinHeight = 96, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock();
        recoveryEditor = editor;
        editor.TextChanged += (_, _) => {
            recoveryEditedAt = DateTime.UtcNow;
            try {
                var tmp = WebsiteDraft + ".tmp";
                FileSystemTrust.RejectLinksInExistingPath(tmp);
                File.WriteAllText(tmp, JsonSerializer.Serialize(draft with { Text = editor.Text }));
                File.Move(tmp, WebsiteDraft, true);
                offlineDraftUnsaved=false;
                status.Text = "已保存到本机";
            } catch (Exception e) { offlineDraftUnsaved=true; status.Text = "草稿保存失败，请先复制原文："+e.Message; }
        };
        panel.Children.Add(editor);
        panel.Children.Add(status);
        var retry = new Button { Content = "重试", Margin = new Thickness(0,12,0,4) };
        retry.Click += (_, _) => RetryWebsite(byOwner: true);
        reconnectStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,12,0,0) };
        System.Windows.Automation.AutomationProperties.SetLiveSetting(reconnectStatus, System.Windows.Automation.AutomationLiveSetting.Polite);
        var cache = new Button { Content = "用上次缓存" };
        cache.Click += async (_, _) => {
            if(offlineDraftUnsaved)return;
            try {
                status.Text = await NavigateLastCacheAsync() ? "正在打开上次可用的网站缓存。" : "此设备还没有可用的网站缓存，可继续写草稿。";
            } catch (Exception) { status.Text = "上次缓存暂不可用，可重试联网或继续写草稿。"; }
        };
        // 素描皮肤：墨色主按钮，次要按钮只留细线框。
        var ink=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(35,33,30));
        foreach(var button in new[]{retry,cache}){
            var primary=button==retry;
            button.Background=SystemParameters.HighContrast?SystemColors.HighlightBrush:primary?ink:System.Windows.Media.Brushes.Transparent;
            button.Foreground=SystemParameters.HighContrast?SystemColors.HighlightTextBrush:primary
                ?new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(251,250,247)):ink;
            button.BorderBrush=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(201,196,186));
            button.BorderThickness=new Thickness(primary || SystemParameters.HighContrast?0:1);button.Padding=new Thickness(18,9,18,9);
            button.HorizontalAlignment=HorizontalAlignment.Left;
        }
        if(!SystemParameters.HighContrast)System.Windows.Documents.TextElement.SetForeground(panel,ink);
        panel.Children.Add(reconnectStatus);
        panel.Children.Add(retry);
        panel.Children.Add(cache);
        websiteError = new Border { Margin = new Thickness(0,WorkbenchCaption.RowHeight,0,0), Background = SystemParameters.HighContrast?SystemColors.WindowBrush:new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(247,246,242)), Child = new ScrollViewer { Content=panel, VerticalScrollBarVisibility=ScrollBarVisibility.Auto } };
        RevealContent();
        windowSurface.Children.Add(websiteError);
        WebsiteAttemptFailed();
    }
}
#endif
