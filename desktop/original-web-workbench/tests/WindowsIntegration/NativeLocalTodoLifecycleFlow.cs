using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class NativeLocalTodoLifecycleFlow
{
    private const string Seed = "site-local-todo-actions";
    private const string Restart = "site-local-todo-actions-restart";
    private const string TargetText = "合成本机待办 · 删除与撤销";
    private const string ControlText = "合成本机待办 · 保留对照";
    private const string TargetNote = "撤销时保留这条合成备注";
    private const string ControlNote = "重开后仍可见的合成备注";
    private const string Form = "#todo-form";
    private const string Input = "#todo-text";
    private static readonly TimeSpan ScriptDeadline = TimeSpan.FromSeconds(3);

    internal static bool IsPhase(string phase) => phase is Seed or Restart;

    internal static int Run(string phase, string root, string site)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                await ExerciseAsync(app, phase, root, site);
                Console.WriteLine("PASS " + phase + " native local todo deletion and persistence");
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(root, phase + "-failure.txt"), error.ToString());
                Console.Error.WriteLine(error);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    private static async Task ExerciseAsync(Application app, string phase, string root, string site)
    {
        using var manifest = typeof(OriginalUiWindow).Assembly.GetManifestResourceStream("HostAssetManifest")
            ?? throw new InvalidDataException("The frozen site manifest was not embedded.");
        using var buffer = new MemoryStream();
        await manifest.CopyToAsync(buffer);
        var window = new OriginalUiWindow(AssetCatalog.Load(site, buffer.ToArray()),
            FileSystemTrust.PrepareProfile(root), Path.Combine(root, "recover"));
        app.MainWindow = window;
        window.Show();
        await window.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        await WaitFor(window, "Boolean(document.querySelector('#todo-text') && !document.querySelector('.initial-loading'))",
            "The original local todo editor did not open.");

        var restart = phase == Restart;
        var before = await NativeTodoRestoreFlow.ReadStores(window);
        string targetId, controlId;
        JsonElement final;
        if (restart)
        {
            using var result = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, Seed + "-result.json")));
            var prior = result.RootElement;
            Require(prior.GetProperty("passed").GetBoolean() && prior.GetProperty("processId").GetInt32() != Environment.ProcessId,
                "Expected a passing deletion in a different process before restart.");
            targetId = prior.GetProperty("targetId").GetString()!;
            controlId = prior.GetProperty("controlId").GetString()!;
            final = before;
            NativeTodoRestoreFlow.RequireStoresMatch(prior.GetProperty("finalStores"), final, allowEmptyComposer: true);
        }
        else
        {
            Require(!before.GetProperty("entities").EnumerateArray().Any(row => row.GetProperty("kind").GetString() == "todo"),
                "The synthetic local todo profile must start empty.");
            targetId = await CreateAsync(window, TargetText);
            controlId = await CreateAsync(window, ControlText);
            Require(targetId != controlId, "The two original form submissions must create distinct todo IDs.");
            await AddNoteAsync(window, targetId, TargetNote);
            await AddNoteAsync(window, controlId, ControlNote);
            var noted = await NativeTodoRestoreFlow.ReadStores(window);
            var target = Todo(noted, targetId);
            var control = Todo(noted, controlId);
            AssertValue(target, TargetText, TargetNote, deleted: false, version: 2);
            AssertValue(control, ControlText, ControlNote, deleted: false, version: 2);

            await DeleteAsync(window, targetId);
            var deleted = await NativeTodoRestoreFlow.ReadStores(window);
            AssertValue(Todo(deleted, targetId), TargetText, TargetNote, deleted: true, version: 3);
            Require(JsonElement.DeepEquals(control, Todo(deleted, controlId)), "Deleting a todo changed the unrelated control.");

            await ClickAsync(window, Action("todo-restore", targetId));
            await WaitFor(window, Visible(Row(targetId)) + " && !(" + Visible(Action("todo-restore", targetId)) + ")",
                "The original Undo did not restore the same visible todo.");
            var restored = await NativeTodoRestoreFlow.ReadStores(window);
            AssertValue(Todo(restored, targetId), TargetText, TargetNote, deleted: false, version: 4);
            Require(JsonElement.DeepEquals(control, Todo(restored, controlId)), "Undo changed the unrelated control.");

            await DeleteAsync(window, targetId);
            final = await NativeTodoRestoreFlow.ReadStores(window);
            Require(JsonElement.DeepEquals(control, Todo(final, controlId)), "Deleting again changed the unrelated control.");
        }

        AssertValue(Todo(final, targetId), TargetText, TargetNote, deleted: true, version: 5);
        AssertValue(Todo(final, controlId), ControlText, ControlNote, deleted: false, version: 2);
        Require(final.GetProperty("entities").EnumerateArray().Count(row => row.GetProperty("kind").GetString() == "todo") == 2,
            "Delete or Undo created an extra todo or discarded a persisted tombstone.");
        await WaitFor(window, $"!({Visible(Row(targetId))}) && {Visible(Row(controlId))} && " +
            $"document.querySelector({Js(Row(controlId) + " .todo-note-text")})?.textContent.includes({Js(ControlNote)})",
            "The deleted row must be hidden and the control note visible in the original workbench.");
        WindowControls.CaptureFrame(new WindowInteropHelper(window).Handle, Path.Combine(root, phase + "-preview.png"));
        await NativeTodoRestoreFlow.Close(window);

        using var output = new FileStream(Path.Combine(root, phase + "-result.json"), FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(output, new
        {
            passed = true, phase, processId = Environment.ProcessId, targetId, controlId,
            createdViaOriginalForm = !restart, notesSavedViaOriginalMenu = !restart,
            firstTombstoneVerified = !restart, restoredSameIdViaVisibleUndo = !restart,
            targetHidden = true, retainedTombstoneVersion = 5, controlUnchanged = true, bothNotesRetained = true,
            reopenedInIndependentProcess = restart, finalStores = final,
        });
    }

    private static async Task<string> CreateAsync(OriginalUiWindow window, string text)
    {
        await FillAsync(window, Input, text);
        await ClickAsync(window, Form + " button[type=submit]");
        var match = $"[...document.querySelectorAll('#todo-items .daily-todo-row')].find(row => row.querySelector('.daily-todo-text')?.textContent === {Js(text)})";
        await WaitFor(window, $"Boolean(({match})?.dataset.id)", "Original form did not show the saved todo.");
        var result = await Script(window, $"({match}).dataset.id");
        var id = JsonSerializer.Deserialize<string>(result);
        Require(Guid.TryParseExact(id, "D", out _), "The original form did not supply a valid todo ID.");
        return id!;
    }

    private static async Task AddNoteAsync(OriginalUiWindow window, string id, string note)
    {
        await ClickAsync(window, Action("todo-menu", id));
        await ClickAsync(window, Action("todo-note", id));
        await FillAsync(window, "#todo-note-input", note);
        await ClickAsync(window, "#todo-note-form button[type=submit]");
        var noteText = $"document.querySelector({Js(Row(id) + " .todo-note-text")})?.textContent";
        await WaitFor(window, $"Boolean({noteText}?.includes({Js(note)}))", "The original note form did not save the visible note.");
    }

    private static async Task DeleteAsync(OriginalUiWindow window, string id)
    {
        await ClickAsync(window, Action("todo-menu", id));
        await ClickAsync(window, Action("todo-delete", id));
        await WaitFor(window, $"!({Visible(Row(id))}) && {Visible(Action("todo-restore", id))} && " +
            $"!document.querySelector({Js(Action("todo-restore", id))}).disabled",
            "Delete did not hide the row and enable its visible Undo.");
    }

    private static async Task FillAsync(OriginalUiWindow window, string selector, string text)
    {
        await WaitFor(window, Visible(selector), "Editor is not visible: " + selector);
        var result = await Script(window, $"(() => {{ const e=document.querySelector({Js(selector)}); e.focus(); return document.activeElement===e && e.value===''; }})()");
        Require(result == "true", "Expected an empty focused original editor: " + selector);
        await window.Core.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text }))
            .WaitAsync(ScriptDeadline);
        Require(await Script(window, $"document.querySelector({Js(selector)}).value === {Js(text)}") == "true",
            "The original editor did not receive the synthetic input.");
    }

    private static async Task ClickAsync(OriginalUiWindow window, string selector)
    {
        var predicate = $"{Visible(selector)} && !document.querySelector({Js(selector)}).disabled";
        await WaitFor(window, predicate, "Original control is not ready: " + selector);
        var clicked = await Script(window, $"(() => {{ if (!({predicate})) return false; document.querySelector({Js(selector)}).click(); return true; }})()");
        Require(clicked == "true", "Original control became unavailable before click: " + selector);
    }

    private static async Task WaitFor(OriginalUiWindow window, string predicate, string failure)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(12))
        {
            if (await Script(window, $"Boolean({predicate})") == "true") return;
            await Task.Delay(40);
        }
        throw new TimeoutException(failure);
    }

    private static Task<string> Script(OriginalUiWindow window, string script) =>
        window.Core.ExecuteScriptAsync(script).WaitAsync(ScriptDeadline);

    private static JsonElement Todo(JsonElement stores, string id) =>
        stores.GetProperty("entities").EnumerateArray().Single(row =>
            row.GetProperty("kind").GetString() == "todo" && row.GetProperty("id").GetString() == id).GetProperty("value");

    private static void AssertValue(JsonElement todo, string text, string note, bool deleted, int version)
    {
        var stamp = todo.GetProperty("deleted_at");
        Require(todo.GetProperty("text").GetString() == text && todo.GetProperty("note").GetString() == note &&
            !todo.GetProperty("completed").GetBoolean() && todo.GetProperty("version").GetInt32() == version &&
            (deleted ? stamp.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(stamp.GetString(), out _) :
                stamp.ValueKind == JsonValueKind.Null), "The persisted todo contents, version, or tombstone did not match.");
    }

    private static string Row(string id) => $"#todo-items .daily-todo-row[data-id=\"{id}\"]";
    private static string Action(string action, string id) => $"button[data-action=\"{action}\"][data-id=\"{id}\"]";
    private static string Visible(string selector) => $"Boolean(document.querySelector({Js(selector)})?.getClientRects().length)";
    private static string Js(string value) => JsonSerializer.Serialize(value);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
