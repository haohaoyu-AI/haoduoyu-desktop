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
    string rowDate = "2026-11-11", string? deleted = null, string note = "保留已有备注") => JsonSerializer.SerializeToElement(new {
        id = rowId, date = rowDate, text, completed, version, deleted_at = deleted,
        note, template_id = "82000000-0000-4000-8000-000000000001",
        future_extra_field = new { keep = true }
    });
JsonElement Day(params JsonElement[] rows) => JsonSerializer.SerializeToElement(new { date = "2026-11-11", today = "2026-11-11", items = rows });

var start = new DateTimeOffset(2026, 12, 3, 15, 58, 0, TimeSpan.Zero);
var focus = new FocusSession();
Check(focus.Minutes == 30 && focus.Sound && focus.Adjust(1).Minutes == 35 && focus.Adjust(-1).Minutes == 25, "focus defaults and five-minute steps");
Check((focus with { Minutes = 5 }).Adjust(-1).Minutes == 5 && (focus with { Minutes = 240 }).Adjust(1).Minutes == 240, "focus duration bounds");
focus = (focus with { Minutes = 5, Sound = false }).Start(start);
Check(focus.Adjust(1) == focus && focus.Start(start.AddMinutes(1)) == focus, "running duration is fixed");
focus = focus.Pause(start.AddMinutes(1));
Check(focus.Today(start.AddMinutes(3)) == TimeSpan.Zero && focus.Left(start.AddMinutes(3)) == TimeSpan.FromMinutes(4), "paused clock across Beijing midnight");
focus = JsonSerializer.Deserialize<FocusSession>(JsonSerializer.Serialize(focus))!.Resume(start.AddMinutes(3));
Check(!focus.Sound && focus.Expired(start.AddHours(1)), "restored session and silent setting");
focus = focus.End(start.AddHours(1));
Check(!focus.Active && !focus.Expired(start.AddHours(1)) && focus.Today(start.AddHours(1)) == TimeSpan.FromMinutes(4), "late tick banks only remaining duration once");
focus = focus.Start(start.AddHours(1)).End(start.AddHours(1).AddSeconds(12));
Check(focus.Today(start.AddHours(2)) == TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(12), "manual end banks partial duration");
var crossing = new FocusSession(Minutes: 5).Start(start).End(start.AddMinutes(8));
Check(crossing.Today(start.AddMinutes(8)) == TimeSpan.FromMinutes(3) && crossing.Today(start.AddDays(2)) == TimeSpan.Zero, "split running time at Beijing midnight");
var noon = start.AddHours(-10);
var again = new FocusSession(Minutes: 30).Start(noon).End(noon.AddMinutes(30)).Again(noon.AddMinutes(31));
Check(again.Minutes == 30 && again.Planned == 5 && again.Left(noon.AddMinutes(33)) == TimeSpan.FromMinutes(3), "five more minutes keeps the chosen duration");
Check(again.Again(noon.AddMinutes(32)) == again && again.Expired(noon.AddMinutes(36)), "five more minutes runs once and expires");
Check(again.End(noon.AddMinutes(36)).Today(noon.AddMinutes(36)) == TimeSpan.FromMinutes(35), "five more minutes adds to today's total");
var clock = new ShiftedClock { Wall = noon };
var timeline = new FocusTimeline();
var timed = new FocusSession().Start(clock.Wall);
timeline.Begin(clock);
FocusSession Snapshot(FocusSession state) => timeline.Snapshot(state, clock, clock.Wall);
clock.Run(TimeSpan.FromMinutes(10));
clock.Wall += TimeSpan.FromDays(1);
Check(Snapshot(timed).Left(clock.Wall) == TimeSpan.FromMinutes(20) && !Snapshot(timed).Expired(clock.Wall), "moving the system clock forward does not expire focus");
clock.Run(TimeSpan.FromMinutes(5));
clock.Wall -= TimeSpan.FromDays(2);
var paused = Snapshot(timed).Pause(clock.Wall);
Check(paused.Remaining == TimeSpan.FromMinutes(15) && paused.Today(clock.Wall) == TimeSpan.FromMinutes(15)
    && paused.Today(noon) == TimeSpan.Zero, "moving the clock back keeps focused time on the current Beijing day");
