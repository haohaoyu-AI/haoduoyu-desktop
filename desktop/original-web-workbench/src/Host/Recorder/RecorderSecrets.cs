using System.Runtime.InteropServices;
using System.Text;

namespace Haoduoyu.OriginalUi.Recorder;

internal static class RecorderSecrets
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string TargetName;
        public nint Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist, AttributeCount;
        public nint Attributes, TargetAlias, UserName;
    }

    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool CredWriteW(ref Credential credential,uint flags);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool CredReadW(string target,uint type,uint flags,out nint pointer);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint pointer);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool CredDeleteW(string target,uint type,uint flags);

    private const string Prefix="Haoduoyu/DesktopWidgetRecorder/";
    internal static string Read(string name)
    {
        if(!CredReadW(Prefix+name,1,0,out var pointer))
        {
            if(Marshal.GetLastWin32Error()==1168) return "";
            throw new RecordingIssue("无法读取 Windows 凭据");
        }
        try
        {
            var item=Marshal.PtrToStructure<Credential>(pointer);
            var bytes=new byte[item.CredentialBlobSize];
            Marshal.Copy(item.CredentialBlob,bytes,0,bytes.Length);
            try {return Encoding.UTF8.GetString(bytes);}
            finally {Array.Clear(bytes);}
        }
        finally {CredFree(pointer);}
    }
    internal static void Write(string name,string value)
    {
        var bytes=Encoding.UTF8.GetBytes(value);
        if(bytes.Length>2560) throw new RecordingIssue("Windows 凭据过长");
        var handle=GCHandle.Alloc(bytes,GCHandleType.Pinned);
        try
        {
            var item=new Credential{Type=1,TargetName=Prefix+name,CredentialBlob=handle.AddrOfPinnedObject(),CredentialBlobSize=(uint)bytes.Length,Persist=2};
            if(!CredWriteW(ref item,0)) throw new RecordingIssue("无法保存 Windows 凭据");
        }
        finally {Array.Clear(bytes);handle.Free();}
    }
    internal static void Delete(string name)
    {
        if(!CredDeleteW(Prefix+name,1,0) && Marshal.GetLastWin32Error()!=1168)
            throw new RecordingIssue("无法移除 Windows 凭据");
    }
}
