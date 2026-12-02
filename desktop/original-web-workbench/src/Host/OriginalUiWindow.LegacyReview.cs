#if DESKTOP_PRODUCTION
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private sealed record LegacyEntry(string Store, JsonElement Row)
    {
        internal JsonElement Value => Row.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Object ? value : Row;
        public override string ToString()
        {
            var value = Value;
            foreach (var key in new[] {"text", "title", "body", "key"}) {
                if (value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String)
                    return Store + " · " + string.Concat(field.GetString()!.Take(90));
            }
            return Store + " · " + Row.GetProperty("key");
        }
    }
    private IEnumerable<LegacyEntry> LegacyEntries(string store)
    {
        var path = Path.Combine(LegacyFolder, store + ".jsonl");
        if (!File.Exists(path)) yield break;
        foreach (var line in File.ReadLines(path)) {
            using var doc = JsonDocument.Parse(line);
            yield return new LegacyEntry(store,doc.RootElement.Clone());
        }
    }

    private readonly SemaphoreSlim legacyWriter = new(1,1);
    private async Task<string?> CurrentWebsiteScope()
    {
        if (!websiteReady || !IsWebsite(Core.Source)) return null;
        var response=await Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",JsonSerializer.Serialize(new {
            expression="""
                (async()=>{
                  if (location.origin!=='https://haoduoyu.xyz'||!window.haoduoyuDesktop||!navigator.onLine) return null;
                  const r=await fetch('/api/v1/workbench-snapshot/scope',{cache:'no-store',redirect:'error',signal:AbortSignal.timeout(8000)});
                  if(!r.ok)return null;
                  const data=(await r.json()).data;
                  return data?.scope_only===true&&data?.complete===true&&/^[0-9a-f]{64}$/.test(data.scope_id)?data.scope_id:null;
                })()
                """,awaitPromise=true,returnByValue=true}));
        using var doc=JsonDocument.Parse(response);
        return doc.RootElement.GetProperty("result").TryGetProperty("value",out var value) && value.ValueKind==JsonValueKind.String ?
            value.GetString():null;
    }

    private async Task CarryPendingTodosAsync()
    {
        if (legacyWarning != null || !File.Exists(Path.Combine(LegacyFolder,"outbox.jsonl"))) return;
        try {
            var scope=await CurrentWebsiteScope();
            if (scope==null)return;
            foreach (var entry in LegacyEntries("outbox")) {
                if (surfaceClosed || flushingClose || !websiteReady)return;
                if (entry.Row.TryGetProperty("protocol",out var protocol) && protocol.GetString()=="desktop-auto-todos-v1")
                    await TransferLegacyTodo(entry.Row,scope);
            }
        } catch(Exception) { /* Uncertain outcomes remain in the durable ledger and the native review. */ }
    }

    private async Task<string> TransferLegacyTodo(JsonElement row,string? scopeHint=null)
    {
        await legacyWriter.WaitAsync();
        try { return await TransferLegacyTodoOnce(row,scopeHint); }
        finally {legacyWriter.Release();}
    }

    private async Task<string> TransferLegacyTodoOnce(JsonElement row,string? scopeHint)
    {
        if (!websiteReady) return "请先联网打开网站。";
        if (!row.TryGetProperty("protocol", out var protocol) || protocol.GetString() != "desktop-auto-todos-v1" ||
            !row.TryGetProperty("operation", out var op) || !op.TryGetProperty("body", out var body) ||
            !row.TryGetProperty("scope", out var owner) || owner.GetString() is not {Length:64} scope ||
            row.GetProperty("status").GetString() != "pending" || row.GetProperty("attempted").GetBoolean())
            return "原状态需要人工核对，已保留本机原文与回执。";
        if ((scopeHint ?? await CurrentWebsiteScope()) != scope) return "尚未核实同一网站工作区，原操作保留在本机。";
        var id = op.GetProperty("id").GetGuid();
        if (LegacyEntries("conflicts").Any(entry => entry.Row.TryGetProperty("id", out var conflict) && conflict.ToString()==id.ToString()))
            return "这条记录有冲突，请在本机旧记录中核对双方原文。";
        var create = op.GetProperty("method").GetString()=="POST" && op.GetProperty("path").GetString()=="/todos";
        var complete = op.GetProperty("method").GetString()=="PATCH" && op.GetProperty("path").GetString()=="/todos/"+id &&
            body.TryGetProperty("completed", out _);
        if (!create && !complete) return "此类旧操作保留在本机，可查看原文。";
        var version = complete ? body.GetProperty("version").GetInt64() : 0;
        var key = id + "-" + version;
        var folder = Path.Combine(Path.GetDirectoryName(profileDirectory)!,"旧资料交接回执");
        Directory.CreateDirectory(folder);
        var sent = Path.Combine(folder,key+".pending");
        var done = Path.Combine(folder,key+".json");
        if (File.Exists(done)) return "已交给网站页面。";
        if (create && (body.GetProperty("id").GetGuid()!=id || body.EnumerateObject().Count()!=3)) return "原始创建记录需要核对。";
        // A lost acknowledgment can be resolved by an exact read; it must never trigger a blind replay.
        var date=create ? body.GetProperty("date").GetString() : LegacyEntries("entities")
            .FirstOrDefault(entry=>entry.Row.TryGetProperty("id",out var field) && field.ToString()==id.ToString() &&
                entry.Row.TryGetProperty("kind",out var kind) && kind.ToString()=="todo")?.Value.GetProperty("date").GetString();
        if(date==null)return "缺少原日期，保留本机旧记录。";
        var day=await WebsiteCallAsync("readTodos",date);
        var existing=day.GetProperty("items").EnumerateArray().FirstOrDefault(item=>item.GetProperty("id").GetString()==id.ToString());
        JsonElement result;
        if(existing.ValueKind!=JsonValueKind.Undefined && (create ||
            existing.GetProperty("version").GetInt64()==version+1 && existing.GetProperty("completed").GetBoolean()==body.GetProperty("completed").GetBoolean())) {
            if(await CurrentWebsiteScope()!=scope)return "工作区已变化，保留原记录。";
            result=existing;
        }
        else {
            if (File.Exists(sent)) return "上次交接结果待核对，原记录保留。";
            if (!create && (existing.ValueKind==JsonValueKind.Undefined || existing.GetProperty("version").GetInt64()!=version))
                return "网站版本已变化，请核对原文。";
            using (var stream = new FileStream(sent, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                JsonSerializer.Serialize(stream,op);
                stream.Flush(true);
            }
            result = create
                ? await WebsiteCallAsync("createTodo", new { id, text=body.GetProperty("text"), date, expectedScope=scope })
                : await WebsiteCallAsync("setCompleted", new { id, completed=body.GetProperty("completed"), version, expectedScope=scope });
        }
        if (result.GetProperty("id").GetGuid()!=id || (create ?
            result.GetProperty("text").ToString()!=body.GetProperty("text").ToString() || result.GetProperty("date").ToString()!=body.GetProperty("date").ToString() :
            result.GetProperty("completed").GetBoolean()!=body.GetProperty("completed").GetBoolean() || result.GetProperty("version").GetInt64()!=version+1))
            return "回执不一致，原记录保留在本机。";
        await File.WriteAllTextAsync(done+".tmp",result.GetRawText());
        File.Move(done+".tmp",done);
        return "已交给网站页面。";
    }

    private void ShowLegacyReview()
    {
        var panel=new DockPanel {Margin=new Thickness(14)};
        var picker=new ComboBox {ItemsSource=new[]{"outbox","conflicts","entities","meta"}, Margin=new Thickness(0,0,0,6)};
        DockPanel.SetDock(picker,Dock.Top);panel.Children.Add(picker);
        var status=new TextBlock {Text="往日碎碎念保留原日期和文字。勾选状态、冲突和未知回执可在下方核对。",TextWrapping=TextWrapping.Wrap};
        DockPanel.SetDock(status,Dock.Bottom);panel.Children.Add(status);
        var send=new Button {Content="交接所选待办操作", IsEnabled=false};
        DockPanel.SetDock(send,Dock.Bottom);panel.Children.Add(send);
        var detail=new TextBox {IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Height=175,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        DockPanel.SetDock(detail,Dock.Bottom);panel.Children.Add(detail);
        var rows=new ListBox();panel.Children.Add(rows);
        picker.SelectionChanged+=(_,_)=> { if (picker.SelectedItem is string store) rows.ItemsSource=LegacyEntries(store).ToList(); };
        rows.SelectionChanged+=(_,_)=> {
            var entry=rows.SelectedItem as LegacyEntry;
            detail.Text=entry==null ? "" : JsonSerializer.Serialize(entry.Row,new JsonSerializerOptions {
                WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
            send.IsEnabled=entry?.Store=="outbox";
        };
        send.Click+=async (_,_)=> {
            if(rows.SelectedItem is not LegacyEntry entry)return;
            send.IsEnabled=false;
            try {status.Text=await TransferLegacyTodo(entry.Row);}
            catch(Exception e){status.Text="原文与交接状态已保留。"+e.Message;}
            finally {send.IsEnabled=true;}
        };
        picker.SelectedIndex=0;
        new Window {Owner=this,Title="本机旧记录",Width=680,Height=500,Content=panel,WindowStartupLocation=WindowStartupLocation.CenterOwner}.ShowDialog();
    }
}
#endif