var resumed = paused.Resume(clock.Wall);
timeline.Begin(clock);
clock.Run(TimeSpan.FromMinutes(15));
Check(Snapshot(resumed).Expired(clock.Wall), "resumed focus expires after its monotonic remainder");
clock.Wall = noon.AddMinutes(4);
timeline.Restore(timed, clock);
Check(Snapshot(timed).Left(clock.Wall) == TimeSpan.FromMinutes(26), "restart recovers elapsed time from disk");
var legacy = JsonSerializer.Deserialize<FocusSession>("{\"Minutes\":45,\"Remaining\":\"00:10:00\"}")!;
Check(legacy.Length == 0 && legacy.Planned == 45, "sessions saved before Length keep their duration");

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
await lateModel.RefreshAsync(); lateModel.NotesTab = true; lateModel.Draft = "零点刚过";
await lateModel.AddNoteAsync();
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
await model.CompleteAsync(model.PendingItems[0], true);
Check(model.PendingCount == 1 && model.CompletedCount == 0, "failed checkbox write is not shown as completed");
uiTransport.Handler = (_, _, body) => Row(body!.Value.GetProperty("id").GetString()!, "保留输入", version: 1);
await model.AddAsync();
Check(model.Draft.Length == 0 && model.PendingCount == 2 && model.TryClose(), "only confirmed create clears its matching draft");
Check(model.CompletedItems.Count == 0 && model.PendingItems.Count == 2 && !model.HasCompleted,
    "two-state split does not invent pending/cancelled/category semantics");
uiTransport.Handler = (_, _, _) => throw new TimeoutException();
await model.CompleteAsync(model.PendingItems[0], true);
Check(model.Draft.Length == 0 && !model.TryClose() && !model.CanWrite && model.Status.Contains("保存结果尚未确认", StringComparison.Ordinal),
    "unknown checkbox outcome blocks close even without a draft and disables writes");
uiTransport.Handler = (_, _, _) => Day(Row());
await model.RefreshAsync();
Check(model.Notice == WidgetNotice.Problem && model.Status == StickyViewModel.UnknownHint,
    "a refresh keeps the unknown-outcome icon until the owner checks the main window");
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
await noteModel.RefreshAsync(); noteModel.NotesTab = true; noteModel.Draft = "散步时想到的";
await noteModel.AddNoteAsync();
Check(noteModel.Draft.Length == 0 && noteModel.PendingCount == 1 && noteModel.Status.Length == 0 && noteModel.Notice == WidgetNotice.None &&
    noteModel.Notes.Single().Text == "散步时想到的" && noteModel.NoteCount == 1,
    "saved note clears its draft, joins today's list without any hint text and leaves todos untouched");

// A click during a background refresh waits for it and then acts on the newest version of the row.
StickyViewModel.CompletionPause = TimeSpan.Zero;
var gate = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
var queued = new GatedTransport(Day(Row()));
var queuedModel = new StickyViewModel(new LocalTodoClient(queued), date);
await queuedModel.RefreshAsync();
var seenRow = queuedModel.PendingItems[0];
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
var slowRow = slowModel.PendingItems[0];
slowTransport.NextRead = slowGate.Task;
var slowRefresh = slowModel.RefreshAsync();
await slowModel.CompleteAsync(slowRow, true);
slowGate.SetResult(Day(Row()));
await slowRefresh;
Check(slowModel.Status.Contains("请再点一次", StringComparison.Ordinal) && slowModel.PendingCount == 1 &&
    !slowTransport.Calls.Any(call => call.Method == "PATCH"), "a click that gave up waiting keeps its hint after the refresh ends");

// An unknown write outcome outranks the hint of a click that gave up waiting behind that write.
var hanging = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
var hangingTransport = new HangingWriteTransport(Day(Row()), hanging.Task);
var hangingModel = new StickyViewModel(new LocalTodoClient(hangingTransport), date);
await hangingModel.RefreshAsync();
var hangingRow = hangingModel.PendingItems[0];
var firstClick = hangingModel.CompleteAsync(hangingRow, true);
await hangingModel.IncrementAsync(hangingRow); // waits about 5 s behind the hanging write, then gives up
Check(hangingModel.Status.Contains("请再点一次", StringComparison.Ordinal), "the waiting click says it gave up");
hanging.SetException(new TimeoutException());
await firstClick;
Check(hangingModel.Status == StickyViewModel.UnknownHint && hangingModel.Notice == WidgetNotice.Problem && !hangingModel.CanWrite,
    "WRITE_OUTCOME_UNKNOWN is not overwritten by a deferred busy hint");

