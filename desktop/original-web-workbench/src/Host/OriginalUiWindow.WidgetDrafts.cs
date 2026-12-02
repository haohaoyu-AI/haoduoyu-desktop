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
    private string WidgetDraftsFolder => Path.Combine(Path.GetDirectoryName(profileDirectory)!, "挂件待确认");
    private IEnumerable<JsonElement> WidgetDrafts()
    {
        FileSystemTrust.RejectLinksInExistingPath(WidgetDraftsFolder);
        if (!Directory.Exists(WidgetDraftsFolder)) yield break;
        foreach (var path in Directory.EnumerateFiles(WidgetDraftsFolder,"*.json")) {
            FileSystemTrust.RejectLinksInExistingPath(path);
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            yield return document.RootElement.Clone();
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
            saved.GetProperty("text").GetString() == row.GetProperty("text").GetString() &&
            saved.GetProperty("date").GetString() == row.GetProperty("date").GetString() &&
            saved.GetProperty("category").GetString() == row.GetProperty("category").GetString() &&
            saved.GetProperty("labels").EnumerateArray().Select(x => x.GetString()).ToHashSet()
                .SetEquals(row.GetProperty("labels").EnumerateArray().Select(x => x.GetString()));
    }

    private async Task<JsonElement> SubmitWidgetNoteAsync(Guid id, JsonElement input)
    {
        var row = JsonSerializer.SerializeToElement(new { id, version=1, created_at=DateTimeOffset.UtcNow,
            date=input.GetProperty("date"), category=input.GetProperty("category"), text=input.GetProperty("text"),labels=input.GetProperty("labels") });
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
        if (category == null) projection["widgetNotesForReview"] = WidgetDrafts().Count();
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
