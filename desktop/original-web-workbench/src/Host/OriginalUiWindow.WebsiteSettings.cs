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
          function attach(){
            if(document.querySelector('[data-action=settings-tab]') && !document.getElementById('desktop-update-settings')){
              const anchor=document.querySelector('#page-content');
              if(anchor){
                const section=document.createElement('section');section.className='card panel';section.id='desktop-update-settings';
                const heading=document.createElement('h2');heading.textContent='桌面端更新';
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
                actions.append(check,retry,install);section.append(heading,line,actions);
                document.querySelector('#page-content').before(section);paintUpdate();send('update-read');
              }
            }
            for(const [id,title] of [['ai-settings','录音 API'],['widget-tags-settings','Windows 桌面']]){
              const tab=id==='ai-settings'?'ai':'todo';
              const selected=document.querySelector('[data-action=settings-tab][aria-pressed=true]')?.dataset.tab;
              const existing=document.getElementById('desktop-'+id);
              if(selected!==tab){existing?.remove();continue;}
              const anchor=document.querySelector('#page-content');
              if(!anchor || existing)continue;
              const section=document.createElement('section');
              section.className='card panel';section.id='desktop-'+id;
              const heading=document.createElement('h2');heading.textContent=title;section.append(heading);
              const actions=document.createElement('div');actions.className='head-actions';
              function button(label,command){
                const b=document.createElement('button');b.className='btn small';b.textContent=label;
                b.onclick=e=>{if(e.isTrusted)send(command)};actions.append(b);return b;
              }
              if(id==='ai-settings'){
                const rows=document.createElement('p');rows.id='desktop-record-keys';rows.style.whiteSpace='pre-line';
                rows.textContent='正在读取网站钥匙…';
                const notice=document.createElement('p');notice.id='desktop-migration-notice';notice.className='hint';
                section.append(rows,notice);
                button('去网站管理','manage-keys');
                const migrate=button('一键搬到网站','import-keys');migrate.id='desktop-import-keys';migrate.style.display='none';
                migrate.onclick=e=>{if(e.isTrusted){migrate.disabled=true;notice.textContent='正在搬迁…';send('import-keys')}};
                send('key-list');
                section.append(actions);
              }else{
                for(const [key,title] of Object.entries({startup:'登录 Windows 时启动主窗口',alerts:'北京时间 09:00 后提醒今日工作和待办',resident:'关闭主窗口时保留托盘',widgetStartup:'登录 Windows 时只显示挂件',keepWidget:'关闭主窗口时保留挂件'})){
                  const line=document.createElement('div'),label=document.createElement('label'),box=document.createElement('input');
                  box.type='checkbox';box.dataset.desktopChoice=key;box.onchange=e=>{if(e.isTrusted)send(key+'/'+box.checked)};
                  label.className='check-option';label.append(box,' '+title);line.append(label);section.append(line);
                }
                const label=document.createElement('label'),select=document.createElement('select');
                select.id='desktop-record-key';select.className='input';label.className='form-field field-spaced';
                for(const key of ['R','M','F9'])select.add(new Option('Ctrl+Alt+'+key,key));
                select.onchange=e=>{if(e.isTrusted)send('shortcut/'+select.value)};
                label.append('录音快捷键 ',select);section.append(label);
                if(typeof window.haoduoyuDesktop?.recordingIndex!=='function')
                  button('Windows 录音设置与用量','recording').onclick=e=>{if(e.isTrusted)chrome.webview.postMessage('recording-settings')};
                button('查看本机旧记录','legacy');button('打开本机备份','backup');button('打开关窗草稿','drafts');
                button('查看未同步原文','pending');
                const info=document.createElement('p');info.id='desktop-settings-info';info.className='hint';section.append(actions,info);
              }
              anchor.before(section);send('read');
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
            const key=document.querySelector('#desktop-record-key');if(key)key.value=data.recordKey;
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
                case "manage-keys":OpenExternal("https://haoduoyu.xyz/?page=settings&tab=ai#ai-key-settings");return;
                case "legacy" when legacyWarning==null:ShowLegacyReview();break;
                case "backup" when legacyWarning==null:OpenFolder(LegacyFolder);break;
                case "drafts":OpenFolder(DraftFolder);break;
                case "pending":OpenFolder(WidgetDraftsFolder);break;
                default:
                    var parts=command.Split('/');
                    if(parts.Length!=2)break;
                    if(parts[0]=="shortcut" && parts[1] is ("R" or "M" or "F9")){
                        if(!SetRecordKey(Enum.Parse<Key>(parts[1])))error="快捷键已被占用，请换一个。";
                    }else if(parts[0] is "startup" or "alerts" or "resident" or "widgetStartup" or "keepWidget"){
                        SystemSetting("haoduoyu:system:"+parts[0]+":"+parts[1]);
                    }
                    break;
            }
        }catch(Exception){error="操作未完成，请检查本机设置。";}
        Core.PostWebMessageAsJson(JsonSerializer.Serialize(new {kind="desktop-options",recordKey=recordKey.ToString(),
            updateFallback=checkUpdate!=null && tray?.Visible!=true,startup=AutoStarts(),alerts=preferences.Alerts,resident=preferences.Resident,widgetStartup=preferences.WidgetStartup,
            keepWidget=preferences.KeepWidget,info=error??legacyWarning??("安装包 "+WorkbenchCaption.VersionLabel)}));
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
