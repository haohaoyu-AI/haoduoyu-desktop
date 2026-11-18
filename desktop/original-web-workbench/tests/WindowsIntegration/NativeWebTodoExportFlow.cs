using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class NativeWebTodoExportFlow
{
    private const string LocalOwner = "00000000-0000-4000-8000-000000000001";
    private const string Scope = "local:v1:" + LocalOwner;

    internal sealed record Fixture(string Owner, string SourceNamespace, string ActiveText, string[] OrderedIds)
    {
        internal string ConfirmationBody => $"将从 {SourceNamespace}（所属人 {Owner}）导入 {OrderedIds.Length} 条新待办，跳过 0 条完全重复记录。";
    }

    internal static int Run(string root, string site)
    {
        var priorPath = Path.Combine(root, "web-todo-import-result.json");
        var restart = File.Exists(priorPath);
        var phase = restart ? "web-todo-import-restart" : "web-todo-import";
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                var sourcePath = Path.Combine(root, "synthetic-web-todos.json");
                var backupPath = Path.Combine(root, "synthetic-web-import-before.json");
                Require(new FileInfo(sourcePath).Length is > 0 and <= 1024 * 1024,
                    "Expected a bounded synthetic backend response.");
                var sourceBytes = await File.ReadAllBytesAsync(sourcePath);
                Require(sourceBytes.Length is > 0 and <= 1024 * 1024, "Expected a bounded synthetic backend response.");
                using var source = JsonDocument.Parse(sourceBytes);
                var fixture = ValidateFixture(source.RootElement);
                var sourceSha256 = Hash(sourceBytes);
                using var manifest = typeof(OriginalUiWindow).Assembly.GetManifestResourceStream("HostAssetManifest")
                    ?? throw new InvalidDataException("The frozen site manifest was not embedded.");
                using var buffer = new MemoryStream();
                await manifest.CopyToAsync(buffer);
                var assets = AssetCatalog.Load(site, buffer.ToArray());
                var daily = new OriginalUiWindow(assets, FileSystemTrust.PrepareProfile(root), Path.Combine(root, "recover"), showLocalDataTools: true);
                app.MainWindow = daily;
                daily.Show();
                await daily.Ready.WaitAsync(TimeSpan.FromSeconds(30));
                Require(await daily.Core.ExecuteScriptAsync("typeof globalThis.haoduoyuDesktopImport") == "\"undefined\"",
                    "The pinned page had access to the native import controller.");

                var before = await NativeTodoRestoreFlow.ReadStores(daily);
                string receiptId;
                string backupSha256;
                if (restart)
                {
                    using var prior = JsonDocument.Parse(await File.ReadAllBytesAsync(priorPath));
                    Require(prior.RootElement.GetProperty("passed").GetBoolean() &&
                        prior.RootElement.GetProperty("sourceSha256").GetString() == sourceSha256,
                        "The backend-produced source file changed across process restart.");
                    Require(prior.RootElement.GetProperty("processId").GetInt32() != Environment.ProcessId,
                        "The persisted import was not checked in a new process.");
                    receiptId = prior.RootElement.GetProperty("receiptId").GetString()!;
                    backupSha256 = prior.RootElement.GetProperty("backupSha256").GetString()!;
                    await VerifyBackup(backupPath, backupSha256, expectedStores: null);
                    await VerifyTarget(daily, before, source.RootElement, fixture, receiptId, backupSha256);
                }
                else
                {
                    Require(before.GetProperty("entities").GetArrayLength() == 0 &&
                        before.GetProperty("outbox").GetArrayLength() == 0 &&
                        before.GetProperty("conflicts").GetArrayLength() == 0,
                        "The synthetic import refused a nonempty workbench.");
                    receiptId = "";
                    backupSha256 = "";
                }

                var dialog = await NativeTodoBackupFlow.OpenMenuDialog<TodoImportWindow>(daily, "导入待办（先预览和备份）");
                var (ownerField, namespaceField, status) = Controls(dialog);
                try
                {
                    Require(ownerField.IsReadOnly && namespaceField.IsReadOnly &&
                        ownerField.Text.Length == 0 && namespaceField.Text.Length == 0,
                        "Source identity fields must begin empty and require no manual entry.");
                    var counts = restart ? "新增：0    完全重复：2    冲突：0" : "新增：2    完全重复：0    冲突：0";

                    async Task SelectAndVerify()
                    {
                        await OwnedRestoreDialogs.PickTodoExport(dialog, sourcePath);
                        await NativeTodoRestoreFlow.WaitUntil(() => status.Text.Contains(counts, StringComparison.Ordinal));
                        Require(ownerField.Text == fixture.Owner && namespaceField.Text == fixture.SourceNamespace &&
                            status.Text.Contains("来源：" + fixture.SourceNamespace, StringComparison.Ordinal) &&
                            status.Text.Contains("所属人：" + fixture.Owner, StringComparison.Ordinal) &&
                            !status.Text.Contains(fixture.ActiveText, StringComparison.Ordinal) &&
                            !dialog.CanConfirm, "The automatic source identity, count-only preview, or backup gate did not match.");
                        NativeTodoRestoreFlow.RequireStoresMatch(before, await NativeTodoRestoreFlow.ReadStores(daily),
                            allowEmptyComposer: false);
                    }

                    await SelectAndVerify();
                    WindowControls.CaptureFrame(new WindowInteropHelper(dialog).Handle, Path.Combine(root, phase + "-preview.png"));

                    if (!restart)
                    {
                        var discardedBackup = Path.Combine(root, "synthetic-web-reselection-before.json");
                        var discardedHash = await dialog.SaveBackupToAsync(discardedBackup);
                        Require(discardedHash is not null && dialog.CanConfirm, "The initial review did not unlock confirmation.");
                        var savedStatus = status.Text;
                        await OwnedRestoreDialogs.PickTodoExport(dialog, null);
                        Require(dialog.CanConfirm && ownerField.Text == fixture.Owner &&
                            namespaceField.Text == fixture.SourceNamespace && status.Text == savedStatus,
                            "Cancelling the picker changed the existing verified review.");

                        var invalidPath = Path.Combine(root, "synthetic-web-invalid-owner.json");
                        var invalid = JsonNode.Parse(source.RootElement.GetRawText())!.AsObject();
                        invalid["owner_id"] = "invalid-owner";
                        WriteNew(invalidPath, JsonSerializer.SerializeToUtf8Bytes(invalid));
                        await OwnedRestoreDialogs.PickTodoExport(dialog, invalidPath);
                        await NativeTodoRestoreFlow.WaitUntil(() =>
                            status.Text.StartsWith("无法安全读取或校验所选文件。", StringComparison.Ordinal) ||
                            status.Text.StartsWith("操作未通过校验。", StringComparison.Ordinal));
                        Require(ownerField.Text.Length == 0 && namespaceField.Text.Length == 0 && !dialog.CanConfirm &&
                            await dialog.SaveBackupToAsync(backupPath) is null && await dialog.ApplyConfirmedAsync() is null &&
                            !File.Exists(backupPath), "Invalid reselection retained stale source fields or a write path.");
                        await VerifyBackup(discardedBackup, discardedHash!, before);
                        NativeTodoRestoreFlow.RequireStoresMatch(before, await NativeTodoRestoreFlow.ReadStores(daily),
                            allowEmptyComposer: false);

                        await SelectAndVerify();
                        await OwnedRestoreDialogs.SaveTodoImportBackup(dialog, backupPath);
                        await NativeTodoRestoreFlow.WaitUntil(() => dialog.CanConfirm &&
                            status.Text.StartsWith("已校验备份：", StringComparison.Ordinal));
                        backupSha256 = Hash(await File.ReadAllBytesAsync(backupPath));
                        Require(status.Text.Contains(backupSha256, StringComparison.Ordinal), "The UI and saved backup hash differ.");
                        await VerifyBackup(backupPath, backupSha256, before);

                        await OwnedRestoreDialogs.ConfirmTodoImport(dialog, fixture.ConfirmationBody, yes: false);
                        Require(dialog.CanConfirm, "Declining confirmation changed the approved review.");
                        NativeTodoRestoreFlow.RequireStoresMatch(before, await NativeTodoRestoreFlow.ReadStores(daily), allowEmptyComposer: false);

                        await OwnedRestoreDialogs.ConfirmTodoImport(dialog, fixture.ConfirmationBody, yes: true);
                        await NativeTodoRestoreFlow.WaitUntil(() => status.Text.StartsWith("已提交：新增 2 条", StringComparison.Ordinal));
                        const string receiptLabel = "收据：";
                        receiptId = status.Text.Split('\n').Single(line => line.StartsWith(receiptLabel, StringComparison.Ordinal))[receiptLabel.Length..].Trim();
                        Require(Guid.TryParseExact(receiptId, "D", out _), "Native confirmation did not return a receipt ID.");
                        await VerifyTarget(daily, await NativeTodoRestoreFlow.ReadStores(daily), source.RootElement,
                            fixture, receiptId, backupSha256);
                        WindowControls.CaptureFrame(new WindowInteropHelper(dialog).Handle, Path.Combine(root, "web-todo-import-confirmed.png"));
                    }
                }
                catch (Exception error)
                {
                    throw new InvalidOperationException("Web export native import failed at visible status: " + status.Text, error);
                }
                finally { await NativeTodoRestoreFlow.Close(dialog); }

                Require((await File.ReadAllBytesAsync(sourcePath)).SequenceEqual(sourceBytes), "Desktop import modified the backend response file.");
                await VerifyBackup(backupPath, backupSha256, restart ? null : before);
                await NativeTodoRestoreFlow.Close(daily);
                WriteNew(Path.Combine(root, phase + "-result.json"), JsonSerializer.SerializeToUtf8Bytes(new
                {
                    passed = true, phase, sourceNamespace = fixture.SourceNamespace, sourceOwnerId = fixture.Owner,
                    sourceSha256, backupSha256, receiptId, active = 1, tombstones = 1, origins = 2,
                    nativeFilePicker = true, nativeBackupSave = !restart, nativeConfirmation = !restart,
                    autoSourceFields = true, sourceFieldsReadOnly = true,
                    invalidReselectionClearedReview = !restart, pickerCancelPreservedReview = !restart,
                    nativeDeclinePreservedTarget = !restart,
                    sourceFileUnchanged = true, backupVerified = true,
                    inserted = restart ? 0 : 2, exactDuplicates = restart ? 2 : 0,
                    independentProcessReopen = restart, processId = Environment.ProcessId,
                }));
                Console.WriteLine("PASS " + phase + " actual backend export and native Windows import");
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

    private static Fixture ValidateFixture(JsonElement source)
    {
        var owner = source.GetProperty("owner_id").GetString();
        var sourceNamespace = source.GetProperty("namespace").GetString();
        Require(source.GetProperty("format").GetString() == "haoduoyu-business-todos-v1" &&
            source.GetProperty("coverage").GetString() == "todos-only-v1" &&
            Guid.TryParseExact(owner, "D", out _) && owner != LocalOwner &&
            sourceNamespace is "synthetic:web-desktop-export-20261110" or "synthetic:authenticated-web-desktop-export",
            "Use the exact authenticated synthetic web fixture.");
        var rows = source.GetProperty("todos").EnumerateArray().ToArray();
        Require(rows.Length == 2 &&
            rows.Count(row => row.GetProperty("deleted_at").ValueKind == JsonValueKind.Null) == 1 &&
            rows.Count(row => row.GetProperty("deleted_at").ValueKind == JsonValueKind.String) == 1,
            "The web fixture must contain the expected active todo and deletion marker.");
        var ids = rows.Select(row => row.GetProperty("id").GetString()!).Order(StringComparer.Ordinal).ToArray();
        var activeText = rows.Single(row => row.GetProperty("deleted_at").ValueKind == JsonValueKind.Null)
            .GetProperty("text").GetString()!;
        Require(ids.Distinct(StringComparer.Ordinal).Count() == 2 && ids.All(id => Guid.TryParseExact(id, "D", out _)) &&
            !string.IsNullOrEmpty(activeText) && activeText.Any(character => character > 127),
            "The synthetic web fixture must contain two stable IDs and Unicode content.");
        return new Fixture(owner!, sourceNamespace!, activeText, ids);
    }

    internal static (TextBox Owner, TextBox Namespace, TextBlock Status) Controls(TodoImportWindow dialog)
    {
        var fields = (StackPanel)((ScrollViewer)dialog.Content).Content;
        return (
            fields.Children.OfType<TextBox>().Single(field => AutomationProperties.GetName(field) == "源数据所属人 UUID（小写）"),
            fields.Children.OfType<TextBox>().Single(field => AutomationProperties.GetName(field) == "源数据命名空间（由导出方提供）"),
            fields.Children.OfType<TextBlock>().Single(text => text.Text.Length == 0));
    }

    internal static async Task VerifyBackup(string path, string expectedHash, JsonElement? expectedStores)
    {
        await using var file = await TodoRestoreFiles.OpenAsync(path, expectedHash);
        using var json = JsonDocument.Parse(file.Json);
        var payload = json.RootElement.GetProperty("payload");
        Require(Hash(Encoding.UTF8.GetBytes(payload.GetRawText())) == json.RootElement.GetProperty("sha256").GetString(),
            "The saved import backup has an invalid logical checksum.");
        var stores = payload.GetProperty("stores");
        Require(stores.GetProperty("entities").GetArrayLength() == 0, "The backup was not captured before import.");
        if (expectedStores is JsonElement before)
            NativeTodoRestoreFlow.RequireStoresMatch(before, stores, allowEmptyComposer: false);
    }

    internal static async Task VerifyTarget(OriginalUiWindow daily, JsonElement stores, JsonElement source,
        Fixture fixture, string receiptId, string backupSha256)
    {
        var records = stores.GetProperty("entities").EnumerateArray().ToArray();
        var metadata = stores.GetProperty("meta").EnumerateArray().ToDictionary(row => row.GetProperty("key").GetString()!);
        Require(records.Length == fixture.OrderedIds.Length && stores.GetProperty("outbox").GetArrayLength() == 0 &&
            stores.GetProperty("conflicts").GetArrayLength() == 0 &&
            metadata.Keys.Count(key => key.StartsWith(Key("todo-import-origin-v1")[..^1] + ",", StringComparison.Ordinal)) == fixture.OrderedIds.Length &&
            metadata.Keys.Count(key => key.StartsWith(Key("todo-import-receipt-v1")[..^1] + ",", StringComparison.Ordinal)) == 1,
            "The actual IndexedDB counts did not match one import batch.");
        foreach (var row in source.GetProperty("todos").EnumerateArray())
        {
            var id = row.GetProperty("id").GetString()!;
            var saved = records.Single(record => record.GetProperty("key").GetString() == Key("todo", id));
            var mapped = row.EnumerateObject().ToDictionary(field => field.Name,
                field => field.Name == "completed" ? (object)(field.Value.GetInt32() == 1) : field.Value);
            var expected = JsonSerializer.SerializeToElement(new { key = Key("todo", id), scope = Scope, kind = "todo", id, value = mapped });
            Require(JsonElement.DeepEquals(saved, expected), "An imported active todo or deletion marker has different fields.");
            var origin = metadata[Key("todo-import-origin-v1", fixture.SourceNamespace, fixture.Owner, id)];
            Require(origin.GetProperty("receiptId").GetString() == receiptId &&
                JsonElement.DeepEquals(origin.GetProperty("origin"), JsonSerializer.SerializeToElement(new
                { sourceNamespace = fixture.SourceNamespace, sourceOwnerId = fixture.Owner, sourceId = id, targetId = id })),
                "An origin mapping does not match the backend identity or native receipt.");
        }
        var receipt = metadata[Key("todo-import-receipt-v1", receiptId)];
        var payload = receipt.GetProperty("payload");
        Require(receipt.GetProperty("state").GetString() == "applied" &&
            payload.GetProperty("receiptId").GetString() == receiptId &&
            payload.GetProperty("sourceNamespace").GetString() == fixture.SourceNamespace &&
            payload.GetProperty("sourceOwnerId").GetString() == fixture.Owner &&
            payload.GetProperty("targetOwnerId").GetString() == LocalOwner &&
            payload.GetProperty("exportedAt").GetString() == source.GetProperty("exported_at").GetString() &&
            payload.GetProperty("backupSha256").GetString() == backupSha256 &&
            payload.GetProperty("before").GetString() == "absent" &&
            payload.GetProperty("ids").EnumerateArray().Select(id => id.GetString()).SequenceEqual(fixture.OrderedIds),
            "The saved receipt differs from the native confirmation and verified backup.");
        var canonicalInputs = new[]
        {
            source, JsonSerializer.SerializeToElement(records.OrderBy(row => row.GetProperty("id").GetString(), StringComparer.Ordinal)),
            payload
        };
        var digests = await ReadCanonicalDigests(daily, canonicalInputs);
        Require(digests.SequenceEqual(new[]
        {
            payload.GetProperty("sourceSha256").GetString(),
            payload.GetProperty("rowsSha256").GetString(),
            receipt.GetProperty("proof").GetString()
        }), "The receipt no longer verifies against the web source and exact persisted rows.");
    }

    private static async Task<string[]> ReadCanonicalDigests(OriginalUiWindow daily, JsonElement[] inputs)
    {
        // Test-only digest probe. Encode the JSON as a string before evaluating it in the synthetic window.
        var encoded = JsonSerializer.Serialize(JsonSerializer.Serialize(inputs));
        var expression = """
            globalThis.syntheticWebExportDigests = null;
            (async encoded => {
              const canonical = item => Array.isArray(item) ? item.map(canonical) : item && typeof item === 'object'
                ? Object.fromEntries(Object.keys(item).sort().map(key => [key, canonical(item[key])])) : item;
              const digests = await Promise.all(JSON.parse(encoded).map(async item => {
                const hash = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(JSON.stringify(canonical(item))));
                return Array.from(new Uint8Array(hash), value => value.toString(16).padStart(2, '0')).join('');
              }));
              globalThis.syntheticWebExportDigests = digests;
            })(
            """ + encoded + ")";
        await daily.Core.ExecuteScriptAsync(expression).WaitAsync(TimeSpan.FromSeconds(3));
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            var answer = await daily.Core.ExecuteScriptAsync("globalThis.syntheticWebExportDigests").WaitAsync(TimeSpan.FromSeconds(3));
            if (answer.StartsWith('[')) return JsonSerializer.Deserialize<string[]>(answer)!;
            await Task.Delay(35);
        }
        throw new TimeoutException("The synthetic verification digests did not complete.");
    }

    private static string Key(params string[] parts) => JsonSerializer.Serialize(new[] { Scope }.Concat(parts));
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static void WriteNew(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
        file.Flush(flushToDisk: true);
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