// Today's 碎碎念: both categories, oldest first, Beijing time, through the same local API.
JsonElement Notes(string category, params object[] entries) => JsonSerializer.SerializeToElement(new { date = "2026-11-11", category, labels_version = 3, entries, can_edit = true });
object Note(string noteId, string category, string text, string created, string? deleted = null) =>
    new { id = noteId, category, date = "2026-11-11", text, version = 1, created_at = created, deleted_at = deleted, labels = new[] { category == "work" ? "工作" : "生活" } };
const string N1 = "83000000-0000-4000-8000-000000000001", N2 = "83000000-0000-4000-8000-000000000002", N3 = "83000000-0000-4000-8000-000000000003";
var notesTransport = new ScriptedTransport((path, _, _) => path switch {
    "/note-entries?date=2026-11-11&category=life" => Notes("life", Note(N1, "life", "早上的碎碎念", "2026-11-11T00:42:00.000Z"),
        Note(N3, "life", "删掉的", "2026-11-11T02:00:00.000Z", "2026-11-11T03:00:00.000Z")),
    "/note-entries?date=2026-11-11&category=work" => Notes("work", Note(N2, "work", "选题会", "2026-11-10T23:15:00.000Z")),
    _ => Day(Row(note: "2/∞ 次 · 读书"), Row("81000000-0000-4000-8000-000000000002", "做完的", completed: true), Row("81000000-0000-4000-8000-000000000003", "满了", note: "3/3 次"))
});
var listed = await new LocalTodoClient(notesTransport).ReadNotesAsync(date);
Check(notesTransport.Calls.Select(call => (call.Path, call.Method, call.Body is null)).SequenceEqual(new[] {
        ("/note-entries?date=2026-11-11&category=life", "GET", true), ("/note-entries?date=2026-11-11&category=work", "GET", true) }),
    "notes are read once per category with today's date and no body");
Check(listed.Select(note => (note.Text, note.Time, note.Work)).SequenceEqual(new[] { ("选题会", "07:15", true), ("早上的碎碎念", "08:42", false) }),
    "notes from both categories are merged oldest first with Beijing time; deleted notes are left out");
await Reject<InvalidDataException>(() => new LocalTodoClient(new ScriptedTransport((path, _, _) => path.EndsWith("life", StringComparison.Ordinal)
    ? JsonSerializer.SerializeToElement(new { date = "2026-11-11", category = "life", entries = new[] { new { id = N1, category = "life", date = "2026-11-12", text = "错日", created_at = "2026-11-12T00:00:00Z" } } })
    : Notes("work"))).ReadNotesAsync(date), "a note from another day is rejected");

// Tabs, the completed fold, tallies and the capsule label.
var tabModel = new StickyViewModel(new LocalTodoClient(notesTransport), date);
await tabModel.RefreshAsync();
Check(tabModel.PendingCount == 2 && tabModel.CompletedCount == 1 && tabModel.NoteCount == 2 && tabModel.HasCompleted && !tabModel.CompletedExpanded,
    "the todo tab lists open rows; completed rows fold into one line, closed by default");
Check(tabModel.PendingItems[0].TallyLabel == "2/∞" && tabModel.PendingItems[0].CanCount && tabModel.PendingItems[1].TallyLabel == "3/3" &&
    !tabModel.PendingItems[1].CanCount && tabModel.PendingItems.All(row => row.Counted), "the count column shows the tally only; +1 only while it can count");
Check(tabModel.Placeholder == "待办…" && tabModel.CapsuleLabel == "11/11 · 2" && tabModel.DateLabel == "11月11日 周三", "box hint, capsule and date stay short");
tabModel.NotesTab = true;
Check(tabModel.Placeholder == "记一句…" && tabModel.Notes.Count == 2 && tabModel.CategoryLabel == "生活", "the 碎碎念 tab lists today's notes and starts in 生活");
tabModel.NoteWork = true; tabModel.CompletedExpanded = true;
Check(tabModel.CategoryLabel == "工作" && tabModel.CompletedExpanded, "one tap switches 生活/工作; the fold opens");
Check(new[] { tabModel.Placeholder, tabModel.CapsuleLabel, tabModel.CategoryLabel, tabModel.DateLabel }.All(text => text.Length <= 10),
    "the widget's own words stay a few characters long");

