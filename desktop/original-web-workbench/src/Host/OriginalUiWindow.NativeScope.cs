#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.IO;
using System.Text.Json;
using Haoduoyu.NativeSticky;
using Haoduoyu.OriginalUi.Policy;
using Haoduoyu.OriginalUi.Recorder;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    // Only original draft paths inherit the first scope. Untagged audio stays quarantined.
    private string? nativeScope, originalScope;
    private bool scopeLoaded;
    private string ProfileRoot=>Path.GetDirectoryName(profileDirectory)!;
    private string ScopeFile=>Path.Combine(ProfileRoot,"native-queue-scope.txt");
    private string OriginFile=>Path.Combine(ProfileRoot,"native-queue-origin.txt");
    private string WorkspaceFolders=>Path.Combine(ProfileRoot,"工作区");
    private string WidgetRoot=>nativeScope==null || nativeScope==originalScope ? ProfileRoot : Path.Combine(WorkspaceFolders,nativeScope);
    private bool Owns(string? scope)=>(scope??originalScope)==nativeScope;

    private RecordingIdentity recordingIdentity=RecordingIdentity.Locked;
    private string RecordingSessionFile=>Path.Combine(ProfileRoot,"recording-session.txt");

    private sealed record RecordingSession(string? Owner,string CookieHash,bool Offline=false,bool Rejected=false);
    private sealed record OfflinePermit(string Owner,string CookieHash,long Verified);

    // The alias and workspace can both stay identical across logins. A cached shell may
    // only resume the same verified session, never grant a new identity from DOM data.
    private async Task<RecordingSession> RecordingUser()
    {
        if(SiteLogin.Cookies is not {} cookies || await cookies() is not {} cookie)return new(null,"");
        string fingerprint=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("desktop-offline-v2:"+cookie)));
        string? owner;
        bool offline=false;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var check=RecordingWebsite.Request(System.Net.Http.HttpMethod.Get,"auth/me");
        check.Headers.TryAddWithoutValidation("Cookie",cookie);
        try{
            // This HttpClient never follows redirects or uses a cookie jar. Only the native
            // WebView profile supplies the credential. The page cannot assert an online owner.
            using var response=await RecorderOAuth.UploadHttp.SendAsync(check,deadline.Token);
            if((int)response.StatusCode is 401 or 403)return new(null,"",Rejected:true);
            if(!response.IsSuccessStatusCode)return new(null,"");
            using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(deadline.Token));
            var data=doc.RootElement.GetProperty("data");
            if(!data.TryGetProperty("login",out var login) || login.ValueKind!=JsonValueKind.True ||
                !data.TryGetProperty("recordingScope",out var scope))return new(null,"");
            owner=scope.GetString();
        }catch(Exception ex) when(ex is System.Net.Http.HttpRequestException or OperationCanceledException){
            offline=true;
            var saved=await Core.ExecuteScriptAsync("""
                (()=>{
                  if(!navigator.serviceWorker.controller || document.querySelector('#app[aria-hidden=true]'))return null;
                  const me=JSON.parse(localStorage.getItem('haoduoyu.session.v1')||'null')?.me;
                  return me?.login===true?me.recordingScope:null;
                })()
                """);
            owner=JsonSerializer.Deserialize<string>(saved);
        }
        if(!IsShellVersion(owner) || cookie!=await cookies())return new(null,"");
        return new(owner,fingerprint,offline);
    }

    private void ForgetRecordingSession()
    {
        try{
            FileSystemTrust.RejectLinksInExistingPath(RecordingSessionFile);
            File.Delete(RecordingSessionFile);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException){
            caption.QueueNotice=" · 本机账号记录未能清除";
        }
    }

    private bool UseRecordingSession(RecordingSession session,string workspace)
    {
        if(session.Owner is not {} owner || session.CookieHash.Length==0)return false;
        FileSystemTrust.RejectLinksInExistingPath(RecordingSessionFile);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if(session.Offline){
            if(!File.Exists(RecordingSessionFile) || nativeScope!=owner)return false;
            var permit=JsonSerializer.Deserialize<OfflinePermit>(File.ReadAllText(RecordingSessionFile));
            if(permit==null || permit.Owner!=owner || permit.CookieHash!=session.CookieHash ||
                permit.Verified>now+60 || now-permit.Verified>=7*86400)return false;
        }else{
            FileSystemTrust.RejectLinksInExistingPath(RecordingSessionFile+".tmp");
            Disk.Write(RecordingSessionFile,JsonSerializer.Serialize(new OfflinePermit(owner,session.CookieHash,now)));
        }
        var identity=new RecordingIdentity(owner,workspace);
        if(recordingIdentity==identity)return true;
        if(recordingIdentity!=RecordingIdentity.Locked){_=StopHistoryDownloads();CloseRecordings();}
        recordingIdentity=identity;
        if(widgetRecorder!=null){
            widgetRecorder.Unlock(identity);
            recordingLibrary=new(widgetRecorder.Store,identity);
            OpenRecordingActions();
        }
        return true;
    }

    private void ReadNativeScope()
    {
        static string? Read(string path){
            FileSystemTrust.RejectLinksInExistingPath(path);
            FileSystemTrust.RejectLinksInExistingPath(path+".tmp");
            if(!File.Exists(path))return null;
            string value=File.ReadAllText(path);
            return IsShellVersion(value)?value:throw new InvalidDataException("工作区编号无效");
        }
        nativeScope=Read(ScopeFile);
        originalScope=Read(OriginFile)??nativeScope;
        FileSystemTrust.RejectLinksInExistingPath(WidgetRoot);
        scopeLoaded=true;
    }

    private bool UseNativeScope(string scope)
    {
        if(!scopeLoaded)ReadNativeScope();
        if(nativeScope!=scope){
            if(nativeScope!=null && stickyWindow?.Content is GlassTodoView view){
                // Reopen with fresh rows and the new editor paths. Never force an unknown write closed.
                view.Model.SaveTodoDraft();
                if(!view.Model.TryClose() || view.UnsavedQuickNote || view.UnsavedRemark){
                    view.RequireLogin(true);
                    return false;
                }
                bool exitOnClose=closeWhenWidgetCloses;
                closeWhenWidgetCloses=false;
                bool reopen=stickyWindow.IsVisible;
                stickyWindow.Close();
                closeWhenWidgetCloses=exitOnClose;
                if(stickyWindow!=null)return false;
                openWidgetWhenReady|=reopen;
            }
            originalScope??=scope;
            if(scope!=originalScope){
                if(!File.Exists(OriginFile)){
                    FileSystemTrust.RejectLinksInExistingPath(OriginFile+".tmp");
                    Disk.Write(OriginFile,originalScope);
                }
                var path=Path.Combine(WorkspaceFolders,scope);
                FileSystemTrust.RejectLinksInExistingPath(path);
                Directory.CreateDirectory(path);
            }
            FileSystemTrust.RejectLinksInExistingPath(ScopeFile+".tmp");
            Disk.Write(ScopeFile,scope);
            nativeScope=scope;
            widgetFailures.Clear();
            caption.QueueNotice="";
        }
        return true;
    }

    private async Task ShowSkippedItems(string scope,int generation)
    {
        var store=widgetRecorder?.Store;
        var active=WidgetRoot;
        var reader=recordingIdentity;
        int count=pendingFocus.Count(item=>!Owns(item.Scope));
        try{
            count+=await Task.Run(()=>{
                int skipped=0;
                FileSystemTrust.RejectLinksInExistingPath(WorkspaceFolders);
                var roots=Directory.Exists(WorkspaceFolders)?Directory.GetDirectories(WorkspaceFolders):Array.Empty<string>();
                foreach(var root in roots.Append(ProfileRoot)){
                    if(root==active)continue;
                    var folder=Path.Combine(root,"挂件待确认");
                    FileSystemTrust.RejectLinksInExistingPath(folder);
                    if(Directory.Exists(folder))skipped+=Directory.GetFiles(folder,"*.json").Length;
                    foreach(var name in new[]{"widget-note-draft.txt","widget-todo-draft.txt","断网草稿.json"}){
                        var file=Path.Combine(root,name);
                        FileSystemTrust.RejectLinksInExistingPath(file);
                        if(!File.Exists(file))continue;
                        var text=File.ReadAllText(file);
                        if(name=="断网草稿.json")text=JsonSerializer.Deserialize<OfflineDraft>(text)?.Text??"";
                        if(!string.IsNullOrWhiteSpace(text))skipped++;
                    }
                }
                if(store==null)return skipped;
                foreach(var dir in Directory.EnumerateDirectories(store)){
                    var file=Path.Combine(dir,"job.json");
                    if(!File.Exists(file))continue;
                    var job=RecordingJob.Read(file);
                    if(job!=null && !reader.Owns(job) && (job.Phase!="done" || RecordingReporter.Pending(job)))skipped++;
                }
                var deletions=Path.Combine(store,"library-deletes");
                if(Directory.Exists(deletions)){
                    foreach(var path in Directory.EnumerateFiles(deletions,"*.json")){
                        using var doc=JsonDocument.Parse(File.ReadAllText(path));
                        if(!reader.Owns(doc.RootElement.TryGetProperty("recordingScope",out var owner)?owner.GetString():null))skipped++;
                    }
                }
                return skipped;
            });
            if(generation==websiteGeneration && !surfaceClosed)caption.QueueNotice=count>0?$" · 有 {count} 条旧内容未补传":"";
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or JsonException){
            if(generation==websiteGeneration && !surfaceClosed)caption.QueueNotice=" · 旧内容仍在本机，暂时无法统计";
        }
    }
}
#endif
