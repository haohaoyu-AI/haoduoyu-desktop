using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi.Recorder;

internal static class RecordingFolder
{
    private static readonly object SelectionLock=new();
    internal static string? Selected(string store){
        var config=Path.Combine(store,"sync-folder.txt");
        return File.Exists(config)?File.ReadAllText(config):null;
    }

    internal static string? Find(string store)
    {
        lock(SelectionLock)return FindRoot(store);
    }
    private static string? FindRoot(string store)
    {
        var config=Path.Combine(store,"sync-folder.txt");
        if(File.Exists(config)){
            var selected=File.ReadAllText(config);
            return Directory.Exists(selected)?selected:null;
        }
        foreach(var drive in DriveInfo.GetDrives()){
            foreach(var name in new[]{"我的云端硬盘","My Drive","我的雲端硬碟"}){
                var root=Path.Combine(drive.Name,name);
                if(!Directory.Exists(root))continue;
                try{
                    var archive=Directory.CreateDirectory(Path.Combine(root,"好多鱼录音")).FullName;
                    Disk.Write(config,archive);return archive;
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){continue;}
            }
        }
        return null;
    }

    internal static void Select(string store,string path)
    {
        path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if(Path.GetFileName(path)!="好多鱼录音")path=Path.Combine(path,"好多鱼录音");
        Directory.CreateDirectory(path);
        lock(SelectionLock)Disk.Write(Path.Combine(store,"sync-folder.txt"),path);
    }

    internal static string DirectoryFor(string root,RecordingJob job)=>
        Path.Combine(root,job.Classification,job.Started.ToString("yyyy-MM"),job.FolderName);

    internal const string Waiting="已存本机 · 等云端硬盘重新连接后自动整理";
    internal static void CheckMount(string root){
        if(!Directory.Exists(root))throw new RecordingIssue(Waiting,true);
    }
    private static JsonElement ReadManifest(string folder,RecordingJob job){
        var path=Path.Combine(folder,RecordingFiles.Info);
        FileSystemTrust.RejectLinksInExistingPath(path);
        var lines=File.ReadAllText(path).ReplaceLineEndings("\n").Split('\n');
        var start=Array.IndexOf(lines,"```json");
        var end=start<0?-1:Array.IndexOf(lines,"```",start+1);
        if(end<=start+1)throw new RecordingIssue("云端硬盘里的说明已改变，请核对原文。");
        using var doc=JsonDocument.Parse(string.Join("\n",lines[(start+1)..end]));
        var manifest=doc.RootElement;
        if(!manifest.TryGetProperty("note_id",out var owner) || owner.GetString()!=job.NoteId)
            throw new RecordingIssue("云端硬盘里的录音编号不匹配。");
        return manifest.Clone();
    }
    private static string Hash(string path){
        using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file));
    }
    internal static void Delete(RecordingJob job){
        CheckMount(job.SyncRoot);
        var folder=DirectoryFor(job.SyncRoot,job);
        FileSystemTrust.RejectLinksInExistingPath(folder);
        if(!Directory.Exists(folder))return;
        var info=ReadManifest(folder,job);
        var owned=new List<string>();
        foreach(var name in new[]{RecordingFiles.Audio,RecordingFiles.Transcript,RecordingFiles.Analysis}){
            var path=Path.Combine(folder,name);
            FileSystemTrust.RejectLinksInExistingPath(path);
            if(!File.Exists(path))continue;
            var entry=info.GetProperty("files").EnumerateArray().FirstOrDefault(e=>Path.GetFileName(e.GetProperty("path").GetString())==name);
            if(entry.ValueKind!=JsonValueKind.Object || !String.Equals(entry.GetProperty("sha256").GetString(),Hash(path),StringComparison.OrdinalIgnoreCase))
                throw new RecordingIssue("云端硬盘里的录音已改变，文件已保留。");
            owned.Add(path);
        }
        foreach(var path in owned){FileSystemTrust.RejectLinksInExistingPath(path);File.Delete(path);}
        File.Delete(Path.Combine(folder,RecordingFiles.Info));
        if(!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);
    }

    internal static async Task Archive(string root,RecordingJob job,string source,bool complete,CancellationToken cancel)
    {
        if(job.SyncRoot.Length!=0)root=job.SyncRoot;
        CheckMount(root);
        string destination=DirectoryFor(root,job);
        FileSystemTrust.RejectLinksInExistingPath(destination);
        string info=Path.Combine(destination,RecordingFiles.Info);
        FileSystemTrust.RejectLinksInExistingPath(info);
        if(File.Exists(info))ReadManifest(destination,job);
        else if(job.SyncRoot.Length==0 && Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new RecordingIssue("同步文件夹已有同名录音，请保留原文件并更换保存位置");
        Directory.CreateDirectory(destination);
        job.SyncRoot=root;job.Save(source);
        string[] names=complete?[RecordingFiles.Audio,RecordingFiles.Transcript,RecordingFiles.Analysis]:[RecordingFiles.Audio];
        foreach(var name in names){
            string target=Path.Combine(destination,name), local=Path.Combine(source,name);
            FileSystemTrust.RejectLinksInExistingPath(target);
            if(File.Exists(target)){
                if(Hash(target)!=Hash(local))throw new RecordingIssue("云端内容和本地不同，已保留双方");
                continue;
            }
            string temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                await using(var input=File.OpenRead(local))
                await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    await input.CopyToAsync(output,cancel);
                File.Move(temp,target);
            }finally{File.Delete(temp);}
        }
        FileSystemTrust.RejectLinksInExistingPath(info+".tmp");
        Disk.Write(info,RecordingFiles.Description(job,source,complete));
    }
}
