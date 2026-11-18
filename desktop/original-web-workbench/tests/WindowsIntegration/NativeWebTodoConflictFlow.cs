using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class NativeWebTodoConflictFlow
{
    private const string Seed = "web-todo-conflict-seed";
    private const string Conflict = "web-todo-conflict";
    private const string Restart = "web-todo-conflict-restart";
    private const string MixedSeed = "web-todo-mixed-seed";
    private const string MixedConflict = "web-todo-mixed";
    private const string MixedRestart = "web-todo-mixed-restart";
    private const string SourceNamespace = "synthetic:authenticated-web-desktop-export";
    private const string ConflictNotice = "有冲突。请核对导出和本机记录，本批不能导入。";

    internal static bool IsPhase(string phase) => phase is Seed or Conflict or Restart
        or MixedSeed or MixedConflict or MixedRestart;

    internal static int Run(string phase, string root, string site)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                await ExerciseAsync(app, phase, root, site);
                Console.WriteLine("PASS " + phase + " synthetic website todo conflict");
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
        var seed = phase is Seed or MixedSeed;
        var mixed = phase is MixedSeed or MixedConflict or MixedRestart;
        var files = SyntheticTrial.Enabled ? SyntheticTrial.FileDialogDirectory : root;
        var originalPath = Path.Combine(files, "synthetic-web-todos-original.json");
        var changedPath = Path.Combine(files, "synthetic-web-todos-changed.json");
        var backupPath = Path.Combine(files, "synthetic-web-conflict-before.json");
        Require(!seed || !File.Exists(changedPath), "The changed web export must arrive after the seed import.");
        var originalBytes = await ReadBounded(originalPath);
        var changedBytes = seed ? null : await ReadBounded(changedPath);
        var originalHash = Hash(originalBytes);
        var changedHash = changedBytes is null ? null : Hash(changedBytes);
        using var original = JsonDocument.Parse(originalBytes);
        using var changed = changedBytes is null ? null : JsonDocument.Parse(changedBytes);
        var originalRow = ReadExportRows(original.RootElement, 1).Single();
        ValidateTodo(originalRow, 0, 1);
        var fixture = new NativeWebTodoExportFlow.Fixture(
            original.RootElement.GetProperty("owner_id").GetString()!, SourceNamespace,
            originalRow.GetProperty("text").GetString()!, [originalRow.GetProperty("id").GetString()!]);
        var newCandidateId = changed is null ? null
            : VerifyChangedExport(original.RootElement, originalRow, changed.RootElement, fixture, mixed);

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
        var receiptId = "";
        var backupSha256 = "";
        if (seed)
        {
            Require(new[] { "entities", "conflicts", "outbox" }.All(store => before.GetProperty(store).GetArrayLength() == 0),
                "The synthetic first import requires an empty target.");
        }
        else
        {
            var seedPhase = mixed ? MixedSeed : Seed;
            using var initial = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, seedPhase + "-result.json")));
            var baseline = initial.RootElement;
            Require(baseline.GetProperty("passed").GetBoolean() &&
                baseline.GetProperty("originalSourceSha256").GetString() == originalHash &&
                baseline.GetProperty("processId").GetInt32() != Environment.ProcessId,
                "The original export or first process does not match the seed run.");
            receiptId = baseline.GetProperty("receiptId").GetString()!;
            backupSha256 = baseline.GetProperty("backupSha256").GetString()!;
            if (phase is Restart or MixedRestart)
            {
                var conflictPhase = mixed ? MixedConflict : Conflict;
                using var rejected = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, conflictPhase + "-result.json")));
                Require(rejected.RootElement.GetProperty("passed").GetBoolean() &&
                    rejected.RootElement.GetProperty("changedSourceSha256").GetString() == changedHash &&
                    rejected.RootElement.GetProperty("processId").GetInt32() != Environment.ProcessId,
                    "Restart must check the same refused export in a separate process.");
            }
            // A normal workbench close may initialize one blank composer entry.
            NativeTodoRestoreFlow.RequireStoresMatch(baseline.GetProperty("seedStores"), before, allowEmptyComposer: true);
            await NativeWebTodoExportFlow.VerifyBackup(backupPath, backupSha256, expectedStores: null);
            await NativeWebTodoExportFlow.VerifyTarget(daily, before, original.RootElement, fixture, receiptId, backupSha256);
            if (newCandidateId is not null) VerifyNewCandidateAbsent(before, newCandidateId);
        }

        var dialog = await NativeTodoBackupFlow.OpenMenuDialog<TodoImportWindow>(daily, "导入待办（先预览和备份）");
        var (owner, sourceNamespace, status) = NativeWebTodoExportFlow.Controls(dialog);
        var panel = (StackPanel)((ScrollViewer)dialog.Content).Content;
        var save = panel.Children.OfType<Button>().Single(button => Equals(button.Content, "保存并校验本机备份"));
        var confirm = panel.Children.OfType<Button>().Single(button => Equals(button.Content, "确认导入"));
        var newCount = seed || mixed ? 1 : 0;
        var conflictCount = seed ? 0 : 1;
        var counts = $"新增：{newCount}    完全重复：0    冲突：{conflictCount}";
        JsonElement after;
        try
        {
            Require(owner.IsReadOnly && sourceNamespace.IsReadOnly && owner.Text.Length == 0 && sourceNamespace.Text.Length == 0,
                "The native source fields must be initially empty and read-only.");
            await OwnedRestoreDialogs.PickTodoExport(dialog, seed ? originalPath : changedPath);
            await NativeTodoRestoreFlow.WaitUntil(() => status.Text.Contains(counts, StringComparison.Ordinal));
            Require(owner.Text == fixture.Owner && sourceNamespace.Text == fixture.SourceNamespace,
                "The selected export did not fill the expected source identity.");
            Require(save.IsEnabled == seed && !confirm.IsEnabled && !dialog.CanConfirm,
                "Preview unexpectedly enabled a write or disabled the valid first backup.");
            Require(seed || status.Text.Contains(ConflictNotice, StringComparison.Ordinal),
                "A conflict preview did not explain why the batch is blocked.");
            NativeTodoRestoreFlow.RequireStoresMatch(before, await NativeTodoRestoreFlow.ReadStores(daily), allowEmptyComposer: false);
            WindowControls.CaptureFrame(new WindowInteropHelper(dialog).Handle, Path.Combine(root, phase + "-preview.png"));

            if (seed)
            {
                await OwnedRestoreDialogs.SaveTodoImportBackup(dialog, backupPath);
                await NativeTodoRestoreFlow.WaitUntil(() => dialog.CanConfirm &&
                    status.Text.StartsWith("已校验备份：", StringComparison.Ordinal));
                backupSha256 = Hash(await File.ReadAllBytesAsync(backupPath));
                Require(status.Text.Contains(backupSha256, StringComparison.Ordinal), "The visible and actual backup hashes differ.");
                await NativeWebTodoExportFlow.VerifyBackup(backupPath, backupSha256, before);
                await OwnedRestoreDialogs.ConfirmTodoImport(dialog, fixture.ConfirmationBody, yes: true);
                await NativeTodoRestoreFlow.WaitUntil(() => status.Text.StartsWith("已提交：新增 1 条", StringComparison.Ordinal));
                const string receiptLabel = "收据：";
                receiptId = status.Text.Split('\n').Single(line => line.StartsWith(receiptLabel, StringComparison.Ordinal))[receiptLabel.Length..].Trim();
                Require(Guid.TryParseExact(receiptId, "D", out _), "The confirmed original import did not return a receipt.");
            }
            else
            {
                var refusedPath = Path.Combine(files, phase + "-refused-backup.json");
                Require(await dialog.SaveBackupToAsync(refusedPath) is null && await dialog.ApplyConfirmedAsync() is null &&
                    !File.Exists(refusedPath), "A conflicting batch reached the native backup or write path.");
            }
            after = await NativeTodoRestoreFlow.ReadStores(daily);
            if (!seed) NativeTodoRestoreFlow.RequireStoresMatch(before, after, allowEmptyComposer: false);
            await NativeWebTodoExportFlow.VerifyTarget(daily, after, original.RootElement, fixture, receiptId, backupSha256);
            if (newCandidateId is not null) VerifyNewCandidateAbsent(after, newCandidateId);
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("Native conflict test failed at visible status: " + status.Text, error);
        }
        finally { await NativeTodoRestoreFlow.Close(dialog); }

        Require((await File.ReadAllBytesAsync(originalPath)).SequenceEqual(originalBytes) &&
            (changedBytes is null || (await File.ReadAllBytesAsync(changedPath)).SequenceEqual(changedBytes)),
            "Desktop import modified an original browser download.");
        await NativeTodoRestoreFlow.Close(daily);
        var retained = after.GetProperty("entities").EnumerateArray().Single().GetProperty("value");
        bool? newCandidateAbsent = newCandidateId is null ? null : true;
        using var result = new FileStream(Path.Combine(root, phase + "-result.json"), FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(result, new
        {
            passed = true, phase, processId = Environment.ProcessId, sourceOwnerId = fixture.Owner,
            sourceNamespace = fixture.SourceNamespace, sourceTodoId = fixture.OrderedIds[0],
            originalSourceSha256 = originalHash, changedSourceSha256 = changedHash,
            newCount, duplicateCount = 0, conflictCount, receiptId, backupSha256,
            backupBlocked = !seed, confirmationBlocked = !seed, allStoresUnchanged = !seed,
            newCandidateId, newCandidateEntityAbsent = newCandidateAbsent,
            newCandidateOriginAbsent = newCandidateAbsent, newCandidateReceiptAbsent = newCandidateAbsent,
            retainedCompleted = retained.GetProperty("completed").GetBoolean(),
            retainedVersion = retained.GetProperty("version").GetInt32(),
            seedStores = seed ? after : (JsonElement?)null,
        });
    }

    private static JsonElement[] ReadExportRows(JsonElement export, int count)
    {
        Require(export.GetProperty("format").GetString() == "haoduoyu-business-todos-v1" &&
            export.GetProperty("coverage").GetString() == "todos-only-v1" &&
            export.GetProperty("namespace").GetString() == SourceNamespace &&
            Guid.TryParseExact(export.GetProperty("owner_id").GetString(), "D", out _),
            "Expected a synthetic website todo export and its source identity.");
        var rows = export.GetProperty("todos").EnumerateArray().ToArray();
        Require(rows.Length == count, "The synthetic website download has an unexpected todo count.");
        return rows;
    }

    private static void ValidateTodo(JsonElement row, int completed, int version)
    {
        Require(Guid.TryParseExact(row.GetProperty("id").GetString(), "D", out _) &&
            row.GetProperty("deleted_at").ValueKind == JsonValueKind.Null &&
            row.GetProperty("completed").GetInt32() == completed && row.GetProperty("version").GetInt32() == version,
            "Expected a non-deleted todo with the expected completion and version.");
    }

    private static string? VerifyChangedExport(JsonElement original, JsonElement row, JsonElement changed,
        NativeWebTodoExportFlow.Fixture fixture, bool mixed)
    {
        var rows = ReadExportRows(changed, mixed ? 2 : 1);
        var originalId = fixture.OrderedIds[0];
        var modified = rows.Single(todo => todo.GetProperty("id").GetString() == originalId);
        ValidateTodo(modified, 1, 2);
        Require(changed.GetProperty("owner_id").GetString() == fixture.Owner &&
            string.CompareOrdinal(changed.GetProperty("exported_at").GetString(), original.GetProperty("exported_at").GetString()) > 0 &&
            string.CompareOrdinal(modified.GetProperty("updated_at").GetString(), row.GetProperty("updated_at").GetString()) > 0 &&
            row.EnumerateObject().Count() == modified.EnumerateObject().Count() &&
            row.EnumerateObject().Where(field => field.Name is not ("completed" or "version" or "updated_at"))
                .All(field => modified.TryGetProperty(field.Name, out var value) && JsonElement.DeepEquals(field.Value, value)),
            "The second website download must change only the completion and revision of the same source todo.");
        if (!mixed) return null;

        var candidate = rows.Single(todo => todo.GetProperty("id").GetString() != originalId);
        ValidateTodo(candidate, 0, 1);
        Require(string.CompareOrdinal(candidate.GetProperty("created_at").GetString(), original.GetProperty("exported_at").GetString()) > 0 &&
            candidate.GetProperty("updated_at").GetString() == candidate.GetProperty("created_at").GetString(),
            "The mixed download must contain a newly created, unmodified todo.");
        return candidate.GetProperty("id").GetString()!;
    }

    private static void VerifyNewCandidateAbsent(JsonElement stores, string id)
    {
        Require(!stores.GetProperty("entities").EnumerateArray().Any(row => row.GetProperty("id").GetString() == id),
            "The new candidate reached the desktop entities store.");
        var metadata = stores.GetProperty("meta").EnumerateArray().ToArray();
        Require(!metadata.Any(row => row.TryGetProperty("origin", out var origin) &&
            origin.GetProperty("sourceId").GetString() == id), "The new candidate received a desktop source mapping.");
        Require(!metadata.Any(row => row.TryGetProperty("payload", out var receipt) &&
            receipt.TryGetProperty("ids", out var ids) && ids.EnumerateArray().Any(value => value.GetString() == id)),
            "The new candidate appeared in a desktop import receipt.");
    }

    private static async Task<byte[]> ReadBounded(string path)
    {
        Require(new FileInfo(path).Length is > 0 and <= 1024 * 1024, "Expected a bounded synthetic website download.");
        var bytes = await File.ReadAllBytesAsync(path);
        Require(bytes.Length is > 0 and <= 1024 * 1024, "Expected a bounded synthetic website download.");
        return bytes;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
