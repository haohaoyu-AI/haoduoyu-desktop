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
          let updateState={version:null,current:''};
          function paintUpdate(){
            const line=document.querySelector('#desktop-update-line');if(!line)return;
            line.textContent=updateState.version?('当前 '+updateState.current+' · 有可用更新 '+updateState.version):('当前版本 '+updateState.current);
            const install=document.querySelector('#desktop-update-install');
            if(install)install.style.display=updateState.version?'':'none';
          }
          function attach(){
            if(document.querySelector('[data-action=settings-tab]') && !document.getElementById('desktop-update-settings')){
              const anchor=document.querySelector('#page-content');
              if(anchor){
                const section=document.createElement('section');section.className='card panel';section.id='desktop-update-settings';
                const heading=document.createElement('h2');heading.textContent='桌面端更新';
                const line=document.createElement('p');line.id='desktop-update-line';line.className='hint';
                const actions=document.createElement('div');actions.className='head-actions';
                const check=document.createElement('button');check.className='btn small';check.textContent='⟳ 检查更新';check.id='desktop-update';
                check.onclick=e=>{if(e.isTrusted)send('check-update')};
                const install=document.createElement('button');install.className='btn small primary';install.textContent='立即更新';install.id='desktop-update-install';
                install.style.display='none';install.onclick=e=>{if(e.isTrusted)send('update-install')};
                actions.append(check,install);section.append(heading,line,actions);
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
                // 录音用哪家整理：Gemini 用这台电脑的钥匙；OpenAI 交给网站，用服务器上那把钥匙。
                const label=document.createElement('label'),select=document.createElement('select');
                select.id='desktop-record-provider';select.className='input';label.className='form-field field-spaced';
                select.add(new Option('Gemini（这台电脑的钥匙）','gemini'));select.add(new Option('OpenAI（网站服务器上的钥匙）','openai'));
                select.onchange=e=>{if(e.isTrusted)send('provider/'+select.value)};
                label.append('录音整理用 ',select);section.append(label);
                const tip=document.createElement('p');tip.className='hint';tip.id='desktop-record-provider-tip';section.append(tip);
                button('管理这台电脑的 Gemini 钥匙','keys');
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
                button('查看本机旧记录','legacy');button('打开本机备份','backup');button('打开关窗草稿','drafts');
                button('查看未同步原文','pending');
                const info=document.createElement('p');info.id='desktop-settings-info';info.className='hint';section.append(actions,info);
              }
              anchor.before(section);send('read');
            }
          }
          chrome.webview.addEventListener('message',({data})=>{
            if(data?.kind==='desktop-update'){updateState={version:data.version||null,current:data.current||''};paintUpdate();return;}
            if(data.kind!=='desktop-options')return;
            document.querySelectorAll('[data-desktop-choice]').forEach(box=>box.checked=data[box.dataset.desktopChoice]);
            const key=document.querySelector('#desktop-record-key');if(key)key.value=data.recordKey;
            const provider=document.querySelector('#desktop-record-provider');if(provider && data.recordProvider)provider.value=data.recordProvider;
            const tip=document.querySelector('#desktop-record-provider-tip');
            if(tip)tip.textContent=data.recordProvider==='openai'?'选 OpenAI 时，整理要点用的模型在下面「录音整理」一行里选，也可以选 Gemini 模型。':'选 Gemini 时，用下面按钮管理的钥匙在这台电脑上直接整理。';
            const info=document.querySelector('#desktop-settings-info');if(info)info.textContent=data.info;
          });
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
                case "check-update":if(checkUpdate!=null)_=checkUpdate();break;
                case "update-read":PublishUpdateState();return;
                case "update-install":installUpdate?.Invoke();PublishUpdateState();return;
                case "keys":if(widgetRecorder!=null){new Recorder.RecordingKeysWindow(widgetRecorder.Keys){Owner=this}.ShowDialog();widgetRecorder.Resume();}break;
                case "legacy" when legacyWarning==null:ShowLegacyReview();break;
                case "backup" when legacyWarning==null:OpenFolder(LegacyFolder);break;
                case "drafts":OpenFolder(DraftFolder);break;
                case "pending":OpenFolder(WidgetDraftsFolder);break;
                default:
                    var parts=command.Split('/');
                    if(parts.Length!=2)break;
                    if(parts[0]=="shortcut" && parts[1] is ("R" or "M" or "F9")){
                        if(!SetRecordKey(Enum.Parse<Key>(parts[1])))error="快捷键已被占用，请换一个。";
                    }else if(parts[0]=="provider" && widgetRecorder!=null && parts[1] is "gemini" or "openai"){
                        widgetRecorder.SetProvider(parts[1]);
                    }else if(parts[0] is "startup" or "alerts" or "resident" or "widgetStartup" or "keepWidget"){
                        SystemSetting("haoduoyu:system:"+parts[0]+":"+parts[1]);
                    }
                    break;
            }
        }catch(Exception){error="操作未完成，请检查本机设置。";}
        Core.PostWebMessageAsJson(JsonSerializer.Serialize(new {kind="desktop-options",recordKey=recordKey.ToString(),
            updateFallback=checkUpdate!=null && tray?.Visible!=true,startup=AutoStarts(),alerts=preferences.Alerts,resident=preferences.Resident,widgetStartup=preferences.WidgetStartup,
            keepWidget=preferences.KeepWidget,recordProvider=widgetRecorder?.Provider,info=error??legacyWarning??("安装包 "+WorkbenchCaption.VersionLabel)}));
    }
}
#endif
