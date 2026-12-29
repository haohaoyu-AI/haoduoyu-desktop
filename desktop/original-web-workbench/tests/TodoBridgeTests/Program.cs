using System.Collections.Concurrent;
using System.Text.Json;
using Haoduoyu.OriginalUi;
using Microsoft.Web.WebView2.Core;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

Check(Haoduoyu.OriginalUi.Policy.FocusPolling.Seconds(true,false,false,false,false)==60, "hidden and idle");
Check(Haoduoyu.OriginalUi.Policy.FocusPolling.Seconds(true,false,false,false,true)==30, "visible and idle");
Check(Haoduoyu.OriginalUi.Policy.FocusPolling.Seconds(false,false,false,false,false)==10, "unverified");
Check(Haoduoyu.OriginalUi.Policy.FocusPolling.Seconds(true,true,false,false,true)==10, "local timer");
Check(Haoduoyu.OriginalUi.Policy.FocusPolling.Seconds(true,false,true,false,false)==10, "remote timer");
Check(Haoduoyu.OriginalUi.Policy.FocusPolling.Seconds(true,false,false,true,false)==10, "upload pending");

static async Task ExpectCode(Task operation, string expected)
{
    try { await operation.WaitAsync(TimeSpan.FromSeconds(5)); }
    catch (TodoImportException error) when (error.Code == expected) { return; }
    throw new InvalidOperationException("Expected " + expected);
}

static object Ok(object value) => new {state = "ok", value};
static object Error(string code) => new {state = "error", code};
static object Pending() => new {state = "pending"};
static object Day() => Ok(new {date = "2026-11-18", items = Array.Empty<object>()});
static object Preview() => Ok(new TodoImportPreview("synthetic-review", 2, 0, 0, "owner", "namespace"));
static TodoImportBridge Bridge(Func<BridgeCall, Task<object>> respond, Func<bool>? isCurrent = null, CoreWebView2? view = null) =>
    new(view ?? new CoreWebView2(respond), isCurrent ?? (() => true), allowSticky: true);
static Task<JsonElement> Read(TodoImportBridge bridge) =>
    bridge.CallStickyTodoAsync("/todos?date=2026-11-18", "GET", null);
static Task<TodoImportPreview> Review(TodoImportBridge bridge) =>
    bridge.PreviewAsync("{}", "owner", "namespace");
static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

// Hold the first WebView reply until the second window has requested a preview.
{
    var entered = Gate();
    var release = Gate();
    var starts = new ConcurrentQueue<string>();
    var bridge = Bridge(async call => {
        if (call.Method == "poll") return Day();
        starts.Enqueue(call.Operation!);
        if (call.Operation == "preview") return Preview();
        entered.SetResult();
        await release.Task;
        return Pending();
    });
    var read = Read(bridge);
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    var review = Review(bridge);
    Check(!review.IsCompleted && starts.SequenceEqual(["stickyTodo"]), "Preview must wait for the active read");
    release.SetResult();
    Check((await read).GetProperty("items").GetArrayLength() == 0, "Invalid sticky GET result");
    Check((await review).NewCount == 2 && starts.SequenceEqual(["stickyTodo", "preview"]), "Queued preview not completed");
    Console.WriteLine("PASS queued preview");
}

{
    var bridge = Bridge(call => Task.FromResult(call.Method == "poll" ? Error("IMPORT_NO_JOB")
        : call.Operation == "preview" ? Preview() : Pending()));
    await ExpectCode(Read(bridge), "IMPORT_READ_UNAVAILABLE");
    Check((await Review(bridge)).NewCount == 2, "Lost read reply locked subsequent preview");
    Console.WriteLine("PASS lost read receipt");
}

// A refusal may be retried. Once accepted, the same write may only be polled.
{
    var starts = new List<string>();
    var polls = new List<string>();
    var accepted = 0;
    var bridge = Bridge(call => {
        if (call.Method == "start") {
            starts.Add(call.JobId);
            if (starts.Count <= 2) return Task.FromResult(Error("IMPORT_BUSY"));
            accepted++;
            return Task.FromResult(Pending());
        }
        polls.Add(call.JobId);
        return Task.FromResult(polls.Count == 1 ? Pending() : Ok(new TodoImportResult(1, 0, "receipt")));
    });
    var result = await bridge.CommitAsync("synthetic-review", "synthetic-digest");
    Check(result.Inserted == 1 && accepted == 1 && starts.Count == 3 && polls.Count == 2 &&
        starts.Concat(polls).Distinct().Count() == 1, "Accepted write was retried or the job identity changed");
    Console.WriteLine("PASS explicit busy then single accepted write");
}

foreach (var operation in new[] {"commit", "stickyTodo"}) {
    var starts = new List<string>();
    var bridge = Bridge(call => {
        if (call.Method == "poll") throw new IOException("Synthetic transport lost the write receipt");
        starts.Add(call.Operation!);
        return Task.FromResult(Pending());
    });
    var write = operation == "commit" ? (Task)bridge.CommitAsync("synthetic-review", "synthetic-digest")
        : bridge.CallStickyTodoAsync("/todos", "POST", JsonSerializer.SerializeToElement(new {text = "synthetic"}));
    await ExpectCode(write, "IMPORT_STATE_UNKNOWN");
    await ExpectCode(Review(bridge), "IMPORT_STATE_UNKNOWN");
    Check(starts.SequenceEqual([operation]), "Ambiguous write allowed another dispatch");
    Console.WriteLine("PASS lost write receipt " + operation);
}

