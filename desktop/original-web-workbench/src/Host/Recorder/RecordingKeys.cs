using System.IO;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed record RecordingKey(string Id,string Name,string Suffix);
internal sealed record RecordingKeyList(List<RecordingKey> Keys,string Current,string Notice);
internal sealed class RecordingKeys(string store)
{
    private static readonly object Gate=new();
    private string Index=>Path.Combine(store,"recording-keys.json");
    private static string Target(string id)=>id=="legacy"?"Gemini":"Gemini-"+id;
    internal RecordingKeyList List(){
        lock(Gate){
            if(File.Exists(Index))return JsonSerializer.Deserialize<RecordingKeyList>(File.ReadAllText(Index))!;
            var old=RecorderSecrets.Read("Gemini");
            return old.Length==0?new([], "", ""):new([new("legacy","原有钥匙",Suffix(old))],"legacy","");
        }
    }
    private static string Suffix(string value)=>value.Length>4?value[^4..]:"••••";
    private void Save(RecordingKeyList value){
        Disk.Write(Index,JsonSerializer.Serialize(value));
        RecordingQueue.CredentialsChanged(store,"Gemini");
    }
    internal void Add(string name,string secret){
        secret=secret.Trim();if(secret.Length==0)throw new RecordingIssue("请先粘贴钥匙。");
        lock(Gate){
            var list=List();
            if(list.Keys.Any(k=>RecorderSecrets.Read(Target(k.Id))==secret))throw new RecordingIssue("这把钥匙已经保存。");
            var id=Guid.NewGuid().ToString("N");
            RecorderSecrets.Write(Target(id),secret);
            list.Keys.Add(new(id,string.IsNullOrWhiteSpace(name)?$"钥匙 {list.Keys.Count+1}":name.Trim(),Suffix(secret)));
            Save(list with {Current=id,Notice="已保存 ✓"});
        }
    }
    internal void Rename(string id,string name){
        lock(Gate){
            var list=List();int index=list.Keys.FindIndex(k=>k.Id==id);
            if(index<0 || string.IsNullOrWhiteSpace(name))return;
            list.Keys[index]=list.Keys[index] with {Name=name.Trim()};
            Save(list with {Notice="备注名已保存 ✓"});
        }
    }
    internal void Select(string id){
        lock(Gate){
            var list=List();if(list.Keys.All(k=>k.Id!=id))return;
            Save(list with {Current=id,Notice="已切换 ✓"});
        }
    }
    internal void Delete(string id){
        lock(Gate){
            var list=List();if(list.Keys.RemoveAll(k=>k.Id==id)==0)return;
            Save(list with {Current=list.Current==id?list.Keys.FirstOrDefault()?.Id??"":list.Current,Notice="已删除"});
            RecorderSecrets.Delete(Target(id));
        }
    }
    internal string Secret(string id)=>RecorderSecrets.Read(Target(id));
    internal async Task Generate(System.Net.Http.HttpClient http,RecordingJob job,string dir,CancellationToken cancel){
        var list=List();int index=list.Keys.FindIndex(k=>k.Id==list.Current);
        if(index<0)throw new RecordingIssue("请在录音设置添加 Gemini 钥匙",credential:"Gemini");
        RecordingIssue? failure=null;
        DateTimeOffset? reset=null;
        for(int n=0;n<list.Keys.Count;n++){
            var key=list.Keys[(index+n)%list.Keys.Count];
            string secret=Secret(key.Id);if(secret.Length==0)continue;
            try{
                await new RecordingGemini(http,secret,store,key.Id=="legacy"?null:key.Id).Generate(job,dir,cancel);
                if(n>0)lock(Gate){
                    var latest=List();
                    if(latest.Current==list.Current && latest.Keys.Any(k=>k.Id==key.Id))
                        Save(latest with {Current=key.Id,Notice="上一把钥匙额度受限或失效，已自动切换到"+key.Name});
                }
                return;
            }catch(RecordingQuota quota){
                if(reset==null || quota.Reset<reset)reset=quota.Reset;
            }catch(RecordingIssue issue) when(issue.Credential=="Gemini"){failure=issue;}
        }
        if(reset.HasValue)throw new RecordingQuota(reset.Value);
        throw failure??new RecordingIssue("请重新添加 Gemini 钥匙",credential:"Gemini");
    }
}
