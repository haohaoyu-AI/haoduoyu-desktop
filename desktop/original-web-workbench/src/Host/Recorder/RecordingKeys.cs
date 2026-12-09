using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed record RecordingKey(string Id,string Name,string Suffix,string State="尚未检查");
internal sealed record RecordingKeyList(List<RecordingKey> Keys,string Current,string Notice);
internal sealed class RecordingKeys(string store,HttpClient? websiteHttp=null)
{
    private static readonly object Gate=new();
    private string Index=>Path.Combine(store,"recording-keys.json");
    private static string OldTarget(string id)=>id=="legacy"?"Gemini":"Gemini-"+id;
    private static string Target(string id){
#if DESKTOP_PREVIEW
        return "Preview/"+OldTarget(id);
#else
        return OldTarget(id);
#endif
    }
    internal RecordingKeyList List(){
        lock(Gate){
            RecordingKeyList list;
            if(File.Exists(Index)){
                try{
                    list=JsonSerializer.Deserialize<RecordingKeyList>(File.ReadAllText(Index))??throw new JsonException();
                    if(list.Keys==null || list.Current==null || list.Keys.Any(k=>k==null || k.Id!="legacy" && !Guid.TryParseExact(k.Id,"N",out _)))throw new JsonException();
                }catch(JsonException){throw new RecordingIssue("钥匙名单读不出来，原文件已保留。请检查录音文件夹里的 recording-keys.json。");}
            }else{
                var old=RecorderSecrets.Read("Gemini");
                list=old.Length==0?new([], "", ""):new([new("legacy","原有钥匙",Suffix(old))],"legacy","");
            }
#if DESKTOP_PREVIEW
            var migrated=Path.Combine(store,"preview-key-migration.v1");
            if(!File.Exists(migrated)){
                foreach(var key in list.Keys){
                    var secret=RecorderSecrets.Read(OldTarget(key.Id));
                    if(secret.Length>0 && RecorderSecrets.Read(Target(key.Id)).Length==0)RecorderSecrets.Write(Target(key.Id),secret);
                }
                Save(list,false);
                Disk.Write(migrated,"1");
            }
#endif
            return list;
        }
    }
    private static string Suffix(string value)=>value.Length>4?value[^4..]:"••••";
    private void Save(RecordingKeyList value,bool credentialsChanged=true){
        Disk.Write(Index,JsonSerializer.Serialize(value));
        if(credentialsChanged)RecordingQueue.CredentialsChanged(store,"Gemini");
    }
    internal void Add(string name,string secret,string state="尚未检查"){
        secret=secret.Trim();
        lock(Gate){
            var list=List();
            if(list.Keys.Any(k=>RecorderSecrets.Read(Target(k.Id))==secret))throw new RecordingIssue("这把钥匙已经保存。");
            var id=Guid.NewGuid().ToString("N");
            RecorderSecrets.Write(Target(id),secret);
            list.Keys.Add(new(id,string.IsNullOrWhiteSpace(name)?$"钥匙 {list.Keys.Count+1}":name.Trim(),Suffix(secret),state=="今天额度用完"?"可以用":state));
            try{Save(list with {Current=id,Notice=state=="尚未检查"?"已保存 ✓ · 联网后整理时检查":state=="今天额度用完"?"已保存 ✓ · 今天额度用完，恢复后自动整理":"已保存 ✓"});}catch{if(!List().Keys.Any(k=>k.Id==id))RecorderSecrets.Delete(Target(id));throw;}
        }
    }
    internal void Delete(string id){
        lock(Gate){
            var list=List();if(list.Keys.RemoveAll(k=>k.Id==id)==0)return;
            RecorderSecrets.Delete(Target(id));
            File.Delete(Path.Combine(store,id=="legacy"?"quota-reset.json":"quota-"+id+".json"));
            Save(list with {Current=list.Current==id?list.Keys.FirstOrDefault()?.Id??"":list.Current,Notice="已删除"});
        }
    }
    internal string Secret(string id)=>RecorderSecrets.Read(Target(id));

    internal sealed record WebsiteList(string[] Rows,bool Default);
    private static WebsiteList ReadWebsiteList(JsonElement reply){
        var data=reply.GetProperty("data");
        var rows=new List<string>();
        foreach(var key in data.GetProperty("keys").EnumerateArray()){
            var type=key.GetProperty("type").GetString() switch{
                "gemini"=>"Gemini","openai"=>"OpenAI","compatible"=>"OpenAI 兼容",_=>throw new JsonException()};
            var suffix=key.GetProperty("last4").GetString();
            if(suffix==null || suffix.Length>4)throw new JsonException();
            rows.Add(type+" · "+key.GetProperty("note").GetString()+" · 尾号 "+suffix);
        }
        return new(rows.ToArray(),data.TryGetProperty("serverDefaultOpenAi",out var flag) && flag.ValueKind==JsonValueKind.True);
    }

    internal async Task<WebsiteList> Fetch(CancellationToken cancel){
        using var request=RecordingWebsite.Request(HttpMethod.Get,"ai-keys");
        using var response=await RecordingWebsite.Send(websiteHttp!,request,cancel);
        return ReadWebsiteList(response.RootElement);
    }

    internal async Task<WebsiteList> Import(CancellationToken cancel){
        (RecordingKey Entry,string Value)[] batch;
        lock(Gate)batch=List().Keys.Select(k=>(k,Secret(k.Id))).ToArray();
        if(batch.Length==0 || batch.Any(k=>string.IsNullOrWhiteSpace(k.Value)))
            throw new RecordingIssue("本机钥匙未读全，已保留原记录。");
        using var request=RecordingWebsite.Request(HttpMethod.Post,"ai-keys/import");
        request.Content=JsonContent.Create(new {keys=batch.Select(k=>new {type="gemini",note=k.Entry.Name,key=k.Value})});
        using var response=await RecordingWebsite.Send(websiteHttp!,request,cancel);
        var envelope=response.RootElement;
        var result=ReadWebsiteList(envelope);
        var confirmed=envelope.GetProperty("data").GetProperty("keys").EnumerateArray()
            .Where(row=>row.GetProperty("type").GetString()=="gemini")
            .Select(row=>row.GetProperty("last4").GetString()).ToHashSet();
        if(batch.Any(k=>!confirmed.Contains(k.Value.Length<=4?k.Value:k.Value[^4..])))
            throw new RecordingIssue("网站未确认整批接收。");
        lock(Gate){
            var latest=List();
            if(batch.Any(k=>!latest.Keys.Contains(k.Entry) || Secret(k.Entry.Id)!=k.Value))
                throw new RecordingIssue("网站已接收，但本机钥匙有变动，已保留本地副本，请再搬一次。");
            var removed=new List<(RecordingKey Entry,string Value)>();
            try{
                foreach(var k in batch){
                    RecorderSecrets.Delete(Target(k.Entry.Id));
                    removed.Add(k);
                    latest.Keys.Remove(k.Entry);
                }
                Save(latest with {Current=latest.Keys.FirstOrDefault()?.Id??"",Notice=""},false);
            }catch{
                foreach(var k in removed)RecorderSecrets.Write(Target(k.Entry.Id),k.Value);
                throw;
            }
        }
        return result;
    }
}
