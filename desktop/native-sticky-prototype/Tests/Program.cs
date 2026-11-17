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
