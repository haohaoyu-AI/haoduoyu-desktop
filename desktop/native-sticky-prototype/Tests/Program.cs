using System.Text.Json;
using Haoduoyu.NativeSticky;

var date = new DateOnly(2026, 11, 11);
const string id = "81000000-0000-4000-8000-000000000001";
var passed = 0;
void Check(bool condition, string label) { if (!condition) throw new Exception(label); passed++; Console.WriteLine("PASS " + label); }
async Task Reject<T>(Func<Task> run, string label) where T : Exception
{
    try { await run(); } catch (T) { Check(true, label); return; }
    throw new Exception("Expected rejection: " + label);
}
JsonElement Row(string rowId = id, string text = "合成待办", bool completed = false, long version = 7,
    string rowDate = "2026-11-11", string? deleted = null) => JsonSerializer.SerializeToElement(new {
        id = rowId, date = rowDate, text, completed, version, deleted_at = deleted,
        note = "保留已有备注", template_id = "82000000-0000-4000-8000-000000000001",
        future_extra_field = new { keep = true }
    });
JsonElement Day(params JsonElement[] rows) => JsonSerializer.SerializeToElement(new { date = "2026-11-11", today = "2026-11-11", items = rows });

var transport = new ScriptedTransport((_, _, _) => Day(Row()));
var client = new LocalTodoClient(transport);
var day = await client.ReadAsync(date);
Check(transport.Calls.Single() is { Path: "/todos?date=2026-11-11", Method: "GET", Body: null }, "read uses existing dated local API");
Check(day.Items[0].Original.GetProperty("future_extra_field").GetProperty("keep").GetBoolean() &&
    day.Items[0].Note == "保留已有备注", "read preserves metadata without changing its schema");
transport.Handler = (_, _, body) => Row(body!.Value.GetProperty("id").GetString()!, body.Value.GetProperty("text").GetString()!, version: 1);
await client.CreateAsync(date, "  新的合成待办  ");
var created = transport.Calls.Last();
Check(created.Path == "/todos" && created.Method == "POST" &&
    created.Body!.Value.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "date", "id", "text" }) &&
    created.Body.Value.GetProperty("text").GetString() == "新的合成待办", "create sends only existing id/date/text fields");
transport.Handler = (_, _, _) => Row(completed: true, version: 8);
var completedRow = await client.SetCompletedAsync(day.Items[0], true);
var patch = transport.Calls.Last();
Check(patch.Path == "/todos/" + id && patch.Method == "PATCH" &&
    patch.Body!.Value.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "completed", "version" }) &&
    patch.Body.Value.GetProperty("version").GetInt64() == 7 && completedRow.Version == 8,
    "toggle is a versioned partial update without overwriting notes or metadata");

var safeCalls = transport.Calls.Count;
foreach (var invalid in new[] { " ", new string('x', 501), "bad\u0000text", "unpaired\ud800" })
    await Reject<ArgumentException>(() => client.CreateAsync(date, invalid), "invalid text rejected before transport");
Check(transport.Calls.Count == safeCalls, "invalid requests never reach storage adapter");
Check(LocalTodoClient.ValidateText("\ufeff  合成待办  \ufeff") == "合成待办", "BOM trimming matches existing JavaScript API");
Check(LocalTodoClient.ValidateText("\u0085") == "\u0085", "Unicode NEL is not silently removed from user text");
transport.Handler = (_, _, _) => throw new LocalTodoApiException("VERSION_CONFLICT", true);
await Reject<LocalTodoApiException>(() => client.SetCompletedAsync(day.Items[0], true), "stale version remains a conflict");
Check(!client.WriteOutcomeUnknown && !day.Items[0].Completed, "confirmed rejected mutation does not alter prior row");

var unknown = new ScriptedTransport((_, _, _) => throw new TimeoutException());
var uncertainClient = new LocalTodoClient(unknown);
await Reject<LocalTodoApiException>(() => uncertainClient.CreateAsync(date, "保留草稿"), "timeout is treated as unknown outcome");
await Reject<LocalTodoApiException>(() => uncertainClient.CreateAsync(date, "保留草稿"), "unknown outcome blocks blind retry");
Check(unknown.Calls.Count == 1 && uncertainClient.WriteOutcomeUnknown, "unknown create sends only one request");

