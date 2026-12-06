using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed record RecordingKey(string Id,string Name,string Suffix,string State="尚未检查");
internal sealed record RecordingKeyList(List<RecordingKey> Keys,string Current,string Notice);
internal sealed class RecordingKeys(string store,HttpClient? verificationHttp=null)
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
    internal event Action<string>? Alert;
    internal string Status(RecordingKey key)=>RecordingGemini.QuotaUntil(store,key.Id=="legacy"?null:key.Id)>DateTimeOffset.UtcNow?"今天额度用完":key.State;
    private static string CleanKey(string secret){
        secret=secret.Trim();
        if(secret.Length==0)throw new RecordingIssue("请先粘贴钥匙。");
        return secret;
    }
    internal async Task AddChecked(string name,string secret,CancellationToken cancel){
        secret=CleanKey(secret);
        var state=await Verify(secret,cancel);
        if(state=="用不了")throw new RecordingIssue("这把钥匙用不了，请检查有没有复制完整，或换一把。");
        Add(name,secret,state);
    }
    private async Task<string> Verify(string secret,CancellationToken cancel){
        var state="可以用";
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        using var request=new HttpRequestMessage(HttpMethod.Post,RecordingGemini.Api){
            Content=JsonContent.Create(new {contents=new[]{new {parts=new[]{new {text="回答 OK"}}}},
                generationConfig=new {maxOutputTokens=8}})
        };
        try{
            request.Headers.Add("x-goog-api-key",secret);
            using var response=await (verificationHttp??throw new InvalidOperationException()).SendAsync(request,deadline.Token);
            if((int)response.StatusCode is 400 or 401 or 403)return "用不了";
            if((int)response.StatusCode==429)state="今天额度用完";
            else if(!response.IsSuccessStatusCode)state="尚未检查";
        }catch(HttpRequestException){state="尚未检查";}
        catch(OperationCanceledException) when(!cancel.IsCancellationRequested){state="尚未检查";}
        catch(FormatException){return "用不了";}
        cancel.ThrowIfCancellationRequested();return state;
    }
    internal async Task RecheckSaved(CancellationToken cancel){
        string marker=Path.Combine(store,"key-check-392");
        if(File.Exists(marker))return;
        var before=List();
        string? usable=null;
        bool finished=true;
        foreach(var key in before.Keys.OrderByDescending(k=>k.Id==before.Current)){
            string value=Secret(key.Id);
            string state=value.Length==0?"用不了":await Verify(value,cancel);
            if(state=="尚未检查"){finished=false;continue;}
            SetState(key.Id,state);
            if(state=="可以用")usable??=key.Id;
        }
        lock(Gate){
            var latest=List();
            if(usable!=null && latest.Current==before.Current && latest.Keys.Any(k=>k.Id==usable))
                Save(latest with {Current=usable,Notice="已重新检查，当前钥匙可以用"});
            if(finished)Disk.Write(marker,"1");
        }
    }
    internal void Add(string name,string secret,string state="尚未检查"){
        secret=CleanKey(secret);
        lock(Gate){
            var list=List();
            if(list.Keys.Any(k=>RecorderSecrets.Read(Target(k.Id))==secret))throw new RecordingIssue("这把钥匙已经保存。");
            var id=Guid.NewGuid().ToString("N");
            if(state=="今天额度用完")Disk.Write(Path.Combine(store,"quota-"+id+".json"),JsonSerializer.Serialize(RecordingGemini.NextQuotaDay(DateTimeOffset.UtcNow)));
            RecorderSecrets.Write(Target(id),secret);
            list.Keys.Add(new(id,string.IsNullOrWhiteSpace(name)?$"钥匙 {list.Keys.Count+1}":name.Trim(),Suffix(secret),state=="今天额度用完"?"可以用":state));
            try{Save(list with {Current=id,Notice=state=="尚未检查"?"已保存 ✓ · 联网后整理时检查":state=="今天额度用完"?"已保存 ✓ · 今天额度用完，恢复后自动整理":"已保存 ✓"});}catch{if(!List().Keys.Any(k=>k.Id==id))RecorderSecrets.Delete(Target(id));throw;}
        }
    }
    internal void Rename(string id,string name){
        lock(Gate){
            var list=List();int index=list.Keys.FindIndex(k=>k.Id==id);
            if(index<0 || string.IsNullOrWhiteSpace(name))return;
            list.Keys[index]=list.Keys[index] with {Name=name.Trim()};
            Save(list with {Notice="备注名已保存 ✓"},false);
        }
    }
    internal void Select(string id){
        lock(Gate){
            var list=List();if(list.Keys.All(k=>k.Id!=id))return;
            Save(list with {Current=id,Notice="✓ 已换成「"+list.Keys.Single(k=>k.Id==id).Name+"」"});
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
    private void SetState(string id,string state){
        lock(Gate){
            var latest=List();
            var at=latest.Keys.FindIndex(k=>k.Id==id);
            if(at<0 || latest.Keys[at].State==state)return;
            latest.Keys[at]=latest.Keys[at] with {State=state};Save(latest,false);
        }
    }
    private void Announce(RecordingKeyList latest,string message,string? selected=null){
        if(latest.Notice==message && selected==null)return;
        Save(latest with {Current=selected??latest.Current,Notice=message},false);
        Alert?.Invoke(message);
    }
    internal string Secret(string id)=>RecorderSecrets.Read(Target(id)).Trim();
    internal async Task Generate(System.Net.Http.HttpClient http,RecordingJob job,string dir,CancellationToken cancel){
        var list=List();int index=list.Keys.FindIndex(k=>k.Id==list.Current);
        if(index<0)throw new RecordingIssue("请在录音设置添加 Gemini 钥匙",credential:"Gemini");
        RecordingIssue? failure=null;
        DateTimeOffset? reset=null;
        string reason="用不了了";
        for(int n=0;n<list.Keys.Count;n++){
            var key=list.Keys[(index+n)%list.Keys.Count];
            string secret=Secret(key.Id);if(secret.Length==0)continue;
            try{
                await new RecordingGemini(http,secret,store,key.Id=="legacy"?null:key.Id).Generate(job,dir,cancel);
                SetState(key.Id,"可以用");
                if(n>0)lock(Gate){
                    var latest=List();
                    if(latest.Current==list.Current && latest.Keys.Any(k=>k.Id==key.Id))
                        Announce(latest,$"「{list.Keys[index].Name}」{reason}，已自动换成「{key.Name}」。",key.Id);
                }
                return;
            }catch(RecordingQuota quota){
                if(n==0)reason="今天的额度用完了";
                if(reset==null || quota.Reset<reset)reset=quota.Reset;
            }catch(RecordingIssue issue) when(issue.Credential=="Gemini"){SetState(key.Id,"用不了");failure=issue;}
        }
        lock(Gate){
            var latest=List();
            if(latest.Current==list.Current)Announce(latest,reset.HasValue && failure==null?"所有钥匙今天的额度都用完了。录音已存在电脑上，额度恢复后会自动整理。":"暂时没有能用的钥匙。录音已存在电脑上，请到录音 API 检查。");
        }
        if(reset.HasValue)throw new RecordingQuota(reset.Value);
        throw failure??new RecordingIssue("请重新添加 Gemini 钥匙",credential:"Gemini");
    }
}
