using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class NativeWebTodoPositiveFlow
{
    private const string Apply = "web-todo-positive";
    private const string Restart = "web-todo-positive-restart";
    private const string Seed = "web-todo-conflict-seed";
    private const string SourceNamespace = "synthetic:authenticated-web-desktop-export";
    private const string LocalOwner = "00000000-0000-4000-8000-000000000001";
    private const string Scope = "local:v1:" + LocalOwner;

    internal static bool IsPhase(string phase) => phase is Apply or Restart;

    internal static int Run(string phase, string root, string site)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                await ExerciseAsync(app, phase, root, site);
                Console.WriteLine("PASS " + phase + " synthetic mixed duplicate and new website todos");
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
        var backupPath = Path.Combine(root, "synthetic-web-positive-before.json");
        var originalBytes = await ReadSource(originalPath);
        var mixedBytes = await ReadSource(mixedPath);
        var originalHash = Hash(originalBytes);
        var mixedHash = Hash(mixedBytes);
        using var original = JsonDocument.Parse(originalBytes);
        using var mixed = JsonDocument.Parse(mixedBytes);
        using var seed = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, Seed + "-result.json")));
        var seedResult = seed.RootElement;
        var owner = original.RootElement.GetProperty("owner_id").GetString()!;
        var oldTodo = ReadRows(original.RootElement, owner, 1).Single();
        var oldId = oldTodo.GetProperty("id").GetString()!;
        var mixedRows = ReadRows(mixed.RootElement, owner, 2);
        Require(JsonElement.DeepEquals(oldTodo, mixedRows.Single(row => row.GetProperty("id").GetString() == oldId)),
            "The follow-up website export changed the expected exact duplicate.");
        var newTodo = mixedRows.Single(row => row.GetProperty("id").GetString() != oldId);
        var newId = newTodo.GetProperty("id").GetString()!;
        var newExportedAt = mixed.RootElement.GetProperty("exported_at").GetString();
        var oldExportedAt = original.RootElement.GetProperty("exported_at").GetString();
        var createdAt = newTodo.GetProperty("created_at").GetString();
        Require(string.CompareOrdinal(newExportedAt, oldExportedAt) > 0 &&
            string.CompareOrdinal(createdAt, oldExportedAt) > 0 &&
            createdAt == newTodo.GetProperty("updated_at").GetString(),
            "The second browser download must include a newly created, unmodified todo.");
        Require(seedResult.GetProperty("passed").GetBoolean() &&
            seedResult.GetProperty("sourceTodoId").GetString() == oldId &&
            seedResult.GetProperty("originalSourceSha256").GetString() == originalHash &&
            seedResult.GetProperty("processId").GetInt32() != Environment.ProcessId,
            "The positive test needs an original import from a separate, successful seed process.");
        var oldReceiptId = seedResult.GetProperty("receiptId").GetString()!;
        var seedBackupHash = seedResult.GetProperty("backupSha256").GetString()!;
        await NativeWebTodoExportFlow.VerifyBackup(Path.Combine(root, "synthetic-web-conflict-before.json"),
            seedBackupHash, expectedStores: null);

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
        var newReceiptId = "";
        var backupHash = "";
        if (restart)
        {
            using var applied = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, Apply + "-result.json")));
            var prior = applied.RootElement;
            Require(prior.GetProperty("passed").GetBoolean() &&
                prior.GetProperty("changedSourceSha256").GetString() == mixedHash &&
                prior.GetProperty("oldReceiptId").GetString() == oldReceiptId &&
                prior.GetProperty("newTodoId").GetString() == newId &&
                prior.GetProperty("processId").GetInt32() != Environment.ProcessId,
                "Restart must use the same mixed browser download in a different process.");
            newReceiptId = prior.GetProperty("receiptId").GetString()!;
            backupHash = prior.GetProperty("backupSha256").GetString()!;
            var preImport = await ReadBackupStores(backupPath, backupHash);
            NativeTodoRestoreFlow.RequireStoresMatch(seedResult.GetProperty("seedStores"), preImport, allowEmptyComposer: true);
            NativeTodoRestoreFlow.RequireStoresMatch(prior.GetProperty("persistedStores"), before, allowEmptyComposer: true);
            VerifyDelta(preImport, prior.GetProperty("persistedStores"), newTodo, owner, newExportedAt, newReceiptId, backupHash);
        }
        else
        {
            NativeTodoRestoreFlow.RequireStoresMatch(seedResult.GetProperty("seedStores"), before, allowEmptyComposer: true);
            await NativeWebTodoExportFlow.VerifyTarget(daily, before, original.RootElement,
                new NativeWebTodoExportFlow.Fixture(owner, SourceNamespace, oldTodo.GetProperty("text").GetString()!, [oldId]),
                oldReceiptId, seedBackupHash);
        }

        var dialog = await NativeTodoBackupFlow.OpenMenuDialog<TodoImportWindow>(daily, "导入待办（先预览和备份）");
        var (ownerBox, sourceBox, status) = NativeWebTodoExportFlow.Controls(dialog);
        var save = ((StackPanel)((ScrollViewer)dialog.Content).Content).Children.OfType<Button>()
            .Single(button => Equals(button.Content, "保存并校验本机备份"));
        var newCount = restart ? 0 : 1;
        var duplicateCount = restart ? 2 : 1;
        JsonElement after;
        try
        {
            await OwnedRestoreDialogs.PickTodoExport(dialog, mixedPath);
            var counts = $"新增：{newCount}    完全重复：{duplicateCount}    冲突：0";
            await NativeTodoRestoreFlow.WaitUntil(() => status.Text.Contains(counts, StringComparison.Ordinal));
            Require(ownerBox.Text == owner && sourceBox.Text == SourceNamespace &&
                save.IsEnabled == !restart && !dialog.CanConfirm,
                "The native preview or backup gate did not match the selected mixed export.");
            NativeTodoRestoreFlow.RequireStoresMatch(before, await NativeTodoRestoreFlow.ReadStores(daily), allowEmptyComposer: false);
            WindowControls.CaptureFrame(new WindowInteropHelper(dialog).Handle, Path.Combine(root, phase + "-preview.png"));
            if (!restart)
            {
                await OwnedRestoreDialogs.SaveTodoImportBackup(dialog, backupPath);
                await NativeTodoRestoreFlow.WaitUntil(() => dialog.CanConfirm && status.Text.StartsWith("已校验备份：", StringComparison.Ordinal));
                backupHash = Hash(await File.ReadAllBytesAsync(backupPath));
                Require(status.Text.Contains(backupHash, StringComparison.Ordinal), "The displayed backup checksum is incorrect.");
                NativeTodoRestoreFlow.RequireStoresMatch(before, await ReadBackupStores(backupPath, backupHash), allowEmptyComposer: false);
                await OwnedRestoreDialogs.ConfirmTodoImport(dialog,
                    $"将从 {SourceNamespace}（所属人 {owner}）导入 1 条新待办，跳过 1 条完全重复记录。", yes: true);
                await NativeTodoRestoreFlow.WaitUntil(() =>
                    status.Text.StartsWith("已提交：新增 1 条，跳过 1 条完全重复记录。", StringComparison.Ordinal));
                const string label = "收据：";
                newReceiptId = status.Text.Split('\n').Single(line => line.StartsWith(label, StringComparison.Ordinal))[label.Length..].Trim();
                Require(Guid.TryParseExact(newReceiptId, "D", out _) && newReceiptId != oldReceiptId,
                    "The mixed import did not issue a distinct receipt for the single insert.");
                WindowControls.CaptureFrame(new WindowInteropHelper(dialog).Handle, Path.Combine(root, phase + "-committed.png"));
            }
            after = await NativeTodoRestoreFlow.ReadStores(daily);
            if (restart)
                NativeTodoRestoreFlow.RequireStoresMatch(before, after, allowEmptyComposer: false);
            else
                VerifyDelta(before, after, newTodo, owner, newExportedAt, newReceiptId, backupHash);
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("Native mixed import failed at visible status: " + status.Text, error);
        }
        finally { await NativeTodoRestoreFlow.Close(dialog); }

        Require((await File.ReadAllBytesAsync(originalPath)).SequenceEqual(originalBytes) &&
            (await File.ReadAllBytesAsync(mixedPath)).SequenceEqual(mixedBytes), "A source export was modified on disk.");
        await NativeTodoRestoreFlow.Close(daily);
        using var evidence = new FileStream(Path.Combine(root, phase + "-result.json"), FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(evidence, new
        {
            passed = true, phase, processId = Environment.ProcessId, sourceOwnerId = owner,
            sourceNamespace = SourceNamespace, sourceTodoId = oldId, newTodoId = newId,
            originalSourceSha256 = originalHash, changedSourceSha256 = mixedHash, newCount, duplicateCount,
            conflictCount = 0, inserted = restart ? 0 : 1, addedOriginCount = restart ? 0 : 1,
            addedReceiptCount = restart ? 0 : 1, oldReceiptId, receiptId = newReceiptId, backupSha256 = backupHash,
            originalRowUnchanged = true, originalOriginUnchanged = true, originalReceiptUnchanged = true,
            receiptContainsOnlyNewTodo = true, persistedStores = after,
        });
    }

    private static void VerifyDelta(JsonElement before, JsonElement after, JsonElement newTodo, string owner,
        string? exportedAt, string receiptId, string backupHash)
    {
        var id = newTodo.GetProperty("id").GetString()!;
        var entities = Additions(before.GetProperty("entities"), after.GetProperty("entities"));
        var meta = Additions(before.GetProperty("meta"), after.GetProperty("meta"));
        Require(entities.Count == 1 && meta.Count == 2 &&
            JsonElement.DeepEquals(before.GetProperty("outbox"), after.GetProperty("outbox")) &&
            JsonElement.DeepEquals(before.GetProperty("conflicts"), after.GetProperty("conflicts")),
            "The mixed commit did not add exactly one entity, one origin and one receipt.");
        var entityKey = Key("todo", id);
        var mapped = newTodo.EnumerateObject().ToDictionary(field => field.Name,
            field => field.Name == "completed" ? (object)false : field.Value);
        Require(JsonElement.DeepEquals(entities[entityKey],
            JsonSerializer.SerializeToElement(new { key = entityKey, scope = Scope, kind = "todo", id, value = mapped })),
            "The sole added entity is not the expected new website todo.");
        var originKey = Key("todo-import-origin-v1", SourceNamespace, owner, id);
        Require(JsonElement.DeepEquals(meta[originKey], JsonSerializer.SerializeToElement(new
        {
            key = originKey, origin = new { sourceNamespace = SourceNamespace, sourceOwnerId = owner, sourceId = id, targetId = id }, receiptId,
        })), "The sole new origin does not link the new todo and its receipt.");
        var receipt = meta[Key("todo-import-receipt-v1", receiptId)];
        var payload = receipt.GetProperty("payload");
        Require(receipt.GetProperty("state").GetString() == "applied" &&
            payload.GetProperty("receiptId").GetString() == receiptId &&
            payload.GetProperty("ids").EnumerateArray().Select(value => value.GetString()).SequenceEqual([id]) &&
            payload.GetProperty("sourceNamespace").GetString() == SourceNamespace &&
            payload.GetProperty("sourceOwnerId").GetString() == owner &&
            payload.GetProperty("targetOwnerId").GetString() == LocalOwner &&
            payload.GetProperty("exportedAt").GetString() == exportedAt &&
            payload.GetProperty("before").GetString() == "absent" &&
            payload.GetProperty("backupSha256").GetString() == backupHash,
            "The added receipt does not record only the new todo and the verified backup.");
    }

    private static Dictionary<string, JsonElement> Additions(JsonElement before, JsonElement after)
    {
        var additions = after.EnumerateArray().ToDictionary(row => row.GetProperty("key").GetString()!, StringComparer.Ordinal);
        foreach (var oldRow in before.EnumerateArray())
            Require(additions.Remove(oldRow.GetProperty("key").GetString()!, out var retained) &&
                JsonElement.DeepEquals(oldRow, retained), "An existing row or its import metadata was removed or altered.");
        return additions;
    }

    private static async Task<JsonElement> ReadBackupStores(string path, string hash)
    {
        await using var backup = await TodoRestoreFiles.OpenAsync(path, hash);
        using var json = JsonDocument.Parse(backup.Json);
        var payload = json.RootElement.GetProperty("payload");
        Require(Hash(Encoding.UTF8.GetBytes(payload.GetRawText())) == json.RootElement.GetProperty("sha256").GetString(),
            "The saved mixed import backup failed its logical checksum.");
        return payload.GetProperty("stores").Clone();
    }

    private static JsonElement[] ReadRows(JsonElement source, string owner, int count)
    {
        var rows = source.GetProperty("todos").EnumerateArray().ToArray();
        Require(source.GetProperty("format").GetString() == "haoduoyu-business-todos-v1" &&
            source.GetProperty("coverage").GetString() == "todos-only-v1" &&
            source.GetProperty("namespace").GetString() == SourceNamespace &&
            source.GetProperty("owner_id").GetString() == owner && owner != LocalOwner &&
            Guid.TryParseExact(owner, "D", out _) && rows.Length == count &&
            rows.All(row => Guid.TryParseExact(row.GetProperty("id").GetString(), "D", out _) &&
                row.GetProperty("deleted_at").ValueKind == JsonValueKind.Null &&
                row.GetProperty("completed").GetInt32() == 0 && row.GetProperty("version").GetInt32() == 1),
            "Expected only the authenticated synthetic v1 todo fixtures.");
        return rows;
    }

    private static async Task<byte[]> ReadSource(string path)
    {
        Require(new FileInfo(path).Length is > 0 and <= 1024 * 1024, "Expected a bounded synthetic website download.");
        return await File.ReadAllBytesAsync(path);
    }

    private static string Key(params string[] parts) => JsonSerializer.Serialize(new[] { Scope }.Concat(parts));
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
