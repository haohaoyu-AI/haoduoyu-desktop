#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.IO;
using System.Text.Json;
using Haoduoyu.NativeSticky;
using Haoduoyu.OriginalUi.Policy;
using Haoduoyu.OriginalUi.Recorder;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    // Untagged jobs and the original draft paths keep their first owner, including after restart.
    private string? nativeScope, originalScope;
    private bool scopeLoaded;
    private string ProfileRoot=>Path.GetDirectoryName(profileDirectory)!;
    private string ScopeFile=>Path.Combine(ProfileRoot,"native-queue-scope.txt");
    private string OriginFile=>Path.Combine(ProfileRoot,"native-queue-origin.txt");
    private string WorkspaceFolders=>Path.Combine(ProfileRoot,"工作区");
    private string WidgetRoot=>nativeScope==null || nativeScope==originalScope ? ProfileRoot : Path.Combine(WorkspaceFolders,nativeScope);
    private bool Owns(string? scope)=>(scope??originalScope)==nativeScope;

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
        if(widgetRecorder!=null){
            widgetRecorder.Reporter.Scope=nativeScope;
            widgetRecorder.Reporter.OriginalScope=originalScope;
        }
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
            if(widgetRecorder!=null){
                widgetRecorder.Reporter.OriginalScope=originalScope;
                widgetRecorder.Reporter.Scope=scope;
            }
        }
        if(File.Exists(OriginFile))_=ShowSkippedItems(scope,websiteGeneration);
        return true;
    }

    private async Task ShowSkippedItems(string scope,int generation)
    {
        var store=widgetRecorder?.Store;
        var active=WidgetRoot;
        var origin=originalScope;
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
                    var job=JsonSerializer.Deserialize<RecordingJob>(File.ReadAllText(file));
                    if(job!=null && (job.Scope??origin)!=scope && (job.Phase!="done" || RecordingReporter.Pending(job)))skipped++;
                }
                var deletions=Path.Combine(store,"library-deletes");
                if(Directory.Exists(deletions)){
                    foreach(var path in Directory.EnumerateFiles(deletions,"*.json")){
                        using var doc=JsonDocument.Parse(File.ReadAllText(path));
                        if(((doc.RootElement.TryGetProperty("scope",out var value)?value.GetString():null)??origin)!=scope)skipped++;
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