// A write that never left the widget, or that the local API refused, wrote nothing: say so and keep writing.
foreach (var code in new[] { "NOT_SENT", "NOTES_TODAY_ONLY", "NOTES_LIMIT", "NOT_FOUND" })
{
    var refusing = new ScriptedTransport((_, _, _) => throw new LocalTodoApiException(code, true));
    var refusedClient = new LocalTodoClient(refusing);
    await Reject<LocalTodoApiException>(() => refusedClient.CreateNoteAsync(date, "记一下", "life", Array.Empty<string>()), code + " is reported");
    Check(!refusedClient.WriteOutcomeUnknown, code + " does not block later writes");
    refusing.Handler = (_, _, body) => Row(body!.Value.GetProperty("id").GetString()!, body.Value.GetProperty("text").GetString()!, version: 1);
    await refusedClient.CreateAsync(date, "再写一次");
    Check(refusing.Calls.Count == 2, code + " is followed by a write that goes through");
}
// The widget then reloads the Beijing day it moved to; answer for whatever day is asked.
var lateNote = new ScriptedTransport((path, method, _) => method == "GET" ? JsonSerializer.SerializeToElement(new {
    date = path[^10..], today = path[^10..], items = new[] { Row(rowDate: path[^10..]) } })
    : throw new LocalTodoApiException("NOTES_TODAY_ONLY", true));
var lateModel = new StickyViewModel(new LocalTodoClient(lateNote), date);
await lateModel.RefreshAsync(); lateModel.Draft = "零点刚过";
await lateModel.AddNoteAsync("life", []);
Check(lateModel.Draft == "零点刚过" && lateModel.CanInteract && lateModel.Status.Contains("日期刚变", StringComparison.Ordinal),
    "a note refused for a past day keeps its draft, says why and keeps the widget writable");

var switched = new ScriptedTransport((_, _, _) => Day(Row()));
var pinned = new LocalTodoClient(switched); switched.WorkspaceToken = "different-profile-same-owner";
await Reject<LocalTodoApiException>(() => pinned.ReadAsync(date), "changed workspace rejected before read");
Check(switched.Calls.Count == 0, "workspace change cannot query another profile");
var switchedWrite = new ScriptedTransport((_, _, _) => Row());
var writing = new LocalTodoClient(switchedWrite);
switchedWrite.Handler = (_, _, body) => { switchedWrite.WorkspaceToken = "new-profile"; return Row(body!.Value.GetProperty("id").GetString()!, version: 1); };
await Reject<LocalTodoApiException>(() => writing.CreateAsync(date, "合成待办"), "workspace switch after mutation cannot claim success");
Check(writing.WriteOutcomeUnknown, "post-write workspace switch blocks retries");

foreach (var bad in new[] { Day(Row(), Row()), Day(Row(rowDate: "2026-11-12")), Day(Row(deleted: "2026-11-11T00:00:00Z")) })
    await Reject<InvalidDataException>(() => new LocalTodoClient(new ScriptedTransport((_, _, _) => bad)).ReadAsync(date), "invalid read projection rejected");

var uiTransport = new ScriptedTransport((_, _, _) => Day(Row()));
var model = new StickyViewModel(new LocalTodoClient(uiTransport), date);
Check(!model.CanWrite, "unloaded view cannot write");
await model.RefreshAsync(); model.Draft = "保留输入";
Check(!model.TryClose(), "unsubmitted input prevents silent close");
uiTransport.Handler = (_, _, _) => throw new LocalTodoApiException("VERSION_CONFLICT", true);
await model.AddAsync();
Check(model.Draft == "保留输入" && model.PendingCount == 1, "failed create retains draft and original list");
await model.CompleteAsync(model.VisibleItems[0], true);
Check(model.PendingCount == 1 && model.CompletedCount == 0, "failed checkbox write is not shown as completed");
uiTransport.Handler = (_, _, body) => Row(body!.Value.GetProperty("id").GetString()!, "保留输入", version: 1);
await model.AddAsync();
Check(model.Draft.Length == 0 && model.PendingCount == 2 && model.TryClose(), "only confirmed create clears its matching draft");
model.ShowCompleted = true;
Check(model.VisibleItems.Count == 0, "two-state filter does not invent pending/cancelled/category semantics");
model.ShowCompleted = false;
uiTransport.Handler = (_, _, _) => throw new TimeoutException();
await model.CompleteAsync(model.VisibleItems[0], true);
Check(model.Draft.Length == 0 && !model.TryClose() && !model.CanWrite && model.Status.Contains("保存结果尚未确认", StringComparison.Ordinal),
    "unknown checkbox outcome blocks close even without a draft and disables writes");
