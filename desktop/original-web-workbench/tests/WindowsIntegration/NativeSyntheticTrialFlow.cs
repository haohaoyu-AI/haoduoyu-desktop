using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class NativeSyntheticTrialFlow
{
    private const string Seed = "synthetic-trial";
    private const string Restart = "synthetic-trial-restart";
    private const string CaptionSuffix = " · 合成资料试用";
    private const string RestorePicker = "选择可信的本机逻辑备份";
    private const string SavePicker = "另存本机逻辑备份";

    internal static bool IsPhase(string phase) => phase is Seed or Restart;

    internal static int Run(string phase, string root, string site)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                await ExerciseAsync(app, phase, root, site);
                Console.WriteLine("PASS " + phase + " isolated native import, backup and recovery");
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
        Require(SyntheticTrial.Enabled, "The trial acceptance requires a trial build.");
        var files = Path.Combine(AppContext.BaseDirectory, "TrialFiles");
        var importPath = Path.Combine(files, "Synthetic-Import-Todos.json");
        var sampleRestorePath = Path.Combine(files, "Synthetic-Restore-Backup.json");
        var importBytes = await File.ReadAllBytesAsync(importPath);
        var restoreBytes = await File.ReadAllBytesAsync(sampleRestorePath);
        var importHash = Hash(importBytes);
        var sampleRestoreHash = Hash(restoreBytes);
        using var import = JsonDocument.Parse(importBytes);
        using var restore = JsonDocument.Parse(restoreBytes);
        var sampleStores = restore.RootElement.GetProperty("payload").GetProperty("stores");
        var source = import.RootElement;
        var importRows = source.GetProperty("todos").EnumerateArray().ToArray();
        var ids = importRows.Select(row => row.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray();
        var fixture = new NativeWebTodoExportFlow.Fixture(source.GetProperty("owner_id").GetString()!,
            source.GetProperty("namespace").GetString()!, importRows[0].GetProperty("text").GetString()!, ids);
        Require(ids.Length == 2 && ids.Distinct(StringComparer.Ordinal).Count() == 2 &&
            fixture.SourceNamespace.StartsWith("synthetic:", StringComparison.Ordinal) &&
            sampleStores.GetProperty("entities").EnumerateArray().Count(row => row.GetProperty("kind").GetString() == "todo") == 2 &&
            !sampleStores.GetProperty("entities").EnumerateArray().Any(row => ids.Contains(row.GetProperty("id").GetString())),
            "Use the two separate synthetic trial samples.");

        using var manifest = typeof(OriginalUiWindow).Assembly.GetManifestResourceStream("HostAssetManifest")
            ?? throw new InvalidDataException("The trial host must embed the frozen site manifest.");
        using var buffer = new MemoryStream();
        await manifest.CopyToAsync(buffer);
        var (profile, recover) = SyntheticTrial.PrepareWorkspace(root);
        var trialRoot = Path.Combine(root, "HaoduoyuTrial", "v1");
        Require(profile == Path.Combine(trialRoot, "Haoduoyu", "OriginalWebWorkbench", "v1", "WebView2") &&
            recover == Path.Combine(trialRoot, "Recovery"), "The trial workspace is not inside its separate root.");
        var main = new OriginalUiWindow(AssetCatalog.Load(site, buffer.ToArray()), profile, recover);
        app.MainWindow = main;
        Require(main.Title.EndsWith(CaptionSuffix, StringComparison.Ordinal), "A daily host must never execute the trial acceptance flow.");
        main.Show();
        await main.Ready.WaitAsync(TimeSpan.FromSeconds(30));

        var priorPath = Path.Combine(root, Seed + "-result.json");
        var id = Path.GetFileName(root);
        var preImportPath = Path.Combine(files, id + "-pre-import.json");
        var savedPath = Path.Combine(files, id + "-standalone.json");
        string receipt, preImportHash, savedHash;
        JsonElement imported;
        if (phase == Seed)
        {
            var before = await NativeTodoRestoreFlow.ReadStores(main);
            Require(before.GetProperty("entities").GetArrayLength() == 0, "The trial test requires a fresh synthetic profile.");
            var outsideImport = Path.Combine(root, "valid-import-outside-trial.json");
            await File.WriteAllBytesAsync(outsideImport, importBytes);
            (receipt, preImportHash) = await ImportAsync(main, importPath, outsideImport, preImportPath, fixture, root);
            imported = await NativeTodoRestoreFlow.ReadStores(main);
            await NativeWebTodoExportFlow.VerifyBackup(preImportPath, preImportHash, before);
            await NativeWebTodoExportFlow.VerifyTarget(main, imported, source, fixture, receipt, preImportHash);
            savedHash = await SaveAsync(main, savedPath, Path.Combine(root, "save-outside-trial.json"));
            NativeTodoRestoreFlow.RequireStoresMatch(imported, await ReadBackupStores(savedPath, savedHash), allowEmptyComposer: false);

            var outsideRestore = Path.Combine(root, "valid-restore-outside-trial.json");
            await File.WriteAllBytesAsync(outsideRestore, restoreBytes);
            await RestoreAsync(main, sampleRestorePath, sampleRestoreHash, sampleStores, outsideRestore, root);
            await RestoreAsync(main, savedPath, savedHash, imported, null, root);
            Require(Hash(await File.ReadAllBytesAsync(outsideImport)) == importHash &&
                Hash(await File.ReadAllBytesAsync(outsideRestore)) == sampleRestoreHash,
                "The trial changed an external sentinel.");
        }
        else
        {
            using var prior = JsonDocument.Parse(await File.ReadAllBytesAsync(priorPath));
            var evidence = prior.RootElement;
            Require(evidence.GetProperty("passed").GetBoolean() && evidence.GetProperty("processId").GetInt32() != Environment.ProcessId &&
                evidence.GetProperty("importHash").GetString() == importHash && evidence.GetProperty("sampleRestoreHash").GetString() == sampleRestoreHash,
                "Trial restart requires the same samples and an independent process.");
            receipt = evidence.GetProperty("receipt").GetString()!;
            preImportHash = evidence.GetProperty("preImportHash").GetString()!;
            savedHash = evidence.GetProperty("savedHash").GetString()!;
            imported = await ReadBackupStores(savedPath, savedHash);
            NativeTodoRestoreFlow.RequireStoresMatch(imported, await NativeTodoRestoreFlow.ReadStores(main), allowEmptyComposer: true);
            await NativeWebTodoExportFlow.VerifyTarget(main, await NativeTodoRestoreFlow.ReadStores(main), source, fixture, receipt, preImportHash);
            await ReopenAsync(main, sampleRestoreHash, sampleStores);
            await ReopenAsync(main, savedHash, imported);
            Capture(main, root, phase + "-window.png");
        }

        Require(RecoveryWorkspace.CompletedIds(recover).ToHashSet(StringComparer.Ordinal)
                .SetEquals(new[] { sampleRestoreHash[..20], savedHash[..20] }),
            "Recovery left an unexpected workspace or used the daily recovery root.");
        NativeTodoRestoreFlow.RequireStoresMatch(imported, await NativeTodoRestoreFlow.ReadStores(main), allowEmptyComposer: phase == Restart);
        Require(Hash(await File.ReadAllBytesAsync(importPath)) == importHash &&
            Hash(await File.ReadAllBytesAsync(sampleRestorePath)) == sampleRestoreHash,
            "The trial changed a distributed sample.");
        await NativeTodoRestoreFlow.Close(main);
        var result = new
        {
            passed = true, phase, processId = Environment.ProcessId, importHash, sampleRestoreHash,
            receipt, preImportHash, savedHash, profile, recoveryRoot = recover,
            externalImportDenied = phase == Seed, externalPreImportBackupDenied = phase == Seed,
            externalBackupDenied = phase == Seed, externalRestoreDenied = phase == Seed,
            importedRecords = ids.Length, recoveredWorkspaces = 2, independentProcessReopen = phase == Restart,
        };
        using var output = new FileStream(Path.Combine(root, phase + "-result.json"), FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(output, result);
    }

    private static async Task<(string Receipt, string BackupHash)> ImportAsync(OriginalUiWindow main, string source,
        string outside, string beforeBackup, NativeWebTodoExportFlow.Fixture fixture, string root)
    {
        var dialog = await NativeTodoBackupFlow.OpenMenuDialog<TodoImportWindow>(main, "导入待办（先预览和备份）");
        var (owner, sourceNamespace, status) = NativeWebTodoExportFlow.Controls(dialog);
        try
        {
            await OwnedRestoreDialogs.PickTodoExport(dialog, outside);
            await NativeTodoRestoreFlow.WaitUntil(() => status.Text == SyntheticTrial.FileScopeMessage);
            Require(owner.Text.Length == 0 && sourceNamespace.Text.Length == 0 && !dialog.CanConfirm,
                "An outside-path todo file reached the import preview.");
            await OwnedRestoreDialogs.PickTodoExport(dialog, source);
            await NativeTodoRestoreFlow.WaitUntil(() => status.Text.Contains("新增：2    完全重复：0    冲突：0", StringComparison.Ordinal));
            Require(owner.IsReadOnly && sourceNamespace.IsReadOnly && owner.Text == fixture.Owner &&
                sourceNamespace.Text == fixture.SourceNamespace && !dialog.CanConfirm, "The trial import preview or backup gate was incorrect.");
            Capture(dialog, root, Seed + "-import-preview.png");
            var outsideBackup = Path.Combine(root, "pre-import-backup-outside-trial.json");
            await OwnedRestoreDialogs.SaveTodoImportBackup(dialog, outsideBackup);
            await NativeTodoRestoreFlow.WaitUntil(() => status.Text == SyntheticTrial.FileScopeMessage);
            Require(!File.Exists(outsideBackup) && !dialog.CanConfirm, "The trial authorized an outside-path pre-import backup.");
            await OwnedRestoreDialogs.SaveTodoImportBackup(dialog, beforeBackup);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.CanConfirm && status.Text.StartsWith("已校验备份：", StringComparison.Ordinal));
            var hash = Hash(await File.ReadAllBytesAsync(beforeBackup));
            Require(status.Text.Contains(hash, StringComparison.Ordinal), "The trial pre-import backup hash was incorrect.");
            await OwnedRestoreDialogs.ConfirmTodoImport(dialog, fixture.ConfirmationBody, yes: true);
            await NativeTodoRestoreFlow.WaitUntil(() => status.Text.StartsWith("已提交：新增 2 条", StringComparison.Ordinal));
            const string prefix = "收据：";
            var receipt = status.Text.Split('\n').Single(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..].Trim();
            Require(Guid.TryParseExact(receipt, "D", out _), "The trial did not return a valid receipt.");
            return (receipt, hash);
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("Trial import failed at visible status: " + status.Text, error);
        }
        finally { await NativeTodoRestoreFlow.Close(dialog); }
    }

    private static async Task<string> SaveAsync(OriginalUiWindow main, string destination, string outside)
    {
        var dialog = await NativeTodoBackupFlow.OpenMenuDialog<TodoBackupWindow>(main, "备份本机数据");
        try
        {
            await OwnedRestoreDialogs.Save(dialog, SavePicker, outside);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.StatusText == SyntheticTrial.FileScopeMessage);
            Require(!File.Exists(outside), "The trial wrote an external backup.");
            await OwnedRestoreDialogs.Save(dialog, SavePicker, destination);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.StatusText.StartsWith("已保存并校验本机逻辑备份。", StringComparison.Ordinal));
            var sha = Hash(await File.ReadAllBytesAsync(destination));
            Require(dialog.StatusText.Contains(sha, StringComparison.Ordinal), "The trial standalone backup hash was incorrect.");
            return sha;
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("Trial backup failed at visible status: " + dialog.StatusText, error);
        }
        finally { dialog.Close(); }
    }

    private static async Task RestoreAsync(OriginalUiWindow main, string file, string hash, JsonElement stores,
        string? outside, string root)
    {
        var dialog = await NativeTodoBackupFlow.OpenMenuDialog<TodoRestoreWindow>(main, "从本机备份恢复到独立工作区");
        try
        {
            if (outside is not null)
            {
                await OwnedRestoreDialogs.Pick(dialog, RestorePicker, outside);
                await NativeTodoRestoreFlow.WaitUntil(() => dialog.StatusText == SyntheticTrial.FileScopeMessage);
                Require(!dialog.CanConfirm, "The trial accepted an outside-path restore source.");
            }
            await OwnedRestoreDialogs.Pick(dialog, RestorePicker, file);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.CanConfirm &&
                dialog.StatusText.StartsWith("已通过备份预览。", StringComparison.Ordinal));
            var counts = $"业务记录：{stores.GetProperty("entities").GetArrayLength()}    " +
                $"待发记录：{stores.GetProperty("outbox").GetArrayLength()}    " +
                $"冲突：{stores.GetProperty("conflicts").GetArrayLength()}    " +
                $"元数据：{stores.GetProperty("meta").GetArrayLength()}";
            Require(dialog.StatusText.Contains(hash, StringComparison.Ordinal) &&
                dialog.StatusText.Contains(counts, StringComparison.Ordinal),
                "The visible trial preview did not match the selected backup's digest and store counts.");
            if (outside is not null) Capture(dialog, root, Seed + "-restore-preview.png");
            await OwnedRestoreDialogs.Confirm(dialog, NativeTodoRestoreFlow.ConfirmationTitle,
                NativeTodoRestoreFlow.ConfirmationBody, yes: true);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.LastFailure is not null ||
                dialog.StatusText.StartsWith("已恢复到独立工作区。", StringComparison.Ordinal));
            if (dialog.LastFailure is { } failure) throw failure;
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("Trial restore failed at visible status: " + dialog.StatusText, error);
        }
        finally { dialog.Close(); }
        var recovered = NativeTodoRestoreFlow.VisibleRecovery(hash[..20]);
        Require(recovered.Title.EndsWith(CaptionSuffix, StringComparison.Ordinal), "The restored trial window lost its caption.");
        await NativeTodoRestoreFlow.VerifyTarget(recovered, stores, hash[..20]);
        await NativeTodoRestoreFlow.Close(recovered);
    }

    private static async Task ReopenAsync(OriginalUiWindow main, string hash, JsonElement expected)
    {
        var id = hash[..20];
        var picker = await NativeTodoBackupFlow.OpenMenuDialog<Window>(main, "打开已恢复的工作区");
        var controls = (DockPanel)picker.Content;
        var list = controls.Children.OfType<ListBox>().Single();
        Require(list.Items.Count == 2 && list.Items.Contains(id), "The trial recovery list is missing a completed synthetic workspace.");
        list.SelectedItem = id;
        var button = controls.Children.OfType<Button>().Single();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        await NativeTodoRestoreFlow.WaitUntil(() => Application.Current.Windows.OfType<OriginalUiWindow>().Any(window =>
            window.IsVisible && window.IsEnabled && window.Title.Contains("恢复工作区 " + id, StringComparison.Ordinal)));
        var recovered = NativeTodoRestoreFlow.VisibleRecovery(id);
        Require(recovered.Title.EndsWith(CaptionSuffix, StringComparison.Ordinal), "The reopened trial recovery lost its caption.");
        await recovered.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        await NativeTodoRestoreFlow.VerifyTarget(recovered, expected, id, allowEmptyComposer: true);
        recovered.Activate();
        var visibleTodos = expected.GetProperty("entities").EnumerateArray()
            .Where(row => row.GetProperty("kind").GetString() == "todo" &&
                row.GetProperty("value").GetProperty("deleted_at").ValueKind == JsonValueKind.Null)
            .Select(row => new { id = row.GetProperty("id").GetString(),
                date = row.GetProperty("value").GetProperty("date").GetString() });
        var idleProbe = "Boolean(document.visibilityState === 'visible' && !document.body.inert && " +
            "document.querySelector('#todo-text:not(:disabled)') && window.haoduoyuLocalLifecycle && " +
            JsonSerializer.Serialize(visibleTodos) +
            ".every(row => row.date !== document.querySelector('#todo-form')?.dataset.date || " +
            "[...document.querySelectorAll('#todo-items [data-todo-id]')].some(input => input.dataset.todoId === row.id)))";
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (await recovered.Core.ExecuteScriptAsync(idleProbe).WaitAsync(TimeSpan.FromSeconds(3)) != "true")
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("The reopened trial page did not become interactive.");
            await Task.Delay(50);
        }
        await recovered.Core.ExecuteScriptAsync("""
            (() => {
              globalThis.trialCloseErrors = [];
              new MutationObserver(() => document.querySelectorAll('#toasts .toast.error').forEach(node => {
                if (!globalThis.trialCloseErrors.includes(node.textContent)) globalThis.trialCloseErrors.push(node.textContent);
              })).observe(document.querySelector('#toasts'), {childList:true});
            })()
            """).WaitAsync(TimeSpan.FromSeconds(3));
        try { await NativeTodoRestoreFlow.Close(recovered); }
        catch (TimeoutException error)
        {
            var pageErrors = await recovered.Core.ExecuteScriptAsync("globalThis.trialCloseErrors").WaitAsync(TimeSpan.FromSeconds(3));
            throw new TimeoutException("Trial recovery close failed with page errors: " + pageErrors, error);
        }
    }

    private static async Task<JsonElement> ReadBackupStores(string path, string hash)
    {
        await using var file = await TodoRestoreFiles.OpenAsync(path, hash);
        using var document = JsonDocument.Parse(file.Json);
        return document.RootElement.GetProperty("payload").GetProperty("stores").Clone();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Capture(Window window, string root, string name) =>
        WindowControls.CaptureFrame(new WindowInteropHelper(window).Handle, Path.Combine(root, name));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
