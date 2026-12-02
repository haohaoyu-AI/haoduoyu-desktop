using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

// The application processes one queue at a time. Shared folder IDs and object IDs are
// committed before create. On a lost receipt the same ID can be retried safely.
internal sealed class RecordingDrive(HttpClient http,string token,string root,HttpClient? uploadHttp=null)
{
    private const string Api="https://www.googleapis.com/drive/v3/";
    private const string Upload="https://www.googleapis.com/upload/drive/v3/";
    private const string FolderType="application/vnd.google-apps.folder";
    private const string Fields="id,parents,appProperties,md5Checksum,trashed,mimeType";
    internal async Task<bool> Archive(RecordingJob job,string dir,bool complete,CancellationToken cancel)
    {
        var about=await Send(HttpMethod.Get,Api+"about?fields=user(permissionId)",null,cancel);
        string account=about.GetProperty("user").GetProperty("permissionId").GetString()!;
        if(job.Account!="" && job.Account!=account) throw new RecordingIssue("请连接此录音原先的 Drive 账号");
        job.Account=account; job.Save(dir);
        // Production and preview can be open together on one PC. Serialize shared
        // folder discovery for this account even across app processes.
        using var accountLock=await AccountLock(account,cancel);
        string folder="root";
        string mapPath=Path.Combine(root,"folders-"+account+".json");
        var map=File.Exists(mapPath)? JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(mapPath))! : new();
        foreach(var (role,name) in new[]{("root","好多鱼录音"),("type","01-语音速记"),("month",job.Started.ToString("yyyy-MM"))})
        {
            string key=role+"-"+name;
            folder=await Ensure(folder,key,name,FolderType,null,map,()=>Disk.Write(mapPath,JsonSerializer.Serialize(map)),null,cancel);
            if(role=="root") job.RootId=folder;
        }
        folder=await Ensure(folder,job.Id,job.FolderName,FolderType,null,job.DriveIds,()=>job.Save(dir),job,cancel);
        bool recoveredComplete=false;
        foreach(var name in complete ? new[]{RecordingFiles.Transcript,RecordingFiles.Analysis,RecordingFiles.Info} : new[]{RecordingFiles.Audio,RecordingFiles.Info})
        {
            byte[] data=name==RecordingFiles.Info ? System.Text.Encoding.UTF8.GetBytes(RecordingFiles.Description(job,dir,complete)) : await File.ReadAllBytesAsync(Path.Combine(dir,name),cancel);
            string id=await Ensure(folder,job.Id+"-"+name,name,name==RecordingFiles.Audio?"audio/mpeg":"text/markdown",data,job.DriveIds,()=>job.Save(dir),job,cancel,complete);
            if(!complete && name==RecordingFiles.Info)
            {
                var info=await Send(HttpMethod.Get,Api+"files/"+id+"?fields=appProperties",null,cancel);
                recoveredComplete=info.GetProperty("appProperties").TryGetProperty("complete",out var flag) && flag.GetString()=="true";
            }
        }
        if(recoveredComplete)
        {
            foreach(string role in new[]{RecordingFiles.Transcript,RecordingFiles.Analysis})
            {
                var q=$"'{folder}' in parents and trashed=false and appProperties has {{ key='widgetKey' and value='{job.Id}-{role}' }}";
                var found=await Send(HttpMethod.Get,Api+"files?fields=files(id)&q="+Uri.EscapeDataString(q),null,cancel);
                if(found.GetProperty("files").GetArrayLength()!=1)
                    throw new RecordingIssue("云端归档有缺件或重名，请核对");
            }
        }
        return complete || recoveredComplete;
    }
    private static async Task<FileStream> AccountLock(string account,CancellationToken cancel)
    {
        var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HaoduoyuRecorderLocks");
        Directory.CreateDirectory(dir);
        string key=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(account)));
        string path=Path.Combine(dir,key+".lock");
        for(int i=0;i<30;i++)
        {
            try{return new FileStream(path,FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);}
            catch(IOException){await Task.Delay(1000,cancel);}
        }
        throw new RecordingIssue("其他窗口正在归档录音",true);
    }
    private async Task<string> Ensure(string parent,string key,string name,string type,byte[]? data,Dictionary<string,string> ids,Action save,RecordingJob? job,CancellationToken cancel,bool complete=false)
    {
        string hash=data==null ? "" : Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();
        JsonElement existing=default;
        if(!ids.TryGetValue(key,out var id))
        {
            string q=$"'{parent}' in parents and trashed=false and appProperties has {{ key='widgetKey' and value='{key}' }}";
            var found=await Send(HttpMethod.Get,Api+"files?pageSize=2&fields="+Uri.EscapeDataString("nextPageToken,files("+Fields+")")+"&q="+Uri.EscapeDataString(q),null,cancel);
            var list=found.GetProperty("files");
            if(list.GetArrayLength()>1 || found.TryGetProperty("nextPageToken",out _)) throw new RecordingIssue("Drive 发现重复条目，请核对");
            if(list.GetArrayLength()==1) {existing=list[0];id=existing.GetProperty("id").GetString()!;}
            else
            {
                var assigned=await Send(HttpMethod.Get,Api+"files/generateIds?count=1&space=drive",null,cancel);
                id=assigned.GetProperty("ids")[0].GetString()!;
            }
            ids[key]=id;save();
        }
        else existing=await Send(HttpMethod.Get,Api+"files/"+id+"?fields="+Fields,null,cancel,allowMissing:true);
        bool update=existing.ValueKind==JsonValueKind.Object;
        if(update)
        {
            if(existing.GetProperty("trashed").GetBoolean() || existing.GetProperty("mimeType").GetString()!=type ||
                existing.GetProperty("appProperties").GetProperty("widgetKey").GetString()!=key ||
                (parent!="root" && !existing.GetProperty("parents").EnumerateArray().Any(p=>p.GetString()==parent)))
                throw new RecordingIssue("Drive 目录或文件已变动，请核对");
            if(name==RecordingFiles.Info && !complete &&
                existing.GetProperty("appProperties").TryGetProperty("complete",out var marker) && marker.GetString()=="true")return id;
            if(data==null || existing.GetProperty("md5Checksum").GetString()==hash) return id;
            if(name!=RecordingFiles.Info) throw new RecordingIssue("云端内容和本地不同，已保留双方");
            // Only replace our pending description, never someone's subsequent manual edit.
            if(existing.GetProperty("appProperties").GetProperty("writtenMd5").GetString()!=existing.GetProperty("md5Checksum").GetString())
                throw new RecordingIssue("云端说明已有修改，请核对");
        }
        var props=new Dictionary<string,string>{{"widgetKey",key},{"writtenMd5",hash}};
        if(name==RecordingFiles.Info) props["complete"]=!complete?"false":"true";
        var metadata=new Dictionary<string,object>{{"appProperties",props}};
        if(job!=null) metadata["properties"]=new {recording_id=job.Id,recorded_at=job.Started.ToString("O"),source="haoduoyu_widget"};
        if(!update) {metadata["id"]=id;metadata["name"]=name;metadata["mimeType"]=type;metadata["parents"]=new[]{parent};}
        using HttpContent content=data==null ? JsonContent.Create(metadata) : Parts(metadata,data,type);
        var uri=(data==null? Api:Upload)+"files"+(update?"/"+id:"")+"?fields="+Fields+(data==null?"":"&uploadType=multipart");
        var result=await Send(update?HttpMethod.Patch:HttpMethod.Post,uri,content,cancel,uploadBytes:data?.Length??0);
        if(result.GetProperty("id").GetString()!=id || data!=null && result.GetProperty("md5Checksum").GetString()!=hash)
            throw new RecordingIssue("Drive 校验失败");
        return id;
    }
    // Allow for a slow upstream of 16 KiB/s, plus the normal three-minute setup allowance.
    // A maximum-length 64 kbps recording gets about 32 minutes.
    internal static TimeSpan UploadDeadline(int bytes) => TimeSpan.FromMinutes(3)+TimeSpan.FromSeconds(bytes/16384.0);

    private static MultipartContent Parts(Dictionary<string,object> metadata,byte[] bytes,string type)
    {
        var multi=new MultipartContent("related");
        multi.Add(new StringContent(JsonSerializer.Serialize(metadata),System.Text.Encoding.UTF8,"application/json"));
        var body=new ByteArrayContent(bytes);
        body.Headers.ContentType=new(type); multi.Add(body);return multi;
    }
    private async Task<JsonElement> Send(HttpMethod method,string uri,HttpContent? body,CancellationToken cancel,bool allowMissing=false,int uploadBytes=0)
    {
        using var request=new HttpRequestMessage(method,uri){Content=body};
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(UploadDeadline(uploadBytes));
        using var response=await (uploadBytes>0?uploadHttp??http:http).SendAsync(request,deadline.Token);
        int status=(int)response.StatusCode;
        if(allowMissing && status==404) return default;
        if(!response.IsSuccessStatusCode)
            throw new RecordingIssue(status switch {401 or 403=>"请检查 Drive 授权和容量",409=>"等待核对上传结果",_=>"Drive 暂不可用"},status==409 || status==429 || status>=500,credential:status is 401 or 403?"Drive":"");
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(cancel));
    }
}
