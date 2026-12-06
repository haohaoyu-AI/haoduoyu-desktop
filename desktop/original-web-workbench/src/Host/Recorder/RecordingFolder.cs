using System.IO;

namespace Haoduoyu.OriginalUi.Recorder;

internal static class RecordingFolder
{
    internal static string? Find(string store)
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
                try{return Directory.CreateDirectory(Path.Combine(root,"好多鱼录音")).FullName;}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){continue;}
            }
        }
        return null;
    }

    internal static void Select(string store,string path)
    {
        if(Path.GetFileName(path)!="好多鱼录音")path=Path.Combine(path,"好多鱼录音");
        Directory.CreateDirectory(path);
        Disk.Write(Path.Combine(store,"sync-folder.txt"),path);
    }

    internal static string DirectoryFor(string root,RecordingJob job)=>
        Path.Combine(root,"01-语音速记",job.Started.ToString("yyyy-MM"),job.FolderName);

    internal static async Task Archive(string root,RecordingJob job,string source,bool complete,CancellationToken cancel)
    {
        if(job.SyncRoot.Length!=0)root=job.SyncRoot;
        string destination=DirectoryFor(root,job);
        var alreadyOurs=job.SyncRoot.Length!=0;
        if(!alreadyOurs && Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new RecordingIssue("同步文件夹已有同名录音，请保留原文件并更换保存位置");
        Directory.CreateDirectory(destination);
        job.SyncRoot=root;job.Save(source);
        string[] names=complete?[RecordingFiles.Audio,RecordingFiles.Transcript,RecordingFiles.Analysis]:[RecordingFiles.Audio];
        foreach(var name in names){
            string target=Path.Combine(destination,name);
            string temp=target+"."+job.Id+".tmp";
            try{
                await using(var input=File.OpenRead(Path.Combine(source,name)))
                await using(var output=File.Create(temp))
                    await input.CopyToAsync(output,cancel);
                File.Move(temp,target,true);
            }finally{File.Delete(temp);}
        }
        Disk.Write(Path.Combine(destination,RecordingFiles.Info),RecordingFiles.Description(job,source,complete));
    }
}
