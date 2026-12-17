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

    // Only the id leaves the page. A DOM marker can veto a mismatch but cannot authorize a login.
    private async Task<(string? User,bool Offline,bool Rejected)> RecordingUser()
    {
        var response=await Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",JsonSerializer.Serialize(new {
            expression="""
                (async()=>{
                  const marker=()=>document.querySelector('.shell[data-user]')?.dataset.user;
                  const user=marker();
                  if(location.origin!=='https://haoduoyu.xyz'||!user)return null;
                  let r;
                  try{r=await fetch('/api/v1/auth/me',{cache:'no-store',redirect:'error',signal:AbortSignal.timeout(8000)})}
                  catch{
                    return navigator.serviceWorker.controller && user===marker() ? [user,true] : null;
                  }
                  if(r.status===401)return [null,false,true];
                  if(!r.ok)return null;
                  const me=(await r.json()).data;
                  if(me?.id!==user || marker()!==user || (user==='public-business' && !me.publicBusiness))return null;
                  return [user,false];
                })()
                """,awaitPromise=true,returnByValue=true}));
        using var doc=JsonDocument.Parse(response);
        if(!doc.RootElement.GetProperty("result").TryGetProperty("value",out var value) || value.ValueKind!=JsonValueKind.Array)return default;
        if(value.GetArrayLength()==3)return (null,false,true);
        string? user=value[0].GetString();
        return user=="public-business" || Guid.TryParseExact(user,"D",out _) ? (user,value[1].GetBoolean(),false) : default;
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

    private void UseRecordingSession(string user,string scope,bool offline)
    {
        // Public mode has no personal id. Its shared workspace must never match a signed-in owner.
        string key=user=="public-business" ? "public:"+scope : "user:"+user;
        string owner=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("desktop-recordings-v1:"+key)));
        var identity=new RecordingIdentity(owner,scope);
        FileSystemTrust.RejectLinksInExistingPath(RecordingSessionFile);
        if(offline){
            if(!File.Exists(RecordingSessionFile) || File.ReadAllText(RecordingSessionFile)!=owner+scope){
                PauseNativeQueues();
                return;
            }
        }else{
            FileSystemTrust.RejectLinksInExistingPath(RecordingSessionFile+".tmp");
            Disk.Write(RecordingSessionFile,owner+scope);
        }
        if(recordingIdentity==identity)return;
        if(recordingIdentity!=RecordingIdentity.Locked)CloseRecordings();
        recordingIdentity=identity;
        if(widgetRecorder!=null){
            widgetRecorder.Unlock(identity);
            recordingLibrary=new(widgetRecorder.Store,identity);
            OpenRecordingActions();
        }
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
                        if(!reader.Owns(doc.RootElement.TryGetProperty("owner",out var owner)?owner.GetString():null,
                            doc.RootElement.TryGetProperty("scope",out var value)?value.GetString():null))skipped++;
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
