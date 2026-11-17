using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

internal static class NativeSyntheticUpgradeOldFlow
{
    private const string Seed = "synthetic-upgrade-old-seed";
    private const string Rollback = "synthetic-upgrade-old-rollback";
    private const string Restart = "synthetic-upgrade-old-rollback-restart";
    private const string Caption = " · 合成资料试用";
    private const string NoteText = "合成升级回退验收便笺 · 仅用于独立测试";
    private const string Editor = "#notes-active-entry [data-note-entry-editor]";
    private const string SampleSha256 = "48fadb279a08ac3390764569b6c85d45bdc74ba6a7d7f7f95c505093614bee6b";

    internal static bool IsPhase(string phase) => phase is Seed or Rollback or Restart;

    internal static int Run(string phase, string root, string site)
    {
        try
        {
            var directory = new DirectoryInfo(root);
            Require(SyntheticTrial.Enabled &&
                directory.Name.StartsWith("HaoduoyuOriginalUiTest-", StringComparison.Ordinal) &&
                string.Equals(directory.Parent?.FullName, Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase),
                "The old-trial acceptance requires a dedicated direct child of the temporary directory.");
            FileSystemTrust.RejectLinksInExistingPath(root);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                await ExerciseAsync(app, phase, root, site);
                Console.WriteLine("PASS " + phase + " isolated old-trial upgrade and rollback acceptance");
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
        var files = SyntheticTrial.FileDialogDirectory;
        var preBackup = Path.Combine(files, "synthetic-upgrade-pre.json");
        var (profile, recoveryRoot) = SyntheticTrial.PrepareWorkspace(root);
        var trialRoot = Path.Combine(root, "HaoduoyuTrial", "v1");
        Require(profile == Path.Combine(trialRoot, "Haoduoyu", "OriginalWebWorkbench", "v1", "WebView2") &&
            recoveryRoot == Path.Combine(trialRoot, "Recovery"), "Expected the old trial's isolated profile layout.");

        using var manifest = typeof(OriginalUiWindow).Assembly.GetManifestResourceStream("HostAssetManifest")
            ?? throw new InvalidDataException("The old trial must contain its pinned site manifest.");
        using var buffer = new MemoryStream();
        await manifest.CopyToAsync(buffer);
        var main = new OriginalUiWindow(AssetCatalog.Load(site, buffer.ToArray()), profile, recoveryRoot);
        app.MainWindow = main;
        Require(main.Title.EndsWith(Caption, StringComparison.Ordinal), "Expected the old trial window.");
        main.Show();
        await main.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        Console.WriteLine($"{phase}: opened the dedicated old profile");
        var before = await NativeTodoRestoreFlow.ReadStores(main);
        Require(before.GetProperty("entities").GetArrayLength() == 0, "The old workbench must start with no business records.");

        string preBackupSha256, receiptId, noteId, noteDate;
        string? workspaceId = null;
        JsonElement stores;
        if (phase == Seed)
        {
            Require(!File.Exists(preBackup), "The synthetic pre-upgrade backup path must be new.");
            receiptId = await ImportAsync(main, files, before);
            Console.WriteLine($"{phase}: imported the two synthetic todos and checked the receipt");
            (noteId, noteDate) = await SaveNoteAsync(main);
            Console.WriteLine($"{phase}: saved the synthetic note");
            await NavigateAsync(main, "/?page=todos");
            stores = await NativeTodoRestoreFlow.ReadStores(main);
            VerifySeedData(stores, receiptId, noteId, noteDate);
            preBackupSha256 = await BackupAsync(main, preBackup, stores);
        }
        else
        {
            using var source = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, Seed + "-result.json")));
            var old = source.RootElement;
            Require(old.GetProperty("passed").GetBoolean() && old.GetProperty("processId").GetInt32() != Environment.ProcessId &&
                old.GetProperty("noteText").GetString() == NoteText && old.GetProperty("profile").GetString() != profile,
                "Rollback needs the verified seed evidence and a separate workbench.");
            preBackupSha256 = old.GetProperty("preBackupSha256").GetString()!;
            receiptId = old.GetProperty("receiptId").GetString()!;
            noteId = old.GetProperty("noteId").GetString()!;
            noteDate = old.GetProperty("noteDate").GetString()!;
            var expected = old.GetProperty("stores");
            NativeTodoRestoreFlow.RequireStoresMatch(expected, await ReadBackupAsync(preBackup, preBackupSha256), allowEmptyComposer: false);
            workspaceId = preBackupSha256[..20];

