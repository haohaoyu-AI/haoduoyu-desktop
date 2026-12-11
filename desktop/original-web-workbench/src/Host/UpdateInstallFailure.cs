#if DESKTOP_PRODUCTION
using System.IO;
using System.Security.Cryptography;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed record UpdateInstallFailure(Version Version,string Reason)
{
    internal const string LogName="install.log.error";
    internal string Summary => $"{Version} 没装上。"+(Reason switch {
        "launch 1260" => "Windows 策略阻止了自动安装（1260）。",
        _ when Reason.StartsWith("launch ") && int.TryParse(Reason[7..],out int windowsCode) =>
            $"Windows 未能启动自动安装程序（{windowsCode}）。",
        "launch" => "Windows 未能启动自动安装程序，可能受到系统策略限制。",
        "digest" or "Invalid installer digest" => "安装包校验不符。",
        "busy" => "安装包正被其他程序占用。",
        "incomplete" => "上次自动安装没有完成。",
        "access" => "安装程序无法读写更新文件，请检查文件夹权限。",
        "Installer failed (1618)" => "Windows 正在安装其他软件，请等它结束后再试。",
        "Installer failed (1622)" => "Windows Installer 无法写入安装日志（1622）。",
        "Installer failed (1625)" => "系统策略阻止了安装（1625）。",
        _ when Reason.StartsWith("Installer failed (") && Reason.EndsWith(')') &&
            int.TryParse(Reason[18..^1],out int code) => $"Windows Installer 安装失败（{code}）。",
        _ => "Windows 未能完成安装。"
    });
    internal const string Advice="可再试一次，或到 GitHub 发布页下载正式版 MSI 直接覆盖安装。";
    internal string Instructions => Summary+" "+Advice;

    internal static string Log(string directory){
        var path=Path.Combine(directory,LogName);
        FileSystemTrust.RejectLinksInExistingPath(path);
        return path;
    }
    internal void Write(string directory){
        string path=Log(directory), temp=Path.Combine(directory,Guid.NewGuid()+".tmp");
        try{
            File.WriteAllLines(temp,[Version.ToString(),Reason]);
            File.Move(temp,path,true);
        }finally{File.Delete(temp);}
    }
    internal static UpdateInstallFailure? Read(string directory,Version installed){
        var path=Log(directory);
        if(!File.Exists(path))return null;
        using var reader=File.OpenText(path);
        string? first=reader.ReadLine(),reason=reader.ReadLine();
        if(Version.TryParse(first,out var version))
            return version>installed?new(version,reason??"incomplete"):null;

        // Releases through 3.9.9 wrote only the error text. Associate it with the
        // protected receipt only when a later download hasn't replaced that receipt.
        string receipt=Path.Combine(directory,StableUpdate.Receipt);
        if(File.GetLastWriteTimeUtc(receipt)>File.GetLastWriteTimeUtc(path))return null;
        try{
            var previous=StableUpdate.ReadReceipt(directory);
            return previous is {} item && item.Version>installed?new(item.Version,first??"incomplete"):null;
        }catch(CryptographicException){return null;}
    }
    internal bool AlreadyShown(string directory){
        string path=Log(directory),seen=path+".seen";
        FileSystemTrust.RejectLinksInExistingPath(seen);
        // Only suppress the notice for this particular attempt. Settings always shows the reason.
        string key=Version+" "+File.GetLastWriteTimeUtc(path).Ticks;
        try{
            if(File.Exists(seen) && File.ReadAllText(seen)==key)return true;
            File.WriteAllText(seen,key);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        return false;
    }
}
#endif