// The status icon: nothing by default, a cloud when offline, a warning for anything not saved.
Check(tabModel.Notice == WidgetNotice.None && tabModel.NoticeText.Length == 0, "no icon and no words when all is well");
tabModel.SetOffline(true);
Check(tabModel.Notice == WidgetNotice.Offline && tabModel.NoticeText == StickyViewModel.OfflineHint, "offline shows a small cloud, explained only on hover");
tabModel.SetOffline(true, "网络断开");
Check(tabModel.NoticeText == "网络断开", "the host can word the offline detail");
tabModel.Draft = "未保存的输入";
Check(!tabModel.TryClose() && tabModel.Notice == WidgetNotice.Problem, "a problem outranks offline");
tabModel.Draft = ""; tabModel.SetOffline(false);
var reviewModel = new StickyViewModel(new LocalTodoClient(new ScriptedTransport((_, _, _) => JsonSerializer.SerializeToElement(new {
    date = "2026-11-11", today = "2026-11-11", items = new[] { Row() }, widgetNotesForReview = 2 }))), date);
await reviewModel.RefreshAsync();
Check(reviewModel.Notice == WidgetNotice.Review && reviewModel.NoticeText == StickyViewModel.ReviewHint, "older widget notes show a review icon");

// Completing and reopening keeps the row where the owner saw it.
var orderTransport = new ScriptedTransport((_, method, body) => method == "GET"
    ? Day(Row(), Row("81000000-0000-4000-8000-000000000002", "第二件"), Row("81000000-0000-4000-8000-000000000003", "第三件"))
    : JsonSerializer.SerializeToElement(new { id, date = "2026-11-11", text = "合成待办", completed = body!.Value.GetProperty("completed").GetBoolean(),
        version = body.Value.GetProperty("version").GetInt64() + 1, deleted_at = (string?)null }));
var orderModel = new StickyViewModel(new LocalTodoClient(orderTransport), date);
await orderModel.RefreshAsync();
await orderModel.CompleteAsync(orderModel.PendingItems[0], true);
await orderModel.CompleteAsync(orderModel.CompletedItems[0], false);
Check(orderModel.PendingItems.Select(row => row.Text).SequenceEqual(new[] { "合成待办", "第二件", "第三件" }), "a reopened row returns to its place");

// "#标签": only existing labels, chosen from a short list, saved as labels and removed from the text.
Check(NoteTags.ActiveQuery("今天#散", 4) == (2, "散") && NoteTags.ActiveQuery("今天 #", 4) == (3, "") &&
    NoteTags.ActiveQuery("#散步 今天", 6) is null && NoteTags.ActiveQuery("没有标签", 4) is null && NoteTags.ActiveQuery("全角＃想", 4) == (2, "想"),
    "a tag query is the text after the nearest # before the caret, half- or full-width");
Check(NoteTags.Suggest("想", new[] { "灵感想法", "想法池", "散步", "想法", "想法池" }).SequenceEqual(new[] { "想法", "想法池", "灵感想法" }),
    "suggestions are existing labels only: prefix matches first, shorter first, no duplicates");
Check(NoteTags.Accept("今天#散", 2, 4, "散步") == ("今天#散步 ", 6) && NoteTags.Accept("#散 后文", 0, 2, "散步") == ("#散步 后文", 3),
    "picking a label completes it and puts the caret after it");
var known = new[] { "散步", "想法池", "想法" };
Check(NoteTags.Extract("#散步 今天走了很远 #想法池", known).Text == "今天走了很远" &&
    NoteTags.Extract("#散步 今天走了很远 #想法池", known).Labels.SequenceEqual(new[] { "散步", "想法池" }),
    "recognised tags become labels and leave the text, longest label first");
Check(NoteTags.Extract("记一下 #不存在 和 #想法池子", known).Text == "记一下 #不存在 和 #想法池子" &&
    NoteTags.Extract("记一下 #不存在 和 #想法池子", known).Labels.Length == 0, "unknown tags stay as typed and no label is invented");
Check(NoteTags.Extract("＃散步，晚风很舒服 #散步", known) is { Text: "，晚风很舒服", Labels: ["散步"] }, "full-width # and repeats are handled once");
var tagging = new ScriptedTransport((path, method, body) => path == "/note-entries/labels"
    ? JsonSerializer.SerializeToElement(new { labels = new[] { new { name = "散步" }, new { name = "想法池" }, new { name = "旧标签" } }, archived_labels = new[] { new { name = "旧标签" } } })
    : method == "GET" ? Day(Row())
    : JsonSerializer.SerializeToElement(new { id = path["/note-entries/".Length..], version = 1, text = body!.Value.GetProperty("text").GetString(),
        category = body.Value.GetProperty("category").GetString(), created_at = "2026-11-11T12:00:00.000Z" }));