            OriginalUiWindow recovered;
            if (phase == Rollback)
            {
                Require(RecoveryWorkspace.CompletedIds(recoveryRoot).Length == 0, "The old rollback workspace must start empty.");
                recovered = await RestoreAsync(main, preBackup, preBackupSha256);
            }
            else
            {
                using var prior = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, Rollback + "-result.json")));
                Require(prior.RootElement.GetProperty("passed").GetBoolean() &&
                    prior.RootElement.GetProperty("processId").GetInt32() != Environment.ProcessId &&
                    prior.RootElement.GetProperty("workspaceId").GetString() == workspaceId,
                    "The rollback reopen must be a different process using the exact recovered workspace.");
                recovered = await OpenRecoveredAsync(main, workspaceId);
            }
            await recovered.Ready.WaitAsync(TimeSpan.FromSeconds(30));
            Require(recovered.Title.EndsWith(Caption, StringComparison.Ordinal), "Expected an old-trial recovery window.");
            await NativeTodoRestoreFlow.VerifyTarget(recovered, expected, workspaceId, allowEmptyComposer: phase == Restart);
            stores = await NativeTodoRestoreFlow.ReadStores(recovered);
            VerifySeedData(stores, receiptId, noteId, noteDate);
            await WaitForTodosAsync(recovered, stores);
            await NativeTodoRestoreFlow.Close(recovered);
            NativeTodoRestoreFlow.RequireStoresMatch(before, await NativeTodoRestoreFlow.ReadStores(main), allowEmptyComposer: true);
            Require(RecoveryWorkspace.CompletedIds(recoveryRoot).SequenceEqual(new[] { workspaceId }),
                "Rollback must create one independent old-trial recovery workspace.");
            Require(Hash(await File.ReadAllBytesAsync(preBackup)) == preBackupSha256, "Rollback changed the original backup.");
        }

        var mainStores = await NativeTodoRestoreFlow.ReadStores(main);
        await WaitForTodosAsync(main, mainStores);
        await NativeTodoRestoreFlow.Close(main);
        using var output = new FileStream(Path.Combine(root, phase + "-result.json"), FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(output, new
        {
            passed = true, phase, processId = Environment.ProcessId, profile, recoveryRoot, workspaceId,
            stores, preBackupSha256, receiptId, noteId, noteDate, noteText = NoteText
        });
    }

    private static async Task<string> ImportAsync(OriginalUiWindow main, string files, JsonElement before)
    {
        var source = Path.Combine(files, "Synthetic-Import-Todos.json");
        var beforePath = Path.Combine(files, "synthetic-upgrade-before-import.json");
        var bytes = await File.ReadAllBytesAsync(source);
        Require(Hash(bytes) == SampleSha256, "Expected the distributed synthetic todo sample.");
        using var sample = JsonDocument.Parse(bytes);
        var content = sample.RootElement;
        var todos = content.GetProperty("todos").EnumerateArray().ToArray();
        var fixture = new NativeWebTodoExportFlow.Fixture(content.GetProperty("owner_id").GetString()!,
            content.GetProperty("namespace").GetString()!, todos[0].GetProperty("text").GetString()!,
            todos.Select(row => row.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray());
        Require(todos.Length == 2 && fixture.SourceNamespace == "synthetic:desktop-trial-v1", "Unexpected synthetic import fixture.");
        var dialog = await NativeTodoBackupFlow.OpenMenuDialog<TodoImportWindow>(main, "导入待办（先预览和备份）");
        Console.WriteLine("Old seed: opened the native import dialog");
        var (owner, sourceNamespace, status) = NativeWebTodoExportFlow.Controls(dialog);
        string receiptId, hash;
        try
        {
            await OwnedRestoreDialogs.PickTodoExport(dialog, source);
            Console.WriteLine("Old seed: selected the pinned synthetic export");
            await NativeTodoRestoreFlow.WaitUntil(() => status.Text.Contains("新增：2    完全重复：0    冲突：0", StringComparison.Ordinal));
            Require(owner.IsReadOnly && sourceNamespace.IsReadOnly && owner.Text == fixture.Owner &&
                sourceNamespace.Text == fixture.SourceNamespace && !dialog.CanConfirm,
                "The old trial did not display the export identity or gate import on a backup.");
            await OwnedRestoreDialogs.SaveTodoImportBackup(dialog, beforePath);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.CanConfirm && status.Text.StartsWith("已校验备份：", StringComparison.Ordinal));
            hash = Hash(await File.ReadAllBytesAsync(beforePath));
            Require(status.Text.Contains(hash, StringComparison.Ordinal), "The old import backup checksum was not displayed.");
            await OwnedRestoreDialogs.ConfirmTodoImport(dialog, fixture.ConfirmationBody, yes: true);
            await NativeTodoRestoreFlow.WaitUntil(() => status.Text.StartsWith("已提交：新增 2 条", StringComparison.Ordinal));
            const string prefix = "收据：";
            receiptId = status.Text.Split('\n').Single(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..].Trim();
            Require(Guid.TryParseExact(receiptId, "D", out _), "The old trial did not display the import receipt.");
        }
        catch (Exception error) { throw new InvalidOperationException("Old trial import status: " + status.Text, error); }
        finally { await NativeTodoRestoreFlow.Close(dialog); }
        await NativeWebTodoExportFlow.VerifyBackup(beforePath, hash, before);
        await NativeWebTodoExportFlow.VerifyTarget(main, await NativeTodoRestoreFlow.ReadStores(main), content, fixture, receiptId, hash);
        return receiptId;
    }

    private static async Task<(string NoteId, string NoteDate)> SaveNoteAsync(OriginalUiWindow main)
    {
        await NavigateAsync(main, "/?page=notes");
        await ClickVisibleAsync(main, "[data-notes-action=new]");
        var field = "document.querySelector(" + J(Editor) + ")";
        await WaitAsync(main, $"(({field})?.getClientRects().length && !{field}.disabled && !{field}.readOnly)");
        var noteId = JsonSerializer.Deserialize<string>(await ScriptAsync(main, field + ".dataset.noteEntryEditor"))!;
        var noteDate = JsonSerializer.Deserialize<string>(await ScriptAsync(main, "document.querySelector('#notes-date').value"))!;
        Require(Guid.TryParseExact(noteId, "D", out _) && DateOnly.TryParseExact(noteDate, "yyyy-MM-dd", out _),
            "The old note editor did not provide a stable identity and date.");
        await ScriptAsync(main, field + ".focus()");
        await main.Core.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text = NoteText }))
            .WaitAsync(TimeSpan.FromSeconds(5));
        await WaitAsync(main, field + ".value===" + J(NoteText));
        await ClickVisibleAsync(main, Editor + " ~ .note-entry-actions [data-note-entry-action=save]");
        var note = "[data-note-entry=" + J(noteId) + "].note-entry-saved";
        await WaitAsync(main, "(()=>{const n=document.querySelector(" + J(note) + ");return n && n.getClientRects().length && " +
            "n.querySelector('.note-entry-status')?.dataset.phase==='saved' && n.querySelector('.note-entry-reader')?.textContent===" +
            J(NoteText) + "})()");
        return (noteId, noteDate);
    }

    private static void VerifySeedData(JsonElement stores, string receiptId, string noteId, string noteDate)
    {
        var entities = stores.GetProperty("entities").EnumerateArray().ToArray();
        Require(entities.Count(row => row.GetProperty("kind").GetString() == "todo") == 2, "Expected both imported synthetic todos.");
        var note = entities.Single(row => row.GetProperty("kind").GetString() == "note_entry" &&
            row.GetProperty("id").GetString() == noteId).GetProperty("value");
        Require(note.GetProperty("text").GetString() == NoteText && note.GetProperty("date").GetString() == noteDate,
            "The saved synthetic note did not match its displayed text and date.");
        Require(stores.GetProperty("meta").EnumerateArray().Any(row =>
            row.TryGetProperty("payload", out var payload) && payload.TryGetProperty("receiptId", out var id) &&
            id.GetString() == receiptId && row.GetProperty("state").GetString() == "applied"),
            "The original native import receipt was not preserved.");
    }

    private static async Task<string> BackupAsync(OriginalUiWindow main, string destination, JsonElement stores)
    {
        var dialog = await NativeTodoBackupFlow.OpenMenuDialog<TodoBackupWindow>(main, "备份本机数据");
        try
        {
            await OwnedRestoreDialogs.Save(dialog, "另存本机逻辑备份", destination);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.StatusText.StartsWith("已保存并校验本机逻辑备份。", StringComparison.Ordinal));
            var hash = Hash(await File.ReadAllBytesAsync(destination));
            Require(dialog.StatusText.Contains(hash, StringComparison.Ordinal), "The old standalone backup checksum was not displayed.");
            NativeTodoRestoreFlow.RequireStoresMatch(stores, await ReadBackupAsync(destination, hash), allowEmptyComposer: false);
            return hash;
        }
        catch (Exception error) { throw new InvalidOperationException("Old trial backup status: " + dialog.StatusText, error); }
        finally { dialog.Close(); }
    }

    private static async Task<OriginalUiWindow> RestoreAsync(OriginalUiWindow main, string file, string hash)
    {
        var dialog = await NativeTodoBackupFlow.OpenMenuDialog<TodoRestoreWindow>(main, "从本机备份恢复到独立工作区");
        try
        {
            await OwnedRestoreDialogs.Pick(dialog, "选择可信的本机逻辑备份", file);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.CanConfirm && dialog.StatusText.Contains(hash, StringComparison.Ordinal));
            await OwnedRestoreDialogs.Confirm(dialog, NativeTodoRestoreFlow.ConfirmationTitle, NativeTodoRestoreFlow.ConfirmationBody, yes: true);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.LastFailure is not null ||
                dialog.StatusText.StartsWith("已恢复到独立工作区。", StringComparison.Ordinal));
            if (dialog.LastFailure is { } failure) throw failure;
        }
        catch (Exception error) { throw new InvalidOperationException("Old rollback restore status: " + dialog.StatusText, error); }
        finally { dialog.Close(); }
        return NativeTodoRestoreFlow.VisibleRecovery(hash[..20]);
    }

    private static async Task<OriginalUiWindow> OpenRecoveredAsync(OriginalUiWindow main, string id)
    {
        var picker = await NativeTodoBackupFlow.OpenMenuDialog<Window>(main, "打开已恢复的工作区");
        var layout = (DockPanel)picker.Content;
        var list = layout.Children.OfType<ListBox>().Single();
        Require(list.Items.Count == 1 && list.Items.Contains(id), "The old rollback workspace is missing from the native list.");
        list.SelectedItem = id;
        var button = layout.Children.OfType<Button>().Single();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        await NativeTodoRestoreFlow.WaitUntil(() => Application.Current.Windows.OfType<OriginalUiWindow>().Any(window =>
            window.IsVisible && window.IsEnabled && window.Title.Contains("恢复工作区 " + id, StringComparison.Ordinal)));
        return NativeTodoRestoreFlow.VisibleRecovery(id);
    }

    internal static async Task WaitForTodosAsync(OriginalUiWindow window, JsonElement stores)
    {
        window.Activate();
        var visibleTodos = stores.GetProperty("entities").EnumerateArray()
            .Where(row => row.GetProperty("kind").GetString() == "todo" &&
                row.GetProperty("value").GetProperty("deleted_at").ValueKind == JsonValueKind.Null)
            .Select(row => new { id = row.GetProperty("id").GetString(), date = row.GetProperty("value").GetProperty("date").GetString() })
            .ToArray();
        var date = visibleTodos.Select(row => row.date).Distinct(StringComparer.Ordinal).SingleOrDefault();
        if (date is not null) await NavigateAsync(window, "/?page=todos&date=" + Uri.EscapeDataString(date));
        await WaitAsync(window, "document.visibilityState==='visible' && !document.body.inert && " +
            "document.querySelector('#todo-text:not(:disabled)') && !document.querySelector('.initial-loading') && window.haoduoyuLocalLifecycle && " +
            JsonSerializer.Serialize(visibleTodos) +
            ".every(row => row.date === document.querySelector('#todo-form')?.dataset.date && " +
            "[...document.querySelectorAll('#todo-items [data-todo-id]')].some(input=>input.dataset.todoId===row.id && input.getClientRects().length))");
    }

    private static async Task<JsonElement> ReadBackupAsync(string path, string hash)
    {
        await using var file = await TodoRestoreFiles.OpenAsync(path, hash);
        using var document = JsonDocument.Parse(file.Json);
        return document.RootElement.GetProperty("payload").GetProperty("stores").Clone();
    }

    private static async Task NavigateAsync(OriginalUiWindow window, string route)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Completed(object? _, CoreWebView2NavigationCompletedEventArgs args)
        {
            if (args.IsSuccess) ready.TrySetResult();
            else ready.TrySetException(new InvalidOperationException("The pinned local page did not load."));
        }
        window.Core.NavigationCompleted += Completed;
        try
        {
            window.Core.Navigate(RequestPolicy.Origin + route);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally { window.Core.NavigationCompleted -= Completed; }
    }

    private static async Task ClickVisibleAsync(OriginalUiWindow window, string selector)
    {
        var control = "document.querySelector(" + J(selector) + ")";
        await WaitAsync(window, $"{control}?.getClientRects().length && !{control}.disabled");
        await ScriptAsync(window, control + ".click()");
    }

    private static async Task WaitAsync(OriginalUiWindow window, string condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        do
        {
            if (await ScriptAsync(window, "Boolean(" + condition + ")") == "true") return;
            await Task.Delay(50);
        } while (DateTime.UtcNow < deadline);
        throw new TimeoutException("The pinned old-trial page did not reach: " + condition);
    }

    private static Task<string> ScriptAsync(OriginalUiWindow window, string expression) =>
        window.Core.ExecuteScriptAsync(expression).WaitAsync(TimeSpan.FromSeconds(5));

    private static string J(string value) => JsonSerializer.Serialize(value);
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
