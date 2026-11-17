using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class NativeTodoRestoreFlow
{
    private const string Scope = "local:v1:00000000-0000-4000-8000-000000000001";
    private const string Date = "2026-11-10";
    private const string Stamp = Date + "T00:00:00.000Z";
    private const string ActiveId = "73000000-0000-4000-8000-000000000001";
    private const string DeletedId = "73000000-0000-4000-8000-000000000002";
    private const string ActiveText = "Synthetic recovery todo only";
    private const string PickerTitle = "选择可信的本机逻辑备份";
    internal const string ConfirmationTitle = "确认恢复到独立工作区";
    internal const string ConfirmationBody = "即将把备份恢复到独立工作区，保留当前工作台、原备份和其他已有工作区。";
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static int Run(string root, string site)
    {
        var phase = File.Exists(Path.Combine(root, "daily-restore-result.json")) ? "daily-restore-restart" : "daily-restore";
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                using var manifest = typeof(OriginalUiWindow).Assembly.GetManifestResourceStream("HostAssetManifest")
                    ?? throw new InvalidDataException("The frozen site manifest was not embedded.");
                using var buffer = new MemoryStream();
                await manifest.CopyToAsync(buffer);
                var assets = AssetCatalog.Load(site, buffer.ToArray());
                var recover = Path.Combine(root, "recover");
                var daily = new OriginalUiWindow(assets, FileSystemTrust.PrepareProfile(root), recover);
                app.MainWindow = daily;
                daily.Show();
                await daily.Ready.WaitAsync(TimeSpan.FromSeconds(30));
                var before = await ReadStores(daily);
                var backup = Path.Combine(root, "synthetic-desktop-recovery.json");
                var (bytes, expected) = MakeBackup();
                var sha256 = Hash(bytes);
                var id = sha256[..20];

                if (phase == "daily-restore")
                    await VerifyRecovery(daily, root, recover, backup, bytes, expected, id, sha256);
                else
                {
                    Require(File.ReadAllBytes(backup).SequenceEqual(bytes), "The original recovery input changed across process restart.");
                    var reopened = await daily.OpenRecoveredWorkspaceAsync(id);
                    await VerifyTarget(reopened, expected, id, allowEmptyComposer: true);
                    await VerifyChangedTargetRefused(daily, reopened, backup, sha256, id, expected);
                }

                Require(JsonElement.DeepEquals(before, await ReadStores(daily)), "Restore changed the isolated daily workbench.");
                Require(File.ReadAllBytes(backup).SequenceEqual(bytes), "Restore changed the selected backup bytes.");
                Require(RecoveryWorkspace.CompletedIds(recover).SequenceEqual(new[] { id }),
                    "Exactly one completed recovery workspace was expected.");
                var complete = Path.Combine(recover, id, "complete.json");
                Require(File.Exists(complete), "Completion marker is missing.");
                await Close(daily);
                WriteNewFile(Path.Combine(root, phase + "-result.json"), JsonSerializer.SerializeToUtf8Bytes(new
                {
                    passed = true, phase, workspaceId = id, backupSha256 = sha256,
                    isolatedDailyUnchanged = true, inputUnchanged = true, actualRecoveryWindow = true,
                    entities = 2, outbox = 0, conflicts = 0, meta = 1,
                    pickerCancel = phase == "daily-restore",
                    declinedConfirmation = phase == "daily-restore",
                    invalidAndCorruptedRejected = phase == "daily-restore",
                    incompatibleVersionRejected = phase == "daily-restore",
                    incompleteIntentRefusedAndResumed = phase == "daily-restore",
                    duplicateRestoreVerified = phase == "daily-restore",
                    separateProcessReopen = phase == "daily-restore-restart",
                    changedTargetRefused = phase == "daily-restore-restart",
                    interactive = Environment.UserInteractive, sessionId = Process.GetCurrentProcess().SessionId,
                }));
                Console.WriteLine("PASS " + phase + " native backup recovery with synthetic data only");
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

    private static async Task VerifyRecovery(OriginalUiWindow daily, string root, string recover,
        string backup, byte[] bytes, JsonElement expected, string id, string sha256)
    {
        WriteNewFile(backup, bytes);
        var malformed = Path.Combine(root, "synthetic-malformed-recovery.json");
        WriteNewFile(malformed, "{\"payload\":"u8.ToArray());
        var corrupt = Path.Combine(root, "synthetic-checksum-mismatch.json");
        var changed = System.Text.Encoding.UTF8.GetString(bytes).Replace(ActiveText, ActiveText + " changed", StringComparison.Ordinal);
        WriteNewFile(corrupt, System.Text.Encoding.UTF8.GetBytes(changed));
        var incompatible = Path.Combine(root, "synthetic-incompatible-recovery.json");
        WriteNewFile(incompatible, System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(bytes)
            .Replace(TodoRestoreFiles.Format, "haoduoyu-desktop-logical-backup-v2", StringComparison.Ordinal)));

        var dialog = daily.OpenTodoRestore() ?? throw new InvalidOperationException("The native restore entry is unavailable.");
        dialog.Show();
        try
        {
            var initialStatus = dialog.StatusText;
            await OwnedRestoreDialogs.Pick(dialog, PickerTitle, null);
            Require(!dialog.CanConfirm && dialog.StatusText == initialStatus && NoWorkspace(recover),
                "Canceling the file picker altered the preview or created a workspace.");
            await OwnedRestoreDialogs.Pick(dialog, PickerTitle, malformed);
            await WaitUntil(() => dialog.StatusText.StartsWith("无法安全读取所选文件", StringComparison.Ordinal));
            Require(!dialog.CanConfirm && NoWorkspace(recover), "Malformed JSON created a recovery workspace.");
            await OwnedRestoreDialogs.Pick(dialog, PickerTitle, incompatible);
            await WaitUntil(() => dialog.StatusText.StartsWith("无法安全读取所选文件", StringComparison.Ordinal));
            Require(!dialog.CanConfirm && NoWorkspace(recover), "An incompatible backup created a recovery workspace.");
            await OwnedRestoreDialogs.Pick(dialog, PickerTitle, corrupt);
            await WaitUntil(() => dialog.StatusText.StartsWith("备份未通过格式、内容或校验值检查", StringComparison.Ordinal));
            Require(!dialog.CanConfirm && NoWorkspace(recover), "Corrupted backup created a recovery workspace.");

            await Preview(dialog, backup, sha256);
            await OwnedRestoreDialogs.Confirm(dialog, ConfirmationTitle, ConfirmationBody, yes: false);
            Require(dialog.CanConfirm && NoWorkspace(recover), "Declining confirmation created a recovery workspace.");
            WindowControls.CaptureFrame(new WindowInteropHelper(dialog).Handle, Path.Combine(root, "daily-restore-preview.png"));

            // Model a prior stop after a real, durable intent marker but before recovery completed.
            var pending = RecoveryWorkspace.Begin(recover, sha256);
            Require(pending.Id == id && !pending.Completed && RecoveryWorkspace.CompletedIds(recover).Length == 0,
                "Incomplete intent appeared in the completed workspace list.");
            try
            {
                await daily.OpenRecoveredWorkspaceAsync(id);
                throw new InvalidOperationException("An incomplete workspace was openable.");
            }
            catch (TodoImportException error) when (error.Code == "RESTORE_WORKSPACE_INCOMPLETE") { }

            await OwnedRestoreDialogs.Confirm(dialog, ConfirmationTitle, ConfirmationBody, yes: true);
            await WaitUntil(() => dialog.LastFailure is not null || dialog.StatusText.StartsWith("已恢复到独立工作区。", StringComparison.Ordinal));
            if (dialog.LastFailure is { } failure) throw failure;
            Require(dialog.StatusText.Contains(id, StringComparison.Ordinal), "The dialog did not identify the actual workspace.");
            var target = VisibleRecovery(id);
            await VerifyTarget(target, expected, id);
            WindowControls.CaptureFrame(new WindowInteropHelper(target).Handle, Path.Combine(root, "daily-restore-target.png"));
            await Close(target);

            await Preview(dialog, backup, sha256);
            await OwnedRestoreDialogs.Confirm(dialog, ConfirmationTitle, ConfirmationBody, yes: true);
            await WaitUntil(() => dialog.StatusText.StartsWith("此备份对应的工作区已经恢复，核对通过。", StringComparison.Ordinal) ||
                dialog.StatusText.StartsWith("此备份对应的工作区已有不同内容", StringComparison.Ordinal) || dialog.LastFailure is not null);
            if (!dialog.StatusText.StartsWith("此备份对应的工作区已经恢复，核对通过。", StringComparison.Ordinal))
            {
                var diagnostic = await daily.OpenRecoveredWorkspaceAsync(id);
                await File.WriteAllTextAsync(Path.Combine(root, "daily-restore-synthetic-replay-stores.json"), (await ReadStores(diagnostic)).GetRawText());
                await Close(diagnostic);
                throw new InvalidOperationException("Unedited replay was refused.", dialog.LastFailure);
            }
            var replay = VisibleRecovery(id);
            await VerifyTarget(replay, expected, id, allowEmptyComposer: true);
            await Close(replay);
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("Restore acceptance failed at visible status: " + dialog.StatusText, error);
        }
        finally { dialog.Close(); }
    }

    private static async Task VerifyChangedTargetRefused(OriginalUiWindow daily, OriginalUiWindow reopened,
        string backup, string sha256, string id, JsonElement expected)
    {
        // A test-only edit of the recovered synthetic workspace simulates the owner continuing work there.
        var marker = JsonSerializer.Serialize(new { key = Key("recovery-test"), value = "synthetic user edit after recovery" });
        await reopened.Core.ExecuteScriptAsync("""
            globalThis.syntheticRecoveryEdited = false;
            (() => {
              const req = indexedDB.open('haoduoyu-standalone-local-v1');
              req.onupgradeneeded = () => req.transaction.abort();
              req.onsuccess = () => {
                const db = req.result;
                const tx = db.transaction(['meta'], 'readwrite');
                tx.objectStore('meta').put(
            """ + marker + """
                );
                tx.oncomplete = () => { db.close(); globalThis.syntheticRecoveryEdited = true; };
              };
            })()
            """);
        var deadline = Stopwatch.StartNew();
        while (await reopened.Core.ExecuteScriptAsync("globalThis.syntheticRecoveryEdited") != "true")
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Synthetic recovery edit did not commit.");
            await Task.Delay(50);
        }
        var edited = await ReadStores(reopened);
        Require(!JsonElement.DeepEquals(edited, expected), "The synthetic edit did not change the recovery workspace.");
        await Close(reopened);
        var dialog = daily.OpenTodoRestore() ?? throw new InvalidOperationException("The recovery entry is unavailable after reopening.");
        dialog.Show();
        try
        {
            await Preview(dialog, backup, sha256);
            await OwnedRestoreDialogs.Confirm(dialog, ConfirmationTitle, ConfirmationBody, yes: true);
            await WaitUntil(() => dialog.StatusText.StartsWith("此备份对应的工作区已有不同内容", StringComparison.Ordinal));
        }
        finally { dialog.Close(); }
        var preserved = await daily.OpenRecoveredWorkspaceAsync(id);
        Require(JsonElement.DeepEquals(edited, await ReadStores(preserved)), "A refused recovery changed the edited target.");
        await Close(preserved);
    }

    internal static OriginalUiWindow VisibleRecovery(string id) =>
        Application.Current.Windows.OfType<OriginalUiWindow>()
            .Single(window => window.IsVisible && window.IsEnabled && window.Title.Contains("恢复工作区 " + id, StringComparison.Ordinal));

    private static bool NoWorkspace(string recoveryRoot) =>
        !Directory.Exists(recoveryRoot) || !Directory.EnumerateFileSystemEntries(recoveryRoot).Any();

    internal static async Task Preview(TodoRestoreWindow dialog, string backup, string sha256, string privateText = ActiveText)
    {
        await OwnedRestoreDialogs.Pick(dialog, PickerTitle, backup);
        await WaitUntil(() => dialog.CanConfirm && dialog.StatusText.StartsWith("已通过备份预览。", StringComparison.Ordinal));
        Require(dialog.StatusText.Contains(sha256, StringComparison.Ordinal) &&
            dialog.StatusText.Contains("业务记录：2", StringComparison.Ordinal) &&
            !dialog.StatusText.Contains(privateText, StringComparison.Ordinal), "The visible preview did not match the digest/count contract.");
    }

    internal static async Task VerifyTarget(OriginalUiWindow target, JsonElement expected, string id, bool allowEmptyComposer = false)
    {
        Require(target.IsVisible && target.IsEnabled && target.Title.Contains("恢复工作区 " + id, StringComparison.Ordinal),
            "The restored data did not open in an independent visible workbench.");
        RequireStoresMatch(expected, await ReadStores(target), allowEmptyComposer);
    }

    internal static void RequireStoresMatch(JsonElement expected, JsonElement actual, bool allowEmptyComposer)
    {
        foreach (var store in expected.EnumerateObject())
        {
            var actualStore = actual.GetProperty(store.Name);
            if (store.Name != "meta" || !allowEmptyComposer)
            {
                Require(JsonElement.DeepEquals(store.Value, actualStore), "Restored store differs from the backup: " + store.Name);
                continue;
            }
            var expectedRows = store.Value.EnumerateArray().ToDictionary(row => row.GetProperty("key").GetString()!);
            foreach (var row in actualStore.EnumerateArray())
            {
                var key = row.GetProperty("key").GetString()!;
                if (expectedRows.Remove(key, out var original))
                    Require(JsonElement.DeepEquals(original, row), "Recovered metadata from backup changed.");
                else
                    Require(row.TryGetProperty("format", out var format) && format.GetString() == "haoduoyu-local-composer-v1" &&
                        row.GetProperty("text").GetString() == "" && row.GetProperty("revision").GetInt32() == 1,
                        "Unexpected metadata appeared after normal close.");
            }
            Require(expectedRows.Count == 0, "Recovered metadata from backup was lost.");
        }
    }

    internal static async Task<JsonElement> ReadStores(OriginalUiWindow window)
    {
        const string script = """
            globalThis.syntheticRestoreReadback = null;
            (() => {
              const names = ['conflicts', 'entities', 'meta', 'outbox'];
              const dbName = 'haoduoyu-standalone-local-v1';
              const unavailable = () => { globalThis.syntheticRestoreReadback = {error: true}; };
              const request = indexedDB.open(dbName);
              request.onupgradeneeded = () => request.transaction.abort();
              request.onerror = unavailable;
              request.onsuccess = () => {
                const db = request.result;
                let tx;
                try { tx = db.transaction(names, 'readonly'); }
                catch { db.close(); unavailable(); return; }
                const stores = {};
                for (const name of names) {
                  const rows = tx.objectStore(name).getAll();
                  rows.onsuccess = () => { stores[name] = rows.result; };
                }
                tx.onabort = () => { db.close(); unavailable(); };
                tx.oncomplete = () => { db.close(); globalThis.syntheticRestoreReadback = {stores}; };
              };
            })()
            """;
        // Read-only browser probe. Let normal workbench startup create its database first.
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(12))
        {
            await window.Core.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(3));
            for (var attempt = 0; attempt < 20; attempt++)
            {
                await Task.Delay(30);
                var json = await window.Core.ExecuteScriptAsync("globalThis.syntheticRestoreReadback ?? null").WaitAsync(TimeSpan.FromSeconds(3));
                using var result = JsonDocument.Parse(json);
                if (result.RootElement.ValueKind != JsonValueKind.Object) continue;
                if (result.RootElement.TryGetProperty("stores", out var stores)) return stores.Clone();
                break;
            }
        }
        throw new TimeoutException("The synthetic workbench database could not be read in a read-only transaction.");
    }

    internal static async Task Close(Window window)
    {
        if (window is OriginalUiWindow host)
        {
            var ready = Stopwatch.StartNew();
            const string readyProbe = "Boolean(window.haoduoyuLocalLifecycle && document.querySelector('#todo-text') && !document.querySelector('.initial-loading'))";
            while (await host.Core.ExecuteScriptAsync(readyProbe).WaitAsync(TimeSpan.FromSeconds(3)) != "true")
            {
                if (ready.Elapsed > TimeSpan.FromSeconds(15))
                    throw new TimeoutException("Recovered page did not finish initial rendering before the close test.");
                await Task.Delay(50);
            }
        }
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Close();
        try { await closed.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (TimeoutException error) when (window is OriginalUiWindow failed)
        {
            throw new TimeoutException("Native graceful close did not finish: " + failed.CloseFailure, error);
        }
    }

    internal static async Task WaitUntil(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(35))
                throw new TimeoutException("The native recovery UI did not reach the expected visible state.");
            await Task.Delay(50);
        }
    }

    private static (byte[] Bytes, JsonElement Stores) MakeBackup()
    {
        // Explicit ASCII fixture fields are written in the logical format's ordinal canonical order.
        static object Todo(string id, string text, string? deleted) => new
        {
            id, key = Key("todo", id), kind = "todo", scope = Scope,
            value = new { completed = false, created_at = Stamp, date = Date, deleted_at = deleted, id, text, updated_at = Stamp, version = 1 }
        };
        var stores = new
        {
            conflicts = Array.Empty<object>(),
            entities = new[] { Todo(ActiveId, ActiveText, null), Todo(DeletedId, "Synthetic recovery tombstone", Stamp) },
            meta = new[] { new { key = Key("recovery-test"), value = "synthetic metadata sentinel" } },
            outbox = Array.Empty<object>(),
        };
        var payload = new { format = TodoRestoreFiles.Format, name = TodoRestoreFiles.DatabaseName, stores };
        var checksum = Hash(JsonSerializer.SerializeToUtf8Bytes(payload, Json));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { payload, sha256 = checksum }, Json);
        return (bytes, JsonSerializer.SerializeToElement(stores, Json));
    }

    private static string Key(params string[] parts) =>
        JsonSerializer.Serialize(new[] { Scope }.Concat(parts).ToArray(), Json);

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void WriteNewFile(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
