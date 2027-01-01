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
        var root=WidgetRoot;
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
        var todo=Read("widget-todo-draft.txt");
        view.Model.PersistTodo=text=>Save("widget-todo-draft.txt",text);
        if(todo.Length>0 && !view.Model.NotesTab && view.Model.Draft.Length==0){
            view.Model.Draft=todo;
            view.Model.SaveTodoDraft();
        }
        view.EnableInlineNotes(Read("widget-note-draft.txt"),text=>Save("widget-note-draft.txt",text),async text=>{
            try {
                var day=DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd");
                bool work=view.Model.CategoryLabel=="工作";
                var baseLabels=view.Model.CategoryLabel is "全部" or "生活" or "工作"?new[]{work?"工作":"生活"}:new[]{"生活",view.Model.CategoryLabel};
                string[] labels=baseLabels.Concat(view.Model.SelectedNoteLabels).Distinct(StringComparer.Ordinal).ToArray();
                var input=JsonSerializer.SerializeToElement(new {date=day,category=work?"work":"life",text,labels});
                var saved=await SubmitWidgetNoteAsync(Guid.NewGuid(),input);
                if(saved.TryGetProperty("pendingWebsite",out _))view.Feedback(WidgetSyncMessage());
                view.Model.ClearSelectedNoteLabels();
                refreshWidget?.Invoke();return true;
            } catch(Exception ex){MessageBox.Show(ex.Message);return false;}
        },async (row,note)=>{
            var version=row.Version;
            for(int attempt=0;attempt<3;attempt++){
                try {
                    if(root!=WidgetRoot)return null;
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
            // The 碎碎念 chip cycles through every label the owner keeps on the website (大小便, AI, 写作…),
            // not only the widget's to-do tabs.
            string[] Names(string property)=>settings.TryGetProperty(property,out var list) && list.ValueKind==JsonValueKind.Array
                ?list.EnumerateArray().Select(x=>x.GetString()!).Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct().ToArray():[];
            var available=Names("available");
            var configured=Names("tags");
            if(available.Length>0)tags=available;
            else if(configured.Length>0)tags=configured;
        } catch(Exception){ }
        view.ConfigureTags(tags,Read("widget-selected-tag.txt"),tag=>Save("widget-selected-tag.txt",tag));
    }

    private static string NoteText(JsonElement row)=>row.TryGetProperty("note",out var value)?value.GetString()??"":"";

    private TaskCompletionSource? replayCompletion;
    private bool replayRequested;
    private readonly Dictionary<string,string> widgetFailures=new(StringComparer.OrdinalIgnoreCase);
    private string WidgetSyncMessage()=>!nativeQueuesReady?"已存本机，联网后自动补传":widgetFailures.Values.FirstOrDefault()??"已传到网站 ✓";

    private sealed class WidgetNoteConflict(string message):Exception(message) { }

    private async Task<bool> FindWidgetReceipt(JsonElement row,bool catchUp)
    {
        var date=row.GetProperty("date").GetString();
        var category=row.GetProperty("category").GetString();
        var result=await WebsiteCallAsync("widgetServerNotes",new {date,category});
        var entries=result.GetProperty("entries").EnumerateArray().ToArray();
        var sameId=entries.FirstOrDefault(note=>note.GetProperty("id").GetGuid()==row.GetProperty("id").GetGuid());
        if(sameId.ValueKind!=JsonValueKind.Undefined){
            if(!MatchesWidgetNote(sameId,row))throw new WidgetNoteConflict("网站上有另一个版本，两边原文都保留了。可在桌面设置查看未同步原文。");
            return true;
        }
        return catchUp && entries.Any(note=>MatchesWidgetContent(note,row));
    }

    private async Task SyncWidgetNote(JsonElement row,Guid id)
    {
        string original=row.GetProperty("date").GetString()!;
        var day=DateOnly.ParseExact(original,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
        var now=DateTime.UtcNow.AddHours(8);
        var today=now.ToString("yyyy-MM-dd");
        var payload=JsonNode.Parse(row.GetRawText())!.AsObject();
        var file=Path.Combine(WidgetDraftsFolder,id+".json");
        bool found=await FindWidgetReceipt(row,original!=today);
        if(!found && original!=today){
            string Prefix(int year)=>$"【{(day.Year==year?"":day.Year+"年")}{day.Month}月{day.Day}日补记】";
            // Recover a receipt lost before midnight, including after an app restart.
            if(row.TryGetProperty("attemptDate",out var prior) && prior.GetString()!=today && prior.GetString()!=original){
                payload["date"]=prior.GetString();
                payload["text"]=Prefix(DateOnly.ParseExact(prior.GetString()!,"yyyy-MM-dd").Year)+row.GetProperty("text").GetString();
                found=await FindWidgetReceipt(JsonSerializer.SerializeToElement(payload),true);
            }
            payload["date"]=today;
            payload["text"]=Prefix(now.Year)+row.GetProperty("text").GetString();
            if(!found)found=await FindWidgetReceipt(JsonSerializer.SerializeToElement(payload),true);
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
        var receiptPath=Path.Combine(archive.FullName,id+".json");
        FileSystemTrust.RejectLinksInExistingPath(receiptPath);
        VerifyExisting(receiptPath,row);
        File.Move(file,receiptPath,true);
    }

    private async Task ReplayWidgetNotes()
    {
        if(!nativeQueuesReady)return;
        replayRequested=true;
        if(replayCompletion is {} running){await running.Task;return;}
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        replayCompletion=completion;
        try{
            while(replayRequested){
                replayRequested=false;
                var failures=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                var folder=WidgetDraftsFolder;
                foreach(var path in PendingWidgetPaths()){
                    if(!nativeQueuesReady || folder!=WidgetDraftsFolder)break;
                    try{
                        var row=ReadWidgetDraft(path);
                        await SyncWidgetNote(row,row.GetProperty("id").GetGuid());
                    }catch(Exception ex){
                        failures[path]=ex switch{
                            WidgetNoteConflict conflict=>conflict.Message,
                            InvalidDataException or JsonException or KeyNotFoundException or FormatException =>
                                "有一条碎碎念需要核对。打开桌面设置里的「查看未同步原文」。",
                            WebsiteRequestException {Code:"IDEMPOTENCY_CONFLICT" or "VERSION_CONFLICT"} =>
                                "网站上有另一个版本，两边原文都保留了。可在桌面设置查看未同步原文。",
                            WebsiteRequestException {Code:"NOTES_LIMIT"} =>
                                "今天的网站记录数已满，原文已保存，明天会再试。",
                            _=>"还没传上去，原文保存在这台电脑上，稍后会自动再试。"};
                    }
                }
                if(folder!=WidgetDraftsFolder)continue;
                widgetFailures.Clear();
                foreach(var failure in failures)widgetFailures.Add(failure.Key,failure.Value);
            }
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException){
            widgetFailures[WidgetDraftsFolder]="没能读取本机碎碎念，请检查文件夹权限。";
        }
        finally{replayCompletion=null;completion.TrySetResult();refreshWidget?.Invoke();}
    }
    private string WidgetDraftsFolder => Path.Combine(WidgetRoot, "挂件待确认");
    private string[] PendingWidgetPaths(){
        FileSystemTrust.RejectLinksInExistingPath(WidgetDraftsFolder);
        return Directory.Exists(WidgetDraftsFolder)?Directory.GetFiles(WidgetDraftsFolder,"*.json"):[];
    }
    private static JsonElement ReadWidgetDraft(string path){
        FileSystemTrust.RejectLinksInExistingPath(path);
        using var document=JsonDocument.Parse(File.ReadAllText(path));
        var row=document.RootElement;
        if(row.ValueKind!=JsonValueKind.Object || !Guid.TryParse(Path.GetFileNameWithoutExtension(path),out var id) ||
            row.GetProperty("id").GetGuid()!=id || row.GetProperty("labels").ValueKind!=JsonValueKind.Array ||
            row.GetProperty("text").ValueKind!=JsonValueKind.String || row.GetProperty("category").ValueKind!=JsonValueKind.String ||
            !DateOnly.TryParseExact(row.GetProperty("date").GetString(),"yyyy-MM-dd",out _))throw new InvalidDataException();
        return row.Clone();
    }
    private static void VerifyExisting(string path,JsonElement row){
        if(File.Exists(path) && !MatchesWidgetNote(ReadWidgetDraft(path),row))
            throw new WidgetNoteConflict("本机有两条编号相同但内容不同的碎碎念。可在桌面设置查看未同步原文。");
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
        return saved.GetProperty("id").GetGuid() == row.GetProperty("id").GetGuid() && MatchesWidgetContent(saved,row);
    }
    private static bool MatchesWidgetContent(JsonElement saved,JsonElement row){
        return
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
        var archived=Path.Combine(WidgetDraftsFolder,"已确认",id+".json");
        if(File.Exists(archived)){VerifyExisting(archived,row);return row;}
        if(File.Exists(file))VerifyExisting(file,row);
        else Recorder.Disk.Write(file,row.GetRawText());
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
            projection["widgetNotesForReview"]=widgetFailures.Count;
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
            foreach (var path in PendingWidgetPaths()) {
                JsonElement row;
                try{row=ReadWidgetDraft(path);}catch(Exception){continue;}
                bool previous=row.GetProperty("date").ToString()!=date;
                if(row.GetProperty("category").ToString()!=category || previous && (!widgetFailures.ContainsKey(path) || date!=DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd")))continue;
                if(ids.Add(row.GetProperty("id").ToString())){
                    var local=JsonNode.Parse(row.GetRawText())!.AsObject();
                    if(previous){local["text"]="【"+row.GetProperty("date").GetString()+" 未同步】"+row.GetProperty("text").GetString();local["date"]=date;}
                    local["pendingWebsite"]=true;rows.Add(local);
                }
            }
        }
        return JsonSerializer.SerializeToElement(projection);
    }


}
#endif
