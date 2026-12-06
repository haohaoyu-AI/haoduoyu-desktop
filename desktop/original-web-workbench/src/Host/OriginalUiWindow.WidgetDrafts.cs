#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private async Task ConfigureWidgetEditors(Haoduoyu.NativeSticky.GlassTodoView view)
    {
        var root=Path.GetDirectoryName(profileDirectory)!;
        var unreadable=new HashSet<string>();
        string Read(string name){
            try{
                string file=Path.Combine(root,name);FileSystemTrust.RejectLinksInExistingPath(file);
                return File.Exists(file)?File.ReadAllText(file):"";
            }catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException){
                unreadable.Add(name);view.Feedback("本机草稿或设置读取失败，原文件已保留。");return "";
            }
        }
        bool Save(string name,string text){
            var file=Path.Combine(root,name);
            try{
                if(unreadable.Contains(name))throw new IOException();
                FileSystemTrust.RejectLinksInExistingPath(file);FileSystemTrust.RejectLinksInExistingPath(file+".tmp");
                File.WriteAllText(file+".tmp",text);File.Move(file+".tmp",file,true);return true;
            }catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException){
                view.Feedback("未能保存到本机。请保留输入框中的原文，再试一次。");return false;
            }
        }
        view.EnableInlineNotes(Read("widget-note-draft.txt"),text=>Save("widget-note-draft.txt",text),async text=>{
            try {
                var day=DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd");
                bool work=view.Model.SelectedTag=="工作";
                string[] labels=view.Model.SelectedTag is "全部" or "生活" or "工作"?[work?"工作":"生活"]:["生活",view.Model.SelectedTag];
                var input=JsonSerializer.SerializeToElement(new {date=day,category=work?"work":"life",text,labels});
                await SubmitWidgetNoteAsync(Guid.NewGuid(),input);

                refreshWidget?.Invoke();return true;
            } catch(Exception ex){MessageBox.Show(ex.Message);return false;}
        },async (row,note)=>{
            var version=row.Version;
            for(int attempt=0;attempt<3;attempt++){
                try {
                    var saved=await WebsiteCallAsync("setTodoNote",new {id=row.Id,note,version});
                    if(saved.GetProperty("id").GetString()==row.Id && NoteText(saved)==note){
                        refreshWidget?.Invoke();return saved.GetProperty("version").GetInt64();
                    }
                }catch(InvalidOperationException){ }
                var day=await WebsiteCallAsync("readTodos",row.Date.ToString("yyyy-MM-dd"));
                var fresh=day.GetProperty("items").EnumerateArray().FirstOrDefault(r=>r.GetProperty("id").GetString()==row.Id);
                if(fresh.ValueKind==JsonValueKind.Undefined)break;
                version=fresh.GetProperty("version").GetInt64();
                if(NoteText(fresh)==note)return version;
                if(NoteText(fresh)!=(row.Note??""))break;
                await Task.Delay(250*(attempt+1));
            }
            return null;
        });
        string[] tags=["全部","工作","生活"];
        try {
            var settings=await WebsiteCallAsync("widgetTags",null);
            var configured=settings.GetProperty("tags").EnumerateArray().Select(x=>x.GetString()!).Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
            if(configured.Length>0)tags=configured;
        } catch(Exception){ }
        view.ConfigureTags(tags,Read("widget-selected-tag.txt"),tag=>Save("widget-selected-tag.txt",tag));
    }

    private static string NoteText(JsonElement row)=>row.TryGetProperty("note",out var value)?value.GetString()??"":"";

    private TaskCompletionSource? replayCompletion;
    private bool replayRequested;
    private readonly HashSet<Guid> failedWidgetNotes=new();

    private async Task<bool> FindWidgetReceipt(JsonElement row,string? alternative=null)
    {
        var date=row.GetProperty("date").GetString();
        var category=row.GetProperty("category").GetString();
        var result=await WebsiteCallAsync("widgetServerNotes",new {date,category});
        var entries=result.GetProperty("entries").EnumerateArray().ToArray();
        var id=row.GetProperty("id").GetGuid();
        bool Matches(JsonElement note)=>note.GetProperty("date").GetString()==date &&
            note.GetProperty("category").GetString()==category &&
            (note.GetProperty("text").GetString()?.ReplaceLineEndings("\n")==row.GetProperty("text").GetString()?.ReplaceLineEndings("\n") ||
             alternative!=null && note.GetProperty("text").GetString()?.ReplaceLineEndings("\n")==alternative.ReplaceLineEndings("\n"));
        var sameId=entries.FirstOrDefault(x=>x.GetProperty("id").GetGuid()==id);
        if(sameId.ValueKind!=JsonValueKind.Undefined && !Matches(sameId))throw new IOException("网站原文已变化");
        return entries.Any(Matches);
    }

    private async Task SyncWidgetNote(JsonElement row,Guid id)
    {
        string original=row.GetProperty("date").GetString()!;
        var day=DateOnly.ParseExact(original,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
        var today=DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd");
        var payload=JsonNode.Parse(row.GetRawText())!.AsObject();
        var file=Path.Combine(WidgetDraftsFolder,id+".json");
        bool found=await FindWidgetReceipt(row);
        if(!found && original!=today){
            payload["text"]=$"【{day.Month}月{day.Day}日补记】"+row.GetProperty("text").GetString();
            // Recover a receipt lost before midnight, including after an app restart.
            if(row.TryGetProperty("attemptDate",out var prior) && prior.GetString()!=today && prior.GetString()!=original){
                payload["date"]=prior.GetString();
                found=await FindWidgetReceipt(JsonSerializer.SerializeToElement(payload));
            }
            payload["date"]=today;
            if(!found)found=await FindWidgetReceipt(JsonSerializer.SerializeToElement(payload),row.GetProperty("text").GetString());
        }
        if(!found){
            var journal=JsonNode.Parse(row.GetRawText())!.AsObject();
            journal["attemptDate"]=today;
            Recorder.Disk.Write(file,journal.ToJsonString());
            var outgoing=JsonSerializer.SerializeToElement(payload);
            var receipt=await WebsiteCallAsync("createNote",outgoing);
            if(!MatchesWidgetNote(receipt,outgoing))throw new IOException("未收到匹配的回执");
        }
        var archive=Directory.CreateDirectory(Path.Combine(WidgetDraftsFolder,"已确认"));
        File.Move(file,Path.Combine(archive.FullName,id+".json"));
    }

    private async Task ReplayWidgetNotes()
    {
        replayRequested=true;
        if(replayCompletion is {} running){await running.Task;return;}
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        replayCompletion=completion;
        try{
            while(replayRequested){
                replayRequested=false;
                foreach(var row in WidgetDrafts().ToArray()){
                    if(!row.TryGetProperty("id",out var key) || key.ValueKind!=JsonValueKind.String || !key.TryGetGuid(out var id))continue;
                    try{await SyncWidgetNote(row,id);failedWidgetNotes.Remove(id);}
                    catch(Exception){failedWidgetNotes.Add(id);}
                }
            }
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException){}
        finally{replayCompletion=null;completion.TrySetResult();refreshWidget?.Invoke();}
    }
    private string WidgetDraftsFolder => Path.Combine(Path.GetDirectoryName(profileDirectory)!, "挂件待确认");
    private IEnumerable<JsonElement> WidgetDrafts()
    {
        FileSystemTrust.RejectLinksInExistingPath(WidgetDraftsFolder);
        if (!Directory.Exists(WidgetDraftsFolder)) yield break;
        foreach (var path in Directory.EnumerateFiles(WidgetDraftsFolder,"*.json")) {
            JsonElement row;
            try {
                FileSystemTrust.RejectLinksInExistingPath(path);
                using var document=JsonDocument.Parse(File.ReadAllText(path));
                row=document.RootElement.Clone();
            }catch(Exception ex) when(ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException){continue;}
            yield return row;
        }
    }
    private void CarryLegacyWidgetDrafts()
    {
        // The old index is the positive evidence that an owner review is still outstanding.
        const string marker = "[\"local:v1:00000000-0000-4000-8000-000000000001\",\"widget-note-review-index\"]";
        var index = LegacyEntries("meta").FirstOrDefault(entry=>entry.Row.GetProperty("key").ToString()==marker);
        if (index==null || !index.Row.TryGetProperty("notes",out var notes)) return;
        var ids=notes.EnumerateArray().Select(note=>note.GetProperty("id").GetString()).ToHashSet();
        foreach(var entry in LegacyEntries("entities")) {
            var row=entry.Row;
            if (!row.TryGetProperty("kind",out var kind) || kind.GetString()!="note_entry" ||
                !row.TryGetProperty("scope",out var scope) || scope.ToString()!="local:v1:00000000-0000-4000-8000-000000000001" ||
                !row.TryGetProperty("id",out var key) || !ids.Contains(key.ToString()) || !Guid.TryParse(key.ToString(),out var id))continue;
            var note=entry.Value;
            if(note.TryGetProperty("deleted_at",out var deleted) && deleted.ValueKind!=JsonValueKind.Null)continue;
            if(!note.TryGetProperty("labels",out var labels) || labels.ValueKind!=JsonValueKind.Array)continue;
            var path=Path.Combine(WidgetDraftsFolder,id+".json");
            if(File.Exists(path) || File.Exists(Path.Combine(WidgetDraftsFolder,"已确认",id+".json")))continue;
            Directory.CreateDirectory(WidgetDraftsFolder);
            File.WriteAllText(path+".tmp",note.GetRawText());
            File.Move(path+".tmp",path);
        }
    }
    private static bool MatchesWidgetNote(JsonElement saved, JsonElement row)
    {
        return saved.GetProperty("id").GetGuid() == row.GetProperty("id").GetGuid() &&
            saved.GetProperty("text").GetString()?.ReplaceLineEndings("\n") == row.GetProperty("text").GetString()?.ReplaceLineEndings("\n") &&
            saved.GetProperty("date").GetString() == row.GetProperty("date").GetString() &&
            saved.GetProperty("category").GetString() == row.GetProperty("category").GetString() &&
            saved.GetProperty("labels").EnumerateArray().Select(x => x.GetString()).ToHashSet()
                .SetEquals(row.GetProperty("labels").EnumerateArray().Select(x => x.GetString()));
    }

    private async Task<JsonElement> SubmitWidgetNoteAsync(Guid id,JsonElement input)
    {
        var row=JsonSerializer.SerializeToElement(new {id,version=1,created_at=DateTimeOffset.UtcNow,
            date=input.GetProperty("date"),category=input.GetProperty("category"),text=input.GetProperty("text"),labels=input.GetProperty("labels")});
        Directory.CreateDirectory(WidgetDraftsFolder);
        var file=Path.Combine(WidgetDraftsFolder,id+".json");
        FileSystemTrust.RejectLinksInExistingPath(file);
        Recorder.Disk.Write(file,row.GetRawText());
        await ReplayWidgetNotes();
        if(!File.Exists(file))return row;
        var pending=JsonNode.Parse(row.GetRawText())!.AsObject();
        pending["pendingWebsite"]=true;
        return JsonSerializer.SerializeToElement(pending);
    }

    private async Task<JsonElement> ReadWidgetRows(string date, string? category = null)
    {
        var result = category == null ? await WebsiteCallAsync("readTodos", date) :
            await WebsiteCallAsync("readNotes", new {date,category});
        var projection = JsonNode.Parse(result.GetRawText())!.AsObject();
        if(category==null){
            projection["widgetNotesForReview"]=failedWidgetNotes.Count;
            var items=projection["items"]!.AsArray();
            foreach(var batch in items.Chunk(200)){
                try {
                    var assignments=await WebsiteCallAsync("todoTags",new {ids=batch.Select(r=>r!["id"]!.GetValue<string>())});
                    var tags=assignments.GetProperty("tags");
                    foreach(var item in batch)
                        if(tags.TryGetProperty(item!["id"]!.GetValue<string>(),out var tag))item["tag"]=tag.GetString();
                }catch(Exception){break;}
            }
        }
        else {
            var rows = projection["entries"]!.AsArray();
            var ids = rows.Select(node=>node?["id"]?.GetValue<string>()).ToHashSet();
            foreach (var row in WidgetDrafts().Where(row=>row.GetProperty("date").ToString()==date && row.GetProperty("category").ToString()==category)) {
                if(ids.Add(row.GetProperty("id").ToString())){
                    var local=JsonNode.Parse(row.GetRawText())!.AsObject();
                    local["pendingWebsite"]=true;rows.Add(local);
                }
            }
        }
        return JsonSerializer.SerializeToElement(projection);
    }


}
#endif
