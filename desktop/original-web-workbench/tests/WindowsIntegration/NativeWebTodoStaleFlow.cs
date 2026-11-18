using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class NativeWebTodoStaleFlow
{
    private const string Stale = "web-todo-stale";
    private const string Restart = "web-todo-stale-restart";
    private const string Namespace = "synthetic:authenticated-web-desktop-export";
    private const string StaleNotice = "本机资料在预览或备份后已变化。请重新预览并保存备份。";

    internal static bool IsPhase(string phase) => phase is Stale or Restart;

    internal static int Run(string phase, string root, string site)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                await ExerciseAsync(app, phase, root, site);
                Console.WriteLine("PASS " + phase + " synthetic target edit after verified backup");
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
        var restart = phase == Restart;
        var originalPath = Path.Combine(root, "synthetic-web-todos-original.json");
        var mixedPath = Path.Combine(root, "synthetic-web-todos-changed.json");
        var backupPath = Path.Combine(root, "synthetic-web-stale-before.json");
        var originalBytes = await ReadBounded(originalPath);
        var mixedBytes = await ReadBounded(mixedPath);
        var originalHash = Hash(originalBytes);
        var mixedHash = Hash(mixedBytes);
        using var original = JsonDocument.Parse(originalBytes);
        using var mixed = JsonDocument.Parse(mixedBytes);
        var originalRow = original.RootElement.GetProperty("todos").EnumerateArray().Single();
        var originalId = ReadUnfinishedTodo(originalRow);
        var owner = original.RootElement.GetProperty("owner_id").GetString()!;
        foreach (var export in new[] { original.RootElement, mixed.RootElement })
            Require(export.GetProperty("format").GetString() == "haoduoyu-business-todos-v1" &&
                export.GetProperty("coverage").GetString() == "todos-only-v1" &&
                export.GetProperty("namespace").GetString() == Namespace &&
                Guid.TryParseExact(owner, "D", out _) && export.GetProperty("owner_id").GetString() == owner,
                "Expected the same synthetic website source in both exports.");
        var rows = mixed.RootElement.GetProperty("todos").EnumerateArray().ToArray();
        Require(rows.Length == 2 && JsonElement.DeepEquals(originalRow,
            rows.Single(row => row.GetProperty("id").GetString() == originalId)),
            "The original row must be unchanged in the second web export.");
        var candidateId = ReadUnfinishedTodo(rows.Single(row => row.GetProperty("id").GetString() != originalId));

        using var seedDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(
            Path.Combine(root, "web-todo-conflict-seed-result.json")));
        var seed = seedDocument.RootElement;
        Require(seed.GetProperty("passed").GetBoolean() && seed.GetProperty("originalSourceSha256").GetString() == originalHash &&
            seed.GetProperty("sourceTodoId").GetString() == originalId && seed.GetProperty("processId").GetInt32() != Environment.ProcessId,
            "The original browser export was not imported by a separate seed process.");
        var receipt = seed.GetProperty("receiptId").GetString()!;
        var fixture = new NativeWebTodoExportFlow.Fixture(owner, Namespace, originalRow.GetProperty("text").GetString()!, [originalId]);
        using var manifest = typeof(OriginalUiWindow).Assembly.GetManifestResourceStream("HostAssetManifest")
            ?? throw new InvalidDataException("The frozen site manifest was not embedded.");
        using var buffer = new MemoryStream();
        await manifest.CopyToAsync(buffer);
        var assets = AssetCatalog.Load(site, buffer.ToArray());
        var daily = new OriginalUiWindow(assets, FileSystemTrust.PrepareProfile(root), Path.Combine(root, "recover"), showLocalDataTools: true);
        app.MainWindow = daily;
        daily.Show();
        await daily.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        var before = await NativeTodoRestoreFlow.ReadStores(daily);
        string backupHash;
        JsonElement edited;
        if (restart)
        {
            using var rejected = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, Stale + "-result.json")));
            var result = rejected.RootElement;
            Require(result.GetProperty("passed").GetBoolean() && result.GetProperty("changedSourceSha256").GetString() == mixedHash &&
                result.GetProperty("receiptId").GetString() == receipt && result.GetProperty("processId").GetInt32() != Environment.ProcessId,
                "Restart must verify the same rejected input in a separate process.");
            backupHash = result.GetProperty("backupSha256").GetString()!;
            NativeTodoRestoreFlow.RequireStoresMatch(result.GetProperty("storesAfterEdit"), before, allowEmptyComposer: true);
            edited = before;
        }
        else
        {
            NativeTodoRestoreFlow.RequireStoresMatch(seed.GetProperty("seedStores"), before, allowEmptyComposer: true);
            await NativeWebTodoExportFlow.VerifyTarget(daily, before, original.RootElement, fixture, receipt,
                seed.GetProperty("backupSha256").GetString()!);
            edited = default;
            backupHash = "";
        }

        var dialog = await NativeTodoBackupFlow.OpenMenuDialog<TodoImportWindow>(daily, "导入待办（先预览和备份）");
        var (_, _, status) = NativeWebTodoExportFlow.Controls(dialog);
        var panel = (StackPanel)((ScrollViewer)dialog.Content).Content;
        var save = panel.Children.OfType<Button>().Single(button => Equals(button.Content, "保存并校验本机备份"));
        var confirm = panel.Children.OfType<Button>().Single(button => Equals(button.Content, "确认导入"));
        try
        {
            await OwnedRestoreDialogs.PickTodoExport(dialog, mixedPath);
            var counts = restart ? "新增：1    完全重复：0    冲突：1" : "新增：1    完全重复：1    冲突：0";
            await NativeTodoRestoreFlow.WaitUntil(() => status.Text.Contains(counts, StringComparison.Ordinal));
            Require(save.IsEnabled == !restart && !confirm.IsEnabled && !dialog.CanConfirm,
                "The native preview did not set the expected backup and confirmation gates.");
            NativeTodoRestoreFlow.RequireStoresMatch(before, await NativeTodoRestoreFlow.ReadStores(daily), allowEmptyComposer: false);
            Capture(dialog, root, phase + "-preview.png");
            if (!restart)
            {
                await OwnedRestoreDialogs.SaveTodoImportBackup(dialog, backupPath);
                await NativeTodoRestoreFlow.WaitUntil(() => dialog.CanConfirm && status.Text.StartsWith("已校验备份：", StringComparison.Ordinal));
                backupHash = Hash(await File.ReadAllBytesAsync(backupPath));
                Require(status.Text.Contains(backupHash, StringComparison.Ordinal), "The saved backup checksum does not match the native display.");
                await VerifyBackupAsync(backupPath, backupHash, before);

                edited = await CompleteOriginalViaWorkbenchAsync(daily, originalId);
                Require(dialog.CanConfirm && confirm.IsEnabled, "The test did not reach the confirmation path with the stale review.");
                await OwnedRestoreDialogs.ConfirmTodoImport(dialog,
                    $"将从 {Namespace}（所属人 {owner}）导入 1 条新待办，跳过 1 条完全重复记录。", yes: true);
                await NativeTodoRestoreFlow.WaitUntil(() => status.Text.Contains(StaleNotice, StringComparison.Ordinal));
                Require(!save.IsEnabled && !confirm.IsEnabled && !dialog.CanConfirm,
                    "The obsolete review still permits backup or confirmation.");
                Capture(dialog, root, Stale + "-rejected.png");
            }
            var after = await NativeTodoRestoreFlow.ReadStores(daily);
            NativeTodoRestoreFlow.RequireStoresMatch(edited, after, allowEmptyComposer: false);
            VerifyRetainedEdit(seed.GetProperty("seedStores"), after, originalId, candidateId);
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("Native stale import test failed at visible status: " + status.Text, error);
        }
        finally { await NativeTodoRestoreFlow.Close(dialog); }

        Require((await File.ReadAllBytesAsync(originalPath)).SequenceEqual(originalBytes) &&
            (await File.ReadAllBytesAsync(mixedPath)).SequenceEqual(mixedBytes), "Desktop import changed an original browser download.");
        await VerifyBackupAsync(backupPath, backupHash, restart ? null : before);
        await NativeTodoRestoreFlow.Close(daily);
        using var output = new FileStream(Path.Combine(root, phase + "-result.json"), FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(output, new
        {
            passed = true, phase, processId = Environment.ProcessId, sourceTodoId = originalId, newCandidateId = candidateId,
            originalSourceSha256 = originalHash, changedSourceSha256 = mixedHash, receiptId = receipt, backupSha256 = backupHash,
            previewNewCount = 1, previewDuplicateCount = restart ? 0 : 1, previewConflictCount = restart ? 1 : 0,
            staleConfirmationRejected = !restart, candidateAbsent = true, oldImportMetadataUnchanged = true,
            retainedCompleted = true, retainedVersion = 2, allStoresUnchangedAfterRejection = true, storesAfterEdit = edited,
        });
    }

    private static async Task<JsonElement> CompleteOriginalViaWorkbenchAsync(OriginalUiWindow daily, string originalId)
    {
        // Run the rendered checkbox handler through the workbench's normal local API.
        // The native review dialog temporarily owns user input, so dispatch the click inside the page.
        var selector = JsonSerializer.Serialize($"input[type=checkbox][data-todo-id=\"{originalId}\"]");
        var probe = $"(() => {{const box=document.querySelector({selector});return !!box && !box.checked && !box.disabled && box.getAttribute('aria-disabled')!=='true';}})()";
        var timer = Stopwatch.StartNew();
        while (await daily.Core.ExecuteScriptAsync(probe).WaitAsync(TimeSpan.FromSeconds(3)) != "true")
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(15))
                throw new TimeoutException("The original unfinished todo checkbox is not available in the synthetic workbench.");
            await Task.Delay(50);
        }
        await daily.Core.ExecuteScriptAsync($"document.querySelector({selector}).click()").WaitAsync(TimeSpan.FromSeconds(3));
        timer.Restart();
        while (timer.Elapsed < TimeSpan.FromSeconds(12))
        {
            var snapshot = await NativeTodoRestoreFlow.ReadStores(daily);
            var todo = snapshot.GetProperty("entities").EnumerateArray().Single(row =>
                row.GetProperty("kind").GetString() == "todo" && row.GetProperty("id").GetString() == originalId).GetProperty("value");
            if (todo.GetProperty("completed").GetBoolean() && todo.GetProperty("version").GetInt32() == 2) return snapshot;
            await Task.Delay(50);
        }
        throw new TimeoutException("The desktop checkbox did not commit completion to the isolated IndexedDB.");
    }

    private static void VerifyRetainedEdit(JsonElement seed, JsonElement after, string originalId, string candidateId)
    {
        var entities = after.GetProperty("entities").EnumerateArray().ToArray();
        var original = seed.GetProperty("entities").EnumerateArray().Single().GetProperty("value");
        var todo = entities.Single(row => row.GetProperty("kind").GetString() == "todo").GetProperty("value");
        Require(todo.GetProperty("id").GetString() == originalId && todo.GetProperty("completed").GetBoolean() &&
            todo.GetProperty("version").GetInt32() == 2 &&
            original.EnumerateObject().Where(field => field.Name is not ("completed" or "version" or "updated_at"))
                .All(field => JsonElement.DeepEquals(field.Value, todo.GetProperty(field.Name))) &&
            !entities.Any(row => row.GetProperty("id").GetString() == candidateId),
            "The original completion edit was lost, other original fields changed, or the candidate was inserted.");

        static JsonElement[] ImportMetadata(JsonElement stores) => stores.GetProperty("meta").EnumerateArray()
            .Where(row => row.GetProperty("key").GetString()!.StartsWith("[\"todo-import-", StringComparison.Ordinal)).ToArray();
        Require(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(ImportMetadata(seed)),
            JsonSerializer.SerializeToElement(ImportMetadata(after))),
            "The original import receipt or mapping changed, or a candidate receipt or mapping was created.");
    }

    private static async Task VerifyBackupAsync(string path, string hash, JsonElement? expected)
    {
        await using var backup = await TodoRestoreFiles.OpenAsync(path, hash);
        using var document = JsonDocument.Parse(backup.Json);
        if (expected is JsonElement before)
            NativeTodoRestoreFlow.RequireStoresMatch(before, document.RootElement.GetProperty("payload").GetProperty("stores"),
                allowEmptyComposer: false);
    }

    private static string ReadUnfinishedTodo(JsonElement row)
    {
        var id = row.GetProperty("id").GetString();
        Require(Guid.TryParseExact(id, "D", out _) && row.GetProperty("completed").GetInt32() == 0 &&
            row.GetProperty("version").GetInt32() == 1 && row.GetProperty("deleted_at").ValueKind == JsonValueKind.Null,
            "Expected a non-deleted unfinished version 1 synthetic todo.");
        return id!;
    }

    private static async Task<byte[]> ReadBounded(string path)
    {
        Require(new FileInfo(path).Length is > 0 and <= 1024 * 1024, "Expected a bounded synthetic website download.");
        return await File.ReadAllBytesAsync(path);
    }

    private static void Capture(Window dialog, string root, string name) =>
        WindowControls.CaptureFrame(new WindowInteropHelper(dialog).Handle, Path.Combine(root, name));

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
