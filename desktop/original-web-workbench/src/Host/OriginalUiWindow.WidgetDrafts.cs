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
                await SubmitWidgetNoteAsync(Guid.NewGuid(),input,true);
                view.Feedback("碎碎念已存本机，将自动同步。",transient:true);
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

    private bool replayingNotes,replayRequested;
    private async Task ReplayWidgetNotes()
    {
        if(!WidgetDocument())return;
        replayRequested=true;
        if(replayingNotes)return;
        replayingNotes=true;
        try {
            while(replayRequested){
                replayRequested=false;
                bool archived=false;
                foreach(var row in WidgetDrafts()){
                    try {
                        if(!row.TryGetProperty("autoUpload",out var auto) || auto.ValueKind!=JsonValueKind.True)continue;
                        var id=row.GetProperty("id").GetGuid();
                        var date=row.GetProperty("date").GetString();
                        if(date!=DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd"))continue;
                        var list=await WebsiteCallAsync("readNotes",new {date,category=row.GetProperty("category")});
                        var receipt=list.GetProperty("entries").EnumerateArray().FirstOrDefault(x=>x.GetProperty("id").GetGuid()==id);
                        if(receipt.ValueKind==JsonValueKind.Undefined)receipt=await WebsiteCallAsync("createNote",row);
                        if(MatchesWidgetNote(receipt,row)){
                            var archive=Directory.CreateDirectory(Path.Combine(WidgetDraftsFolder,"已确认"));
                            File.Move(Path.Combine(WidgetDraftsFolder,id+".json"),Path.Combine(archive.FullName,id+".json"));
                            archived=true;
                        }
                    }catch(Exception){continue;}
                }
                if(archived)refreshWidget?.Invoke();
            }
        } catch(IOException){ }
          catch(UnauthorizedAccessException){ }
          catch(InvalidDataException){ }
        finally{replayingNotes=false;}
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

    private async Task<JsonElement> SubmitWidgetNoteAsync(Guid id, JsonElement input,bool autoUpload=false)
    {
        var row = JsonSerializer.SerializeToElement(new { id, autoUpload, version=1, created_at=DateTimeOffset.UtcNow,
            date=input.GetProperty("date"), category=input.GetProperty("category"), text=input.GetProperty("text"),labels=input.GetProperty("labels") });
        if(autoUpload){
            Directory.CreateDirectory(WidgetDraftsFolder);
            Recorder.Disk.Write(Path.Combine(WidgetDraftsFolder,id+".json"),row.GetRawText());
            _=ReplayWidgetNotes();
            return row;
        }
        if (WidgetDocument() && row.GetProperty("date").GetString() == DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd")) {
            try {
                var saved = await WebsiteCallAsync("createNote", row);
                if (MatchesWidgetNote(saved,row) && saved.GetProperty("version").GetInt64()==1) return saved;
            } catch (Exception ex) {
                System.Diagnostics.Trace.TraceWarning("挂件碎碎念未获网站确认：" + ex.Message);
            }
        }
        // A lost receipt may follow a successful write. Keep the original ID for reconciliation.
        var file = Path.Combine(WidgetDraftsFolder,id+".json");
        FileSystemTrust.RejectLinksInExistingPath(file);
        Directory.CreateDirectory(WidgetDraftsFolder);
        File.WriteAllText(file+".tmp",row.GetRawText());
        File.Move(file+".tmp",file);
        var pending = JsonNode.Parse(row.GetRawText())!.AsObject();
        pending["pendingWebsite"] = true;
        return JsonSerializer.SerializeToElement(pending);
    }

    private async Task<JsonElement> ReadWidgetRows(string date, string? category = null)
    {
        var result = category == null ? await WebsiteCallAsync("readTodos", date) :
            await WebsiteCallAsync("readNotes", new {date,category});
        var projection = JsonNode.Parse(result.GetRawText())!.AsObject();
        if(category==null){
            projection["widgetNotesForReview"]=WidgetDrafts().Count();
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
                if(ids.Add(row.GetProperty("id").ToString())) rows.Add(JsonNode.Parse(row.GetRawText()));
            }
        }
        return JsonSerializer.SerializeToElement(projection);
    }

    private void ReviewWidgetDrafts()
    {
        var wrap = new DockPanel {Margin=new Thickness(16)};
        var status = new TextBlock {Text="选中一条当天记录，确认后提交给网站。往日记录留在本机。",TextWrapping=TextWrapping.Wrap};
        DockPanel.SetDock(status,Dock.Bottom); wrap.Children.Add(status);
        var commit = new Button {Content="确认并交给网站"};
        DockPanel.SetDock(commit,Dock.Bottom);wrap.Children.Add(commit);
        var drafts = new ListBox();
        wrap.Children.Add(drafts);
        void Populate() {
            drafts.Items.Clear();
            foreach (var row in WidgetDrafts()) drafts.Items.Add(new ListBoxItem { Tag=row,Content=new TextBlock {TextWrapping=TextWrapping.Wrap,
                Text=row.GetProperty("date")+" · "+row.GetProperty("category")+"\n"+row.GetProperty("text") } });
        }
        Populate();
        commit.Click+=async (_,_)=>{
            if(drafts.SelectedItem is not ListBoxItem {Tag:JsonElement row})return;
            commit.IsEnabled=false;
            try {
                var date=row.GetProperty("date").ToString();
                if(date!=DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd")){status.Text="该日碎碎念保留在本机。";return;}
                var id=row.GetProperty("id").GetGuid();
                var category=row.GetProperty("category").GetString();
                var day=await WebsiteCallAsync("readNotes",new {date,category});
                var saved=day.GetProperty("entries").EnumerateArray().FirstOrDefault(item=>item.GetProperty("id").GetString()==id.ToString());
                if(saved.ValueKind==JsonValueKind.Undefined) saved=await WebsiteCallAsync("createNote",row);
                if(!MatchesWidgetNote(saved,row))
                    throw new IOException("网站已有其他内容，请核对双方原文。");
                var confirmed=Directory.CreateDirectory(Path.Combine(WidgetDraftsFolder,"已确认"));
                File.Move(Path.Combine(WidgetDraftsFolder,id+".json"),Path.Combine(confirmed.FullName,id+".json"));
                Populate();refreshWidget?.Invoke();status.Text="网站已确认保存。";
            } catch(Exception ex){status.Text="这条记录仍在本机。"+ex.Message;}
            finally{commit.IsEnabled=true;}
        };
        new Window {Owner=this,Title="挂件待确认碎碎念",Width=540,Height=420,Content=wrap,WindowStartupLocation=WindowStartupLocation.CenterOwner}.ShowDialog();
    }
}
#endif
