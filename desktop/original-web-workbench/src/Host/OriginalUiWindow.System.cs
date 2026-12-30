#if DESKTOP_PRODUCTION
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Win32;
using Windows.UI.Notifications;
using Forms = System.Windows.Forms;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    internal static string Protocol => App.ProductionWorkspaceName.ToLowerInvariant();
    /// <summary>Reserved toast action: install the verified update. Not a work or to-do reminder.</summary>
    internal static readonly Guid UpdateInstallToken = new("b7e1a3c0-3970-4a10-9c3e-6d0e5f1a3970");
    private sealed record Preferences(bool Resident=false, bool Alerts=false,bool WidgetStartup=false,bool KeepWidget=false);
    private sealed record Notice(TrayRow Row, DateTimeOffset Next, Guid Open, Guid Complete, Guid Later);
    private static readonly JsonSerializerOptions SystemJson = new(JsonSerializerDefaults.Web);
    private readonly DispatcherTimer systemTimer = new() { Interval=TimeSpan.FromMinutes(1) };
    private Forms.NotifyIcon? tray;
    private Forms.ContextMenuStrip? trayMenu;
    private Preferences preferences = new();
    private Dictionary<string,Notice> notices = new();
    private bool systemBusy, exiting, closeWhenWidgetCloses;
    private string SystemData => Path.Combine(Path.GetDirectoryName(profileDirectory)!,"System");
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private T LoadSystem<T>(string file,T fallback) {
        var path = Path.Combine(SystemData,file);
        return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path),SystemJson) ?? fallback : fallback;
    }
    private void SaveSystem<T>(string file,T value) {
        Directory.CreateDirectory(SystemData);
        var path = Path.Combine(SystemData,file);
        var temp = path+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(value,SystemJson));
        File.Move(temp,path,true);
    }
    /// <summary>Show the workbench on request (tray, start menu, widget). Its first show after a
    /// widget-only launch restores the remembered position; closing the widget no longer exits.</summary>
    internal void ShowWorkspace() {
        closeWhenWidgetCloses=false;
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        readingKept=closeWhenRoomCloses=false;
#endif
        // Asked for while still loading unseen: end that load here, so the widget's readiness never hides it again.
        // The remembered place is applied first, so the first show is already in the right spot.
        EndOffscreen(ApplyDeferredPlacement()); workbenchUnseen=false;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (ready.Task.IsCompletedSuccessfully) MaybeShowWidgetTip();
    }
    private static string WidgetLoginCommand() =>
        $"\"{Environment.ProcessPath ?? throw new InvalidOperationException("无法确定程序位置。")}\" --widget";
    /// <summary>The widget's sign-in entry names this program's versioned install folder, which every
    /// update replaces. While the setting is on, point the entry at the running program.</summary>
    internal void RepairWidgetLogin() {
        try {
            if (!LoadSystem("preferences.json",new Preferences()).WidgetStartup) return;
            using var key=Registry.CurrentUser.CreateSubKey(RunKey);
            var name=App.ProductionWorkspaceName+".Widget";
            var command=WidgetLoginCommand();
            if (!string.Equals(key.GetValue(name) as string,command,StringComparison.Ordinal)) key.SetValue(name,command);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or JsonException or InvalidOperationException) { }
    }
    private bool AutoStarts() {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(App.ProductionWorkspaceName) is string value && !string.IsNullOrWhiteSpace(value);
    }
    /// <summary>改一项启动、关闭或提醒的选择。没改成时返回原因。</summary>
    private string SystemSetting(string message) {
        string error="";
        try {
            var parts=message.Split(':');
            if (parts.Length==4 && bool.TryParse(parts[3],out var enabled)) {
                if (parts[2] is "startup" or "widgetStartup") {
                    using var key=Registry.CurrentUser.CreateSubKey(RunKey);
                    var widget=parts[2]=="widgetStartup";
                    var name=App.ProductionWorkspaceName+(widget?".Widget":"");
                    if (enabled && widget) {
                        // Only the widget appears at sign-in; the workbench loads in the background.
                        key.SetValue(name,WidgetLoginCommand());
                    }
                    else if (enabled) {
                        var explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
                        var link=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),App.ProductTitle,App.ProductTitle+".lnk");
                        key.SetValue(name,$"\"{explorer}\" \"{link}\"");
                    }
                    else key.DeleteValue(name,false);
                    if(widget){var next=preferences with {WidgetStartup=enabled};SaveSystem("preferences.json",next);preferences=next;}
                } else if (parts[2] is "resident" or "alerts" or "keepWidget") {
                    var next=parts[2]=="resident"?preferences with {Resident=enabled}:parts[2]=="keepWidget"?preferences with {KeepWidget=enabled}:preferences with {Alerts=enabled};
                    SaveSystem("preferences.json",next);preferences=next;
#if DESKTOP_NATIVE_STICKY_CANDIDATE
                    UpdateTrayPresence();
#else
                    if(tray is not null)tray.Visible=preferences.Resident;
#endif
                }
            }
            Core.PostWebMessageAsJson(JsonSerializer.Serialize(new {kind="system-settings",resident=preferences.Resident,
                widgetStartup=preferences.WidgetStartup,keepWidget=preferences.KeepWidget,startup=AutoStarts(),alerts=preferences.Alerts,error}));
        } catch (Exception ex) {
            Core.PostWebMessageAsJson(JsonSerializer.Serialize(new {kind="system-settings",resident=preferences.Resident,
                widgetStartup=preferences.WidgetStartup,keepWidget=preferences.KeepWidget,startup=false,alerts=preferences.Alerts,error=ex.Message}));
            return ex.Message;
        }
        return error;
    }
    private void InstallSystemTray() {
        try {
            preferences=LoadSystem("preferences.json",preferences);
            notices=LoadSystem("notices.json",notices);
            // 托盘取程序图标里的小尺寸那张（一笔鱼），不把 32 像素的大图硬缩，免得发糊。
            var icon=System.Drawing.Icon.ExtractIcon(Environment.ProcessPath!,0,Forms.SystemInformation.SmallIconSize.Width)
                ?? System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application;
            tray=new Forms.NotifyIcon {Icon=icon, Text=App.ProductTitle, Visible=preferences.Resident};
            tray.MouseUp+=async (_,args)=>{
                if(args.Button==Forms.MouseButtons.Left){ShowWorkspace();return;}
                if(args.Button!=Forms.MouseButtons.Right)return;
                try{
                    var data=(await EvaluateSystem("snapshot",null)).Deserialize<TraySnapshot>(SystemJson);
                    if(data is null)throw new InvalidOperationException();
                    trayMenu?.Dispose();
                    trayMenu=TrayMenu.Build(data,row=>_ = RunTrayAction("toggle",row),ShowWorkspace,()=>{exiting=true;Close();});
#if DESKTOP_NATIVE_STICKY_CANDIDATE
                    trayMenu.Items.Insert(0,new Forms.ToolStripMenuItem(WidgetOpen ? "关闭桌面挂件" : "打开桌面挂件", null, async (_,_)=>await ToggleWidgetAsync()));
                    trayMenu.Items.Insert(1,new Forms.ToolStripMenuItem(roomWindow is null ? "打开书房" : "回到书房", null, async (_,_)=>await OpenRoomAsync()));
                    trayMenu.Items.Insert(2,new Forms.ToolStripMenuItem(readingWindow is {IsVisible:true} ? "收起阅读小窗" : "打开阅读小窗", null, async (_,_)=>await ToggleReadingAsync(false)));
#endif
                    AddUpdateMenuItem(trayMenu);
                    trayMenu.Show(Forms.Cursor.Position);
                }catch{
                    trayMenu?.Dispose(); trayMenu=new Forms.ContextMenuStrip();
                    trayMenu.Items.Add("打开工作台", null, (_,_)=>ShowWorkspace());
#if DESKTOP_NATIVE_STICKY_CANDIDATE
                    if(roomWindow is not null)trayMenu.Items.Add("回到书房", null, async (_,_)=>await OpenRoomAsync());
                    if(readingWindow is not null)trayMenu.Items.Add(readingWindow.IsVisible ? "收起阅读小窗" : "打开阅读小窗", null, async (_,_)=>await ToggleReadingAsync(false));
#endif
                    trayMenu.Items.Add("退出", null, (_,_)=>{exiting=true;Close();});
                    AddUpdateMenuItem(trayMenu);
                    trayMenu.Show(Forms.Cursor.Position);
                }
            };
            systemTimer.Tick+=async (_,_)=>await ProcessSystemAsync();
            systemTimer.Start();
            Closed+=(_,_)=>{systemTimer.Stop();trayMenu?.Dispose();tray.Dispose();icon.Dispose();};
            if(ShortcutProblems() is {Length:>0} taken)SetWebsiteSyncStatus(taken);
        }catch(Exception e){ SetWebsiteSyncStatus("系统托盘不可用："+e.Message); }
    }
    private DateTimeOffset workRemindersChecked;
    private string? workRemindersDay;
    private TrayRow[] websiteWorkReminders=[];
    private async Task<TrayRow[]> ReadWebsiteWorkReminders(string day) {
        if (workRemindersDay==day && DateTimeOffset.UtcNow-workRemindersChecked<TimeSpan.FromMinutes(15))return websiteWorkReminders;
        if (workRemindersDay!=day)websiteWorkReminders=[];
        var generation=websiteGeneration;
        try {
            var expression="location.origin==='https://haoduoyu.xyz' && fetch('/api/v1/work-reminders?date='+"+
                JsonSerializer.Serialize(day)+",{redirect:'error',signal:AbortSignal.timeout(5000)}).then(r=>r.ok?r.json():null).then(r=>r?.data?.items)";
            var response=await Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                JsonSerializer.Serialize(new {expression,awaitPromise=true,returnByValue=true}));
            using var doc=JsonDocument.Parse(response);
            if(generation==websiteGeneration && doc.RootElement.GetProperty("result").TryGetProperty("value",out var items) &&
               items.ValueKind==JsonValueKind.Array) {
                websiteWorkReminders=items.EnumerateArray()
                    .Where(item=>!item.TryGetProperty("source_key",out var source) || source.GetString()!="tencent.daily-summary")
                    .Select(item=>new TrayRow(item.GetProperty("id").ToString(),item.GetProperty("summary").ToString(),
                        item.GetProperty("version").GetInt32(),false,"work",day)).ToArray();
                workRemindersDay=day;
                workRemindersChecked=DateTimeOffset.UtcNow;
            }
        } catch(Exception) { /* The tray still shows the available to-do list when reminders cannot be read. */ }
        return websiteWorkReminders;
    }
    private async Task<JsonElement> EvaluateSystem(string action,TrayRow? row) {
        if (LiveWebsite)
        {
            if (action is "snapshot" or "alerts") {
                var date = DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd");
                var day = await WebsiteCallAsync("readTodos", date);
                var rows = day.GetProperty("items").EnumerateArray().Select(item => new TrayRow(item.GetProperty("id").ToString(),
                    item.GetProperty("text").ToString(),item.GetProperty("version").GetInt32(),item.GetProperty("completed").GetBoolean(),"todo",date)).ToArray();
                var reminders=action=="alerts" ? await ReadWebsiteWorkReminders(date) : Array.Empty<TrayRow>();
                return JsonSerializer.SerializeToElement(new TraySnapshot(date,rows.Length,rows,
                    reminders.Concat(rows.Where(item=>!item.Completed)).ToArray()),SystemJson);
            }
            if (row is not null && action is ("toggle" or "complete")) {
                await WebsiteCallAsync("setCompleted",new {id=row.Id,version=row.Version,completed=action=="complete" || !row.Completed});
                return JsonSerializer.SerializeToElement(true);
            }
            if (row is not null && action=="open") {
                await WebsiteCallAsync("openTodo", new {id=row.Id});
                return JsonSerializer.SerializeToElement(true);
            }
            if (action=="work" && websiteReady && IsWebsite(Core.Source))
                return JsonSerializer.SerializeToElement(await Core.ExecuteScriptAsync(
                    "(()=>{const link=document.querySelector('[data-nav=ai-reports]');link?.click();return !!link})()")=="true");
            return JsonSerializer.SerializeToElement(false);
        }
        if(failed || flushingClose || !ready.Task.IsCompletedSuccessfully || !RequestPolicy.IsDocumentNavigation(Core.Source))
            throw new InvalidOperationException("工作台尚未就绪");
        var expression="globalThis.haoduoyuSystem("+JsonSerializer.Serialize(action)+","+JsonSerializer.Serialize(row,SystemJson)+")";
        var response=await Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",JsonSerializer.Serialize(new {expression,awaitPromise=true,returnByValue=true}));
        using var json=JsonDocument.Parse(response);
        return json.RootElement.GetProperty("result").GetProperty("value").Clone();
    }
    private async Task<bool> RunTrayAction(string action,TrayRow row) {
        try {
            if ((await EvaluateSystem(action,row)).ValueKind==JsonValueKind.True)return true;
        }catch(Exception){ }
        ShowWorkspace(); SetWebsiteSyncStatus("记录已变化或尚未就绪，请在工作台核对。"); return false;
    }
    internal void WakeSystem() {
        if(TakeUpdateInstall()){installUpdate?.Invoke();return;}
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        OpenRecordingActions();
#endif
        _ = ProcessSystemAsync();
    }
    private bool TakeUpdateInstall(){
        try{
            var path=Path.Combine(App.ActivationDirectory,UpdateInstallToken.ToString("N")+".action");
            if(!File.Exists(path))return false;
            File.Delete(path);
            return true;
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }
    private const string AlertsUnavailable="系统提醒暂不可用：";
    private async Task ProcessSystemAsync() {
        if(systemBusy||!ready.Task.IsCompletedSuccessfully||failed||flushingClose)return;
        systemBusy=true;
        try {
            var dir=App.ActivationDirectory;
            if(!LiveWebsite && Directory.Exists(dir) && await Core.ExecuteScriptAsync("typeof globalThis.haoduoyuSystem==='function'")!="true")return;
            if(Directory.Exists(dir))foreach(var path in Directory.EnumerateFiles(dir,"*.action").Take(64)){
                if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out var token)||token==Guid.Empty)continue;
                if(token==UpdateInstallToken){
                    try{File.Delete(path);}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
                    installUpdate?.Invoke();continue;
                }
                #if DESKTOP_NATIVE_STICKY_CANDIDATE
                if(recordingLibrary!=null && File.Exists(Path.Combine(recordingLibrary.DirectoryFor(token.ToString("N")),"job.json"))){
                    OpenRecordingActions();continue;
                }
#endif
                var entry=notices.FirstOrDefault(p=>p.Value.Open==token||p.Value.Complete==token||p.Value.Later==token);
                if(entry.Key is not null){
                    var n=entry.Value;
                    if(n.Row.Date==DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd")){
                        if(token==n.Later)notices[entry.Key]=n with {Next=DateTimeOffset.UtcNow.AddMinutes(15),Later=Guid.Empty};
                        else if(token==n.Open){ShowWorkspace();await EvaluateSystem(n.Row.Kind=="work"?"work":"open",n.Row);}
                        else if(n.Row.Kind=="todo" && (await EvaluateSystem("complete",n.Row)).ValueKind!=JsonValueKind.True){ShowWorkspace();SetWebsiteSyncStatus("待办已变化，请在工作台核对。");}
                        SaveSystem("notices.json",notices);
                    }
                }
                File.Delete(path);
            }
            if(!preferences.Alerts||DateTime.UtcNow.AddHours(8).Hour<9)return;
            var data=(await EvaluateSystem("alerts",null)).Deserialize<TraySnapshot>(SystemJson);
            if(data is null)throw new InvalidOperationException();
            if(WebsiteSyncStatus.StartsWith(AlertsUnavailable,StringComparison.Ordinal))SetWebsiteSyncStatus("");
            foreach(var old in notices.Where(p=>p.Value.Row.Date!=data.Day).Select(p=>p.Key).ToArray())notices.Remove(old);
            foreach(var row in data.Alerts){
                var key=row.Date+"|"+row.Kind+"|"+row.Id;
                if(notices.TryGetValue(key,out var prev)&&prev.Next>DateTimeOffset.UtcNow)continue;
                var item=new Notice(row,DateTimeOffset.MaxValue,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
                notices[key]=item;SaveSystem("notices.json",notices);
                try { ShowNotification(item); }
                catch {notices.Remove(key);SaveSystem("notices.json",notices);throw;}
                break; // Space notifications across timer ticks.
            }
        }catch(Exception e){SetWebsiteSyncStatus(AlertsUnavailable+e.Message);}
        finally{systemBusy=false;}
    }
    private static void ShowNotification(Notice notice){
        var xml=NotificationContent.Create(Protocol,notice.Row,notice.Open,notice.Complete,notice.Later);
        var doc=new Windows.Data.Xml.Dom.XmlDocument();doc.LoadXml(xml.ToString());
        var toast=new ToastNotification(doc){ExpirationTime=DateTimeOffset.UtcNow.AddHours(24)};
        ToastNotificationManager.CreateToastNotifier(App.ProductionWorkspaceName).Show(toast);
    }
}
#endif