// A lost receipt does not lock the bridge until restart: once the page controller says that job has
// finished (or the document reloaded), later calls continue. While it is still running, nothing else is sent.
{
    var starts = new List<string>();
    var lost = true;
    var stillRunning = 0;
    var bridge = Bridge(call => {
        if (call.Method == "start") { starts.Add(call.Operation!); return Task.FromResult(call.Operation == "preview" ? Preview() : Pending()); }
        if (lost) throw new IOException("Synthetic sleep lost the write receipt");
        if (stillRunning-- > 0) return Task.FromResult(Pending());
        return Task.FromResult(Ok(new TodoImportResult(1, 0, "receipt")));
    });
    await ExpectCode(bridge.CommitAsync("synthetic-review", "synthetic-digest"), "IMPORT_STATE_UNKNOWN");
    await ExpectCode(Review(bridge), "IMPORT_STATE_UNKNOWN");
    lost = false; stillRunning = 1;
    await ExpectCode(Review(bridge), "IMPORT_STATE_UNKNOWN");
    Check(starts.SequenceEqual(["commit"]), "A job still running allowed another dispatch");
    Check((await Review(bridge)).NewCount == 2, "A finished job kept the bridge locked");
    Check(starts.SequenceEqual(["commit", "preview"]), "Recovery dispatched the wrong job");
    Console.WriteLine("PASS lost receipt recovers once the page reports the job finished");
}

{
    var starts = new List<string>();
    var view = new CoreWebView2(call => {
        if (call.Method == "start") { starts.Add(call.Operation!); return Task.FromResult(call.Operation == "preview" ? Preview() : Pending()); }
        throw new IOException("Synthetic renderer reload lost the receipt");
    });
    var bridge = Bridge(_ => throw new InvalidOperationException(), view: view);
    await ExpectCode(bridge.CommitAsync("synthetic-review", "synthetic-digest"), "IMPORT_STATE_UNKNOWN");
    view.Reload();
    Check((await Review(bridge)).NewCount == 2 && starts.SequenceEqual(["commit", "preview"]),
        "A reloaded document must release a lost receipt");
    Console.WriteLine("PASS lost receipt recovers after the document reloads");
}

{
    var entered = Gate();
    var release = Gate();
    var current = true;
    var starts = new ConcurrentQueue<string>();
    var bridge = Bridge(async call => {
        starts.Enqueue(call.Operation!);
        entered.SetResult();
        await release.Task;
        return Day();
    }, () => current);
    var read = Read(bridge);
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    var write = bridge.CommitAsync("synthetic-review", "synthetic-digest");
    current = false;
    release.SetResult();
    await ExpectCode(read, "IMPORT_READ_UNAVAILABLE");
    await ExpectCode(write, "IMPORT_DOCUMENT_CHANGED");
    Check(starts.SequenceEqual(["stickyTodo"]), "Queued write was sent to a changed document");
    Console.WriteLine("PASS document changes while write is queued");
}

// A widget write that never reached the page controller, or that the local API refused, wrote
// nothing. Report it as such and keep later calls open instead of locking the bridge.
{
    var current = false;
    object startReply = Error("NOTES_TODAY_ONLY");
    var bridge = Bridge(call => Task.FromResult(call.Method == "poll" ? Day() : startReply), () => current);
    var note = JsonSerializer.SerializeToElement(new {version = 0});
    await ExpectCode(bridge.CallStickyTodoAsync("/note-entries/x", "PUT", note), "IMPORT_NOT_SENT");
    current = true;
    await ExpectCode(bridge.CallStickyTodoAsync("/note-entries/x", "PUT", note), "NOTES_TODAY_ONLY");
    startReply = Pending();
    Check((await Read(bridge)).GetProperty("items").GetArrayLength() == 0, "A definite refusal locked the bridge");
    Console.WriteLine("PASS unsent and refused widget writes stay retryable");
}

// Reloading the same pinned document (for example after the first website bootstrap) destroys the
// isolated world. Reads and writes must rebind to the new document instead of failing forever.
{
    var starts = new List<string>();
    var view = new CoreWebView2(call => {
        if (call.Method == "start") starts.Add(call.Operation!);
        return Task.FromResult(call.Method == "poll" ? Day() : call.Operation == "preview" ? Preview() : Pending());
    });
    var bridge = Bridge(_ => throw new InvalidOperationException(), view: view);
    Check((await Read(bridge)).GetProperty("items").GetArrayLength() == 0, "Initial read failed");
    view.Reload();
    Check((await Read(bridge)).GetProperty("items").GetArrayLength() == 0, "Read after reload used a stale world");
    Check((await Review(bridge)).NewCount == 2, "Preview after reload used a stale world");
    Check(view.WorldsCreated == 2 && starts.SequenceEqual(["stickyTodo", "stickyTodo", "preview"]),
        "Reload must create exactly one replacement world");
    Console.WriteLine("PASS reload rebinds the isolated world");
}