uiTransport.Handler = (_, _, _) => Day(Row());
await model.RefreshAsync();
Check(!model.TryClose() && !model.CanWrite, "refresh alone cannot clear unknown mutation or authorize close");

JsonElement Receipt(string note, long version) => JsonSerializer.SerializeToElement(new {
    id, date = "2026-11-11", text = "合成待办", completed = false, version, deleted_at = (string?)null, note });

// +1 reuses the website's note tally (todoCountChange) through the shared local API.
var counting = new ScriptedTransport((_, _, _) => Day(Row()));
var countClient = new LocalTodoClient(counting);
var countedRow = (await countClient.ReadAsync(date)).Items[0] with { Note = "2/∞ 次 · 读书" };
Check(countedRow.Counted && countedRow.CanCount, "open tally shows +1");
Check((countedRow with { Note = "5/5 次" }).Counted && !(countedRow with { Note = "5/5 次" }).CanCount, "full tally shows its count without +1");
Check(!(countedRow with { Note = "保留已有备注" }).Counted && !(countedRow with { Note = null }).CanCount, "plain notes are not tallies");
counting.Handler = (_, _, _) => Receipt("3/∞ 次 · 读书", 8);
var countedReceipt = await countClient.IncrementAsync(countedRow);
var countCall = counting.Calls.Last();
Check(countCall.Path == "/todos/" + id + "/count" && countCall.Method == "POST" &&
    countCall.Body!.Value.EnumerateObject().Select(p => p.Name).SequenceEqual(new[] { "version" }) &&
    countCall.Body.Value.GetProperty("version").GetInt64() == 7 && countedReceipt.Note == "3/∞ 次 · 读书",
    "+1 sends only the version it read and accepts the next version");
counting.Handler = (_, _, _) => throw new LocalTodoApiException("VERSION_CONFLICT", true);
await Reject<LocalTodoApiException>(() => countClient.IncrementAsync(countedRow), "stale +1 is a conflict");
Check(!countClient.WriteOutcomeUnknown, "a confirmed +1 conflict does not block later writes");

// Quick notes use only the website's existing note fields; the built-in category label leads.
var noting = new ScriptedTransport((path, _, body) => JsonSerializer.SerializeToElement(new {
    id = path["/note-entries/".Length..], version = 1, text = body!.Value.GetProperty("text").GetString(),
    category = body.Value.GetProperty("category").GetString() }));
await new LocalTodoClient(noting).CreateNoteAsync(date, "  合成碎碎念  ", "work", ["想法池", "工作"]);
var put = noting.Calls.Single();
var noteBody = put.Body!.Value;
Check(put.Method == "PUT" && put.Path == "/note-entries/" + noteBody.GetProperty("save_id").GetString() &&
    noteBody.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "category", "date", "labels", "save_id", "text", "version" }) &&
    noteBody.GetProperty("version").GetInt32() == 0 && noteBody.GetProperty("date").GetString() == "2026-11-11" &&
    noteBody.GetProperty("category").GetString() == "work" && noteBody.GetProperty("text").GetString() == "合成碎碎念" &&
    noteBody.GetProperty("labels").EnumerateArray().Select(label => label.GetString()).SequenceEqual(new[] { "工作", "想法池" }),
    "note create sends version 0, today's date, category and de-duplicated labels");
var labelling = new ScriptedTransport((_, _, _) => JsonSerializer.SerializeToElement(new {
    labels = new[] { new { name = "想法池" }, new { name = "散步" } }, archived_labels = new[] { new { name = "散步" } } }));
Check((await new LocalTodoClient(labelling).AvailableLabelsAsync()).SequenceEqual(new[] { "想法池" }), "archived labels are not offered");

var noteModel = new StickyViewModel(new LocalTodoClient(new ScriptedTransport((path, method, body) => method == "GET" ? Day(Row()) :
    JsonSerializer.SerializeToElement(new { id = path["/note-entries/".Length..], version = 1,
        text = body!.Value.GetProperty("text").GetString(), category = "life" }))), date);
