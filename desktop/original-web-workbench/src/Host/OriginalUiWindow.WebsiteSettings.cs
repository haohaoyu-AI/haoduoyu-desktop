#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private const string SettingsScript="""
        if(self===top && location.origin==='https://haoduoyu.xyz'){
          const send=command=>chrome.webview.postMessage('desktop-settings/'+command);
          let updateState={version:null,current:'',phase:'',found:'',percent:-1,detail:'',checkedAt:''};
          function paintUpdate(){
            const line=document.querySelector('#desktop-update-line');if(!line)return;
            const check=document.querySelector('#desktop-update');
            const label=document.querySelector('#desktop-update-label');
            const install=document.querySelector('#desktop-update-install');
            const retry=document.querySelector('#desktop-update-retry');
            const s=updateState;
            const when=s.checkedAt?(' · '+s.checkedAt):'';
            const busy=s.phase==='checking'||s.phase==='downloading';
            if(check){check.disabled=busy;check.classList.toggle('is-checking',s.phase==='checking');check.setAttribute('aria-busy',busy?'true':'false');}
            if(label)label.textContent=s.phase==='checking'?' 正在检查…':' 检查更新';
            if(retry){retry.hidden=s.phase!=='failed';retry.disabled=busy;retry.style.display=s.phase==='failed'?'':'none';}
            if(install)install.style.display=s.version?'':'none';
            if(s.phase==='checking')line.textContent='正在向 GitHub 核对版本…';
            else if(s.phase==='downloading')line.textContent='发现 '+(s.found||'')+'，下载中 '+(s.percent>=0?s.percent+'%':'…');
            else if(s.phase==='failed')line.textContent=(s.detail||'检查更新没有完成，请稍后重试。')+when;
            else if(s.phase==='note')line.textContent=s.detail;
            else if(s.version)line.textContent='当前 '+s.current+' · 有可用更新 '+s.version+when;
            else if(s.phase==='latest')line.textContent='已是最新（'+s.current+'）'+when;
            else line.textContent=s.current?('当前版本 '+s.current):'';
          }
          const updateSheet=new CSSStyleSheet();
          updateSheet.replaceSync('#desktop-update-spin{display:inline-block}#desktop-update.is-checking #desktop-update-spin{animation:desktop-update-spin .8s linear infinite}#desktop-update:disabled{opacity:.72;cursor:default}@keyframes desktop-update-spin{to{transform:rotate(360deg)}}');
          document.adoptedStyleSheets.push(updateSheet);
          // 新版网站在设置的「通用、录音、关于」里各留了一个位置；旧版没有，仍放在原来的标签页里。
          const slot=name=>document.querySelector('[data-client-slot="'+name+'"]');
          const slotted=()=>!!document.querySelector('[data-client-slot],[data-action=settings-tab][data-tab=about]');
          // where 是父节点和放在谁前面。没有位置时，这一块跟着收起来。
          function place(id,where,build){
            const existing=document.getElementById(id);
            if(!where){existing?.remove();return;}
            if(existing){
              if(existing.parentNode===where.parent)return;
              existing.remove();
            }
            const section=document.createElement('section');
            section.className='card panel';section.id=id;
            build(section);where.parent.insertBefore(section,where.before);
            // 只在新放上去时画，不然会和下面盯着页面变化的观察者互相触发。
            if(id==='desktop-update-settings'){paintUpdate();send('update-read');}
            else send('read');
          }
          function heading(section,text){const h=document.createElement('h2');h.textContent=text;section.append(h);}
          function buttons(section){
            const actions=document.createElement('div');actions.className='head-actions';section.append(actions);
            return (label,command)=>{
              const b=document.createElement('button');b.type='button';b.className='btn small';b.textContent=label;
              b.onclick=e=>{if(e.isTrusted)send(command)};actions.append(b);return b;
            };
          }
          function hint(section,id){
            const p=document.createElement('p');p.id=id;p.className='hint';p.style.whiteSpace='pre-line';section.append(p);return p;
          }
          function picker(section,text,id,options,command){
            const label=document.createElement('label'),select=document.createElement('select');
            select.id=id;select.className='input';label.className='form-field field-spaced';
            for(const [name,value] of options)select.add(new Option(name,value));
            select.onchange=e=>{if(e.isTrusted)send(command+'/'+select.value)};
            label.append(text+' ',select);section.append(label);
          }
          function updateCard(section){
            heading(section,'桌面端更新');
            const line=document.createElement('p');line.id='desktop-update-line';line.className='hint';
            const actions=document.createElement('div');actions.className='head-actions';
            const check=document.createElement('button');check.className='btn small';check.id='desktop-update';
            const spin=document.createElement('span');spin.id='desktop-update-spin';spin.setAttribute('aria-hidden','true');spin.textContent='⟳';
            const label=document.createElement('span');label.id='desktop-update-label';label.textContent=' 检查更新';
            check.append(spin,label);
            // 点下去先在页面上转起来，不等桌面端回话。
            const checkNow=()=>{updateState={...updateState,phase:'checking'};paintUpdate();send('check-update')};
            check.onclick=e=>{if(e.isTrusted&&!check.disabled)checkNow()};
            const retry=document.createElement('button');retry.className='btn small';retry.textContent='重试';retry.id='desktop-update-retry';
            retry.hidden=true;retry.style.display='none';
            retry.onclick=e=>{if(e.isTrusted&&!retry.disabled)checkNow()};
            const install=document.createElement('button');install.className='btn small primary';install.textContent='立即更新';install.id='desktop-update-install';
            install.style.display='none';install.onclick=e=>{if(e.isTrusted)send('update-install')};
            actions.append(check,retry,install);section.append(line,actions);
          }
          function choices(section){
            for(const [key,title] of Object.entries({startup:'登录 Windows 时启动主窗口',alerts:'北京时间 09:00 后提醒今日工作和待办',resident:'关闭主窗口时保留托盘',widgetStartup:'登录 Windows 时只显示挂件',keepWidget:'关闭主窗口时保留挂件'})){
              const line=document.createElement('div'),label=document.createElement('label'),box=document.createElement('input');
              box.type='checkbox';box.dataset.desktopChoice=key;box.onchange=e=>{if(e.isTrusted)send(key+'/'+box.checked)};
              label.className='check-option';label.append(box,' '+title);line.append(label);section.append(line);
            }
          }
          function shortcuts(section){
            picker(section,'录音快捷键','desktop-record-key',['R','M','F9'].map(key=>['Ctrl+Alt+'+key,key]),'shortcut');
            picker(section,'快速记录快捷键','desktop-capture-key',[['Ctrl+Alt+空格','Space'],['Ctrl+Alt+J','J'],['Ctrl+Alt+K','K']],'capture');
            hint(section,'desktop-note-key').textContent='挂件碎碎念快捷键 Ctrl+Alt+N\n阅读小窗快捷键 Ctrl+Alt+B，按一下打开，再按一下收起';
            const status=hint(section,'desktop-shortcut-status');
            status.setAttribute('role','status');status.style.color='var(--color-danger,#ad4132)';
          }
          function zoom(section){
            picker(section,'页面大小','desktop-zoom',[75,85,100,110,125,150,175,200].map(size=>[size+'%',String(size)]),'zoom');
          }
          function localData(section){
            const button=buttons(section);
            button('查看本机旧记录','legacy');button('打开本机备份','backup');button('打开关窗草稿','drafts');button('查看未同步原文','pending');
            hint(section,'desktop-settings-info');
          }
          function recordingButton(section){
            const button=buttons(section)('Windows 录音设置与用量','recording');
            button.dataset.desktopRecordingSettings='';
            button.onclick=e=>{if(e.isTrusted)chrome.webview.postMessage('recording-settings')};
          }
          function keys(section){
            const rows=document.createElement('p');rows.id='desktop-record-keys';rows.style.whiteSpace='pre-line';
            rows.textContent='正在读取网站钥匙…';
            const notice=document.createElement('p');notice.id='desktop-migration-notice';notice.className='hint';
            section.append(rows,notice);
            const button=buttons(section);
            button('去网站管理','manage-keys');
            const migrate=button('一键搬到网站','import-keys');migrate.id='desktop-import-keys';migrate.style.display='none';
            migrate.onclick=e=>{if(e.isTrusted){migrate.disabled=true;notice.textContent='正在搬迁…';send('import-keys')}};
            send('key-list');
          }
          function attach(){
            if(slotted()){
              // 旧位置的那一块先收走，免得同一个选项在页面上有两份。
              place('desktop-widget-tags-settings',null);
              const into=name=>{const parent=slot(name);return parent && {parent,before:null}};
              place('desktop-general-settings',into('general'),section=>{heading(section,'Windows 桌面');choices(section);shortcuts(section);zoom(section);});
              place('desktop-ai-settings',into('recording'),section=>{heading(section,'Windows 录音');recordingButton(section);keys(section);});
              place('desktop-update-settings',into('about'),updateCard);
              place('desktop-local-data',into('about'),section=>{heading(section,'这台电脑上的资料');localData(section);});
              // 网站自己画了同一个按钮时，不重复摆一个。
              const own=document.querySelector('[data-desktop-recording-settings]');
              if(own){
                const site=document.querySelector('[data-rl-action=desktop-settings]:not([hidden])'),display=site?'none':'';
                if(own.style.display!==display)own.style.display=display;
              }
            }else{
              const anchor=document.querySelector('#page-content');
              const before=anchor && {parent:anchor.parentNode,before:anchor};
              const selected=document.querySelector('[data-action=settings-tab][aria-pressed=true]')?.dataset.tab;
              place('desktop-update-settings',document.querySelector('[data-action=settings-tab]') && before,updateCard);
              place('desktop-ai-settings',selected==='ai' && before,section=>{heading(section,'录音 API');keys(section);});
              place('desktop-widget-tags-settings',selected==='todo' && before,section=>{
                heading(section,'Windows 桌面');choices(section);shortcuts(section);zoom(section);
                if(typeof window.haoduoyuDesktop?.recordingIndex!=='function')recordingButton(section);
                localData(section);
              });
            }
          }
          chrome.webview.addEventListener('message',({data})=>{
            if(data?.kind==='desktop-update'){
              updateState={version:data.version||null,current:data.current||'',phase:data.phase||'',found:data.found||'',
                percent:Number.isFinite(data.percent)?data.percent:-1,detail:data.detail||'',checkedAt:data.checkedAt||''};
              paintUpdate();return;
            }
            if(data.kind==='record-keys'){
              const rows=document.querySelector('#desktop-record-keys');if(!rows)return;
              rows.textContent=data.rows;
              document.querySelector('#desktop-migration-notice').textContent=data.notice;
              const button=document.querySelector('#desktop-import-keys');button.style.display=data.local?'':'none';button.disabled=false;
              return;
            }
            if(data.kind!=='desktop-options')return;
            document.querySelectorAll('[data-desktop-choice]').forEach(box=>box.checked=data[box.dataset.desktopChoice]);
            const pick=(id,value)=>{
              const select=document.getElementById(id);if(!select)return;
              // 旧版选过、现在不再给出的那个也照实显示。
              if(![...select.options].some(option=>option.value===value))select.add(new Option('Ctrl+Alt+'+value,value));
              select.value=value;
            };
            pick('desktop-record-key',data.recordKey);pick('desktop-capture-key',data.captureKey);
            const size=document.getElementById('desktop-zoom');if(size)size.value=String(data.zoom);
            const status=document.querySelector('#desktop-shortcut-status');
            if(status){status.textContent=data.status;status.hidden=!data.status;}
            const info=document.querySelector('#desktop-settings-info');if(info)info.textContent=data.info;
          });
          function retryKeys(){if(document.querySelector('#desktop-record-keys')?.textContent==='暂未连上网站，联网后自动同步')send('key-list')}
          addEventListener('online',retryKeys);setInterval(retryKeys,30000);
          document.addEventListener('DOMContentLoaded',()=>{
            attach();new MutationObserver(attach).observe(document.body,{childList:true,subtree:true});
            const root=document.documentElement;
            function palette(){
              const color=getComputedStyle(root).getPropertyValue('--color-background').trim();
              if(/^#[0-9a-f]{6}$/i.test(color))send('palette/'+color.slice(1));
            }
            palette();new MutationObserver(palette).observe(root,{attributes:true,attributeFilter:['data-skin']});
          });
        }
        """;
    private void DesktopSetting(string command)
    {
        if(command.StartsWith("palette/",StringComparison.Ordinal)){
            if(command.Length==14 && int.TryParse(command.AsSpan(8),System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture,out var color) && pageRgb!=color){
                pageRgb=color;ApplyCaptionMaterial();
            }
            return;
        }
        string? error=null;
        try{
            void OpenFolder(string path){
                FileSystemTrust.RejectLinksInExistingPath(path);Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
            }
            switch(command){
                case "read":break;
                case "check-update":
                    if(checkUpdate!=null)_=checkUpdate();
                    else SetUpdateStatus("note",detail:"体验版不检查更新，正式版请到 GitHub Releases 下载。");
                    break;
                case "update-read":PublishUpdateState();return;
                case "update-install":installUpdate?.Invoke();PublishUpdateState();return;
                case "key-list":case "import-keys":_=PublishRecordingKeys(command=="import-keys");return;
                case "manage-keys":OpenWebsiteKeys();return;
                case "legacy" when legacyWarning==null:ShowLegacyReview();break;
                case "backup" when legacyWarning==null:OpenFolder(LegacyFolder);break;
                case "drafts":OpenFolder(DraftFolder);break;
                case "pending":OpenFolder(WidgetDraftsFolder);break;
                default:
                    var parts=command.Split('/');
                    if(parts.Length!=2)break;
                    if(parts[0]=="shortcut" && parts[1] is ("R" or "M" or "F9")){
                        if(!SetRecordKey(Enum.Parse<Key>(parts[1])))error=KeyRefused(parts[1],recordKey);
                        ShowShortcutProblems();
                    }else if(parts[0]=="capture" && parts[1] is ("Space" or "J" or "K")){
                        if(!ChangeCaptureKey(Enum.Parse<Key>(parts[1])))error=KeyRefused(parts[1],captureKey);
                        ShowShortcutProblems();
                    }else if(parts[0]=="zoom" && int.TryParse(parts[1],out var zoom) && ZoomLevels.Contains(zoom)){
                        userZoom=zoom;browser.ZoomFactor=zoom/100d;SavePlacement();
                    }else if(parts[0] is "startup" or "alerts" or "resident" or "widgetStartup" or "keepWidget"){
                        if(SystemSetting("haoduoyu:system:"+parts[0]+":"+parts[1]) is {Length:>0} reason)error="没有改成："+reason;
                    }
                    break;
            }
        }catch(Exception){error="操作未完成，请检查本机设置。";}
        PostDesktopOptions(error);
    }
    private string systemNotice="";
    private static string KeyRefused(string wanted,Key kept)=>
        $"{Shortcut(Enum.Parse<Key>(wanted))} 已被占用，没有改，仍是 {Shortcut(kept)}。请换一个。";
    // 占用解除后，托盘上的提示也要跟着去掉。
    private void ShowShortcutProblems()
    {
        var problems=ShortcutProblems();
        if(problems.Length>0 || systemNotice.Contains("快捷键"))SetWebsiteSyncStatus(problems);
    }
    /// <summary>把桌面端的选择、快捷键占用和其他要主人知道的情况写进网站设置页。</summary>
    private void PostDesktopOptions(string? error=null)
    {
        if(surfaceClosed)return;
        var problems=ShortcutProblems();
        var status=string.Join("\n",new[]{error,problems,systemNotice==problems?null:systemNotice}.Where(line=>!string.IsNullOrEmpty(line)));
        PostToWebsite(()=>JsonSerializer.Serialize(new {kind="desktop-options",recordKey=recordKey.ToString(),captureKey=captureKey.ToString(),zoom=userZoom,status,
            updateFallback=checkUpdate!=null && tray?.Visible!=true,startup=AutoStarts(),alerts=preferences.Alerts,resident=preferences.Resident,widgetStartup=preferences.WidgetStartup,
            keepWidget=preferences.KeepWidget,info=error??legacyWarning??("安装包 "+WorkbenchCaption.VersionLabel)}));
    }
    /// <summary>在主窗口里打开网站设置的「API 钥匙」，不开外面的浏览器，也不重新载入页面。</summary>
    private async void OpenWebsiteKeys()
    {
        if(!websiteReady || loginPage)return;
        CloseRecordings();
        try{
            await Core.ExecuteScriptAsync("""
                (()=>{
                  const tab=()=>document.querySelector('[data-action=settings-tab][data-tab=ai]');
                  const show=()=>{tab().click();setTimeout(()=>document.querySelector('#ai-key-settings')?.scrollIntoView({block:'start'}),500);};
                  if(tab()){show();return;}
                  document.querySelector('[data-nav=settings]')?.click();
                  let tries=0;
                  const timer=setInterval(()=>{if(tab()){clearInterval(timer);show();}else if(++tries>50)clearInterval(timer);},100);
                })()
                """);
        }catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException){}
    }
    private readonly SemaphoreSlim keyRequests=new(1);
    private async Task PublishRecordingKeys(bool import)
    {
        if(widgetRecorder==null)return;
        await keyRequests.WaitAsync();
        try{
            var keys=widgetRecorder.Keys;
            bool local=false;
            string rows="暂未连上网站，联网后自动同步",notice="";
            try{
                local=keys.List().Keys.Count>0;
                if(local)notice="这台电脑有旧录音钥匙待搬迁。";
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(libraryLifetime.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(import?30:8));
                var list=import?await keys.Import(deadline.Token):await keys.Fetch(deadline.Token);
                rows=list.Rows.Length>0?string.Join("\n",list.Rows):list.Default?"当前使用网站默认钥匙":"网站还没有添加钥匙";
                if(import){local=keys.List().Keys.Count>0;notice="已搬到网站，本机对应副本已删除。";}
            }catch(Exception e){
                if(e is Recorder.RecordingIssue {Message:Recorder.RecordingWebsite.LoginRequired})rows="请先在主窗口登录网站";
                if(import)notice=e is Recorder.RecordingIssue && e.Message.Contains("变动")?e.Message:"搬迁未完成，本机钥匙已保留，请稍后重试。";
            }
            if(!surfaceClosed && IsWebsite(Core.Source))
                Core.PostWebMessageAsJson(JsonSerializer.Serialize(new {kind="record-keys",rows,notice,local}));
        }finally{keyRequests.Release();}
    }

}
#endif