var tagModel = new StickyViewModel(new LocalTodoClient(tagging), date);
await tagModel.RefreshAsync();
tagModel.NotesTab = true; tagModel.NoteWork = true; tagModel.Draft = "#散步 想到一个选题 #旧标签";
await tagModel.AddNoteAsync();
var tagged = tagging.Calls.Last(call => call.Method == "PUT").Body!.Value;
Check(tagged.GetProperty("text").GetString() == "想到一个选题 #旧标签" && tagged.GetProperty("category").GetString() == "work" &&
    tagged.GetProperty("labels").EnumerateArray().Select(label => label.GetString()).SequenceEqual(new[] { "工作", "散步" }) &&
    tagModel.Labels.SequenceEqual(new[] { "散步", "想法池" }) && tagModel.Notes.Single().Time == "20:00",
    "a note saves recognised #tags as labels after the category, never an archived one, and shows its Beijing time");

// Frequency sorting, multi-select chips, and creating new labels via #query.
var freq = new Dictionary<string, int>(StringComparer.Ordinal) { ["想法池"] = 5, ["散步"] = 2 };
Check(NoteTags.Suggest("", new[] { "读书", "散步", "想法池", "生活", "工作" }, freq, max: null).SequenceEqual(new[] { "想法池", "散步", "读书" }),
    "empty query lists all custom labels sorted by frequency descending");
Check(NoteTags.CanCreateLabel("新灵感", new[] { "散步", "想法池" }) && !NoteTags.CanCreateLabel("散步", new[] { "散步" }) && !NoteTags.CanCreateLabel("生活", Array.Empty<string>()),
    "CanCreateLabel allows novel custom labels and rejects existing or built-in names");
Check(NoteTags.RemoveActiveQuery("今天 #新灵感", 3, 7) == ("今天 ", 3),
    "RemoveActiveQuery strips active #query without losing surrounding text");
var multiTransport = new ScriptedTransport((path, method, body) => (method, path) switch
{
    ("GET", "/note-entries/labels") => JsonSerializer.SerializeToElement(new { labels = new[] { new { name = "散步", count = 2 }, new { name = "想法池", count = 5 } }, archived_labels = Array.Empty<object>() }),
    ("POST", "/note-entries/labels") => JsonSerializer.SerializeToElement(new { name = body!.Value.GetProperty("name").GetString(), created_at = "2026-11-11T12:00:00.000Z" }),
    ("GET", _) => Day(Row()),
    _ => JsonSerializer.SerializeToElement(new { id = path["/note-entries/".Length..], version = 1, text = body!.Value.GetProperty("text").GetString(),
        category = body.Value.GetProperty("category").GetString(), labels = body.Value.GetProperty("labels"), created_at = "2026-11-11T12:00:00.000Z" })
});
var multiModel = new StickyViewModel(new LocalTodoClient(multiTransport), date);
await multiModel.RefreshAsync();
await multiModel.LoadLabelsAsync();
multiModel.NotesTab = true;
multiModel.ToggleNoteLabel("想法池");
Check(await multiModel.CreateAndSelectNoteLabelAsync("新灵感"), "creating a new label succeeds and selects it");
Check(multiModel.SelectedNoteLabels.SequenceEqual(new[] { "想法池", "新灵感" }), "multi-select keeps both existing and newly created labels");
multiModel.Draft = "带多标签的碎碎念";
await multiModel.AddNoteAsync();
var multiPut = multiTransport.Calls.Last(call => call.Method == "PUT").Body!.Value;
Check(multiPut.GetProperty("labels").EnumerateArray().Select(label => label.GetString()).SequenceEqual(new[] { "生活", "想法池", "新灵感" }) &&
    !multiModel.HasSelectedNoteLabels, "saving a note sends all selected labels and clears the selected chips");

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

internal sealed class HangingWriteTransport(JsonElement day, Task<JsonElement> write) : ILocalTodoTransport
{
    public string WorkspaceToken => "synthetic-profile:local-owner";
    public Task<JsonElement> CallAsync(string path, string method, JsonElement? body, CancellationToken cancellation) =>
        method == "GET" ? Task.FromResult(day) : write;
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

sealed class ShiftedClock : TimeProvider
{
    public DateTimeOffset Wall;
    private long ticks;
    public void Run(TimeSpan span) { ticks += span.Ticks; Wall += span; }
    public override DateTimeOffset GetUtcNow() => Wall;
    public override long GetTimestamp() => ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
}