await noteModel.RefreshAsync(); noteModel.Draft = "散步时想到的";
await noteModel.AddNoteAsync("life", []);
Check(noteModel.Draft.Length == 0 && noteModel.PendingCount == 1 && noteModel.Status.Contains("碎碎念已存到本机", StringComparison.Ordinal),
    "saved note clears its draft, shows a light hint and leaves todos untouched");

// A click during a background refresh waits for it and then acts on the newest version of the row.
StickyViewModel.CompletionPause = TimeSpan.Zero;
var gate = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
var queued = new GatedTransport(Day(Row()));
var queuedModel = new StickyViewModel(new LocalTodoClient(queued), date);
await queuedModel.RefreshAsync();
var seenRow = queuedModel.VisibleItems[0];
queued.NextRead = gate.Task;
var refreshing = queuedModel.RefreshAsync();
Check(queuedModel.Busy && queuedModel.CanInteract && !queuedModel.CanWrite, "rows stay usable while a refresh runs");
Check(!queuedModel.Writing && queuedModel.TryClose(), "a background refresh never blocks closing");
var click = queuedModel.CompleteAsync(seenRow, true);
gate.SetResult(Day(Row(version: 9)));
await refreshing; await click;
var patched = queued.Calls.Last();
Check(patched.Method == "PATCH" && patched.Body!.Value.GetProperty("version").GetInt64() == 9 &&
    queuedModel.CompletedCount == 1 && queuedModel.PendingCount == 0, "queued completion is applied to the refreshed version");

// A click that gives up waiting (about 5 s) says so, and the refresh it waited for does not wipe that hint.
var slowGate = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
var slowTransport = new GatedTransport(Day(Row()));
var slowModel = new StickyViewModel(new LocalTodoClient(slowTransport), date);
await slowModel.RefreshAsync();
var slowRow = slowModel.VisibleItems[0];
slowTransport.NextRead = slowGate.Task;
var slowRefresh = slowModel.RefreshAsync();
await slowModel.CompleteAsync(slowRow, true);
slowGate.SetResult(Day(Row()));
await slowRefresh;
Check(slowModel.Status.Contains("请再点一次", StringComparison.Ordinal) && slowModel.PendingCount == 1 &&
    !slowTransport.Calls.Any(call => call.Method == "PATCH"), "a click that gave up waiting keeps its hint after the refresh ends");

for (var mask = 0; mask < 16; mask++)
{
    var supported = (mask & 1) != 0; var highContrast = (mask & 2) != 0;
    var composition = (mask & 4) != 0; var allowed = (mask & 8) != 0;
    Check(BackdropPolicy.CanRequestAcrylic(supported, highContrast, composition, allowed) ==
        (supported && !highContrast && composition && allowed), "backdrop fallback combination " + mask);
}
Console.WriteLine($"PASS native sticky contract checks={passed}; synthetic transport only, no GUI/persistence/network");

internal sealed class ScriptedTransport(Func<string, string, JsonElement?, JsonElement> handler) : ILocalTodoTransport
{
    public string WorkspaceToken { get; set; } = "synthetic-profile:local-owner";
    public Func<string, string, JsonElement?, JsonElement> Handler { get; set; } = handler;
    public List<(string Path, string Method, JsonElement? Body)> Calls { get; } = [];
    public Task<JsonElement> CallAsync(string path, string method, JsonElement? body, CancellationToken cancellation)
    {
        Calls.Add((path, method, body));
        return Task.FromResult(Handler(path, method, body));
    }
}

internal sealed class GatedTransport(JsonElement first) : ILocalTodoTransport
{
    public string WorkspaceToken => "synthetic-profile:local-owner";
    public Task<JsonElement>? NextRead { get; set; }
    public List<(string Path, string Method, JsonElement? Body)> Calls { get; } = [];
    public Task<JsonElement> CallAsync(string path, string method, JsonElement? body, CancellationToken cancellation)
    {
        Calls.Add((path, method, body));
        if (method == "GET")
        {
            var read = NextRead ?? Task.FromResult(first);
            NextRead = null;
            return read;
        }
        var version = body!.Value.GetProperty("version").GetInt64();
        return Task.FromResult(JsonSerializer.SerializeToElement(new {
            id = path["/todos/".Length..], date = "2026-11-11", text = "合成待办", completed = true,
            version = version + 1, deleted_at = (string?)null, note = "保留已有备注" }));
    }
}
