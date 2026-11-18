using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class NativeTodoBackupFlow
{
    private const string Scope = "local:v1:00000000-0000-4000-8000-000000000001";
    private const string Date = "2026-11-10";
    private const string Stamp = Date + "T00:00:00.000Z";
    private const string ActiveId = "74000000-0000-4000-8000-000000000001";
    private const string DeletedId = "74000000-0000-4000-8000-000000000002";
    private const string OperationId = "74000000-0000-4000-8000-000000000003";
    private const string SaveId = "74000000-0000-4000-8000-000000000004";
    private const string ActiveText = "Standalone backup source 合成待办 🐟";
    private const string SaveTitle = "另存本机逻辑备份";

    internal static int Run(string root, string site, Func<AssetCatalog, string, string, OriginalUiWindow> createMaintenanceWindow)
    {
        var seedReport = Path.Combine(root, "daily-backup-result.json");
        var restart = File.Exists(seedReport);
        var phase = restart ? "daily-backup-restart" : "daily-backup";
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
                var daily = createMaintenanceWindow(assets, FileSystemTrust.PrepareProfile(root), recover);
                app.MainWindow = daily;
                daily.Show();
                await daily.Ready.WaitAsync(TimeSpan.FromSeconds(30));
                var backup = Path.Combine(root, "synthetic-standalone-backup.json");

                string sha;
                JsonElement expected;
                if (!restart)
                {
                    await Seed(daily);
                    expected = await NativeTodoRestoreFlow.ReadStores(daily);
                    RequireFixtureCounts(expected);
                    Console.WriteLine("PASS synthetic records committed to all four actual IndexedDB stores");
                    sha = await SaveFromMenu(daily, root, backup, expected);
                    var saved = await ReadBackup(backup, sha);
                    NativeTodoRestoreFlow.RequireStoresMatch(expected, saved, allowEmptyComposer: false);
                    Console.WriteLine("PASS saved bytes contain the exact four-store snapshot and valid checksums");

                    var restore = await OpenMenuDialog<TodoRestoreWindow>(daily, "从本机备份恢复到独立工作区");
                    try
                    {
                        await NativeTodoRestoreFlow.Preview(restore, backup, sha, ActiveText);
                        Require(restore.StatusText.Contains("待发记录：1", StringComparison.Ordinal) &&
                            restore.StatusText.Contains("冲突：1", StringComparison.Ordinal),
                            "Restore preview did not include the saved outbox and conflict counts.");
                        await OwnedRestoreDialogs.Confirm(restore, NativeTodoRestoreFlow.ConfirmationTitle,
                            NativeTodoRestoreFlow.ConfirmationBody, yes: true);
                        await NativeTodoRestoreFlow.WaitUntil(() => restore.LastFailure is not null ||
                            restore.StatusText.StartsWith("已恢复到独立工作区。", StringComparison.Ordinal));
                        if (restore.LastFailure is { } error) throw error;
                    }
                    finally { restore.Close(); }

                    var recovered = NativeTodoRestoreFlow.VisibleRecovery(sha[..20]);
                    await NativeTodoRestoreFlow.VerifyTarget(recovered, expected, sha[..20]);
                    WindowControls.CaptureFrame(new WindowInteropHelper(recovered).Handle, Path.Combine(root, "daily-backup-target.png"));
                    await NativeTodoRestoreFlow.Close(recovered);
                    NativeTodoRestoreFlow.RequireStoresMatch(expected, await NativeTodoRestoreFlow.ReadStores(daily), allowEmptyComposer: false);
                }
                else
                {
                    using var prior = JsonDocument.Parse(File.ReadAllBytes(seedReport));
                    Require(prior.RootElement.GetProperty("passed").GetBoolean(), "The first native phase did not pass.");
                    sha = prior.RootElement.GetProperty("backupSha256").GetString()!;
                    expected = await ReadBackup(backup, sha);
                    RequireFixtureCounts(expected);
                    NativeTodoRestoreFlow.RequireStoresMatch(expected, await NativeTodoRestoreFlow.ReadStores(daily), allowEmptyComposer: true);
                    var recovered = await daily.OpenRecoveredWorkspaceAsync(sha[..20]);
                    await NativeTodoRestoreFlow.VerifyTarget(recovered, expected, sha[..20], allowEmptyComposer: true);
                    await NativeTodoRestoreFlow.Close(recovered);
                    Console.WriteLine("PASS separate process reopened both workbenches with every saved record unchanged");
                }

                Require(RecoveryWorkspace.CompletedIds(recover).SequenceEqual(new[] { sha[..20] }),
                    "Expected exactly one independently recovered workspace.");
                var currentSaved = await ReadBackup(backup, sha);
                NativeTodoRestoreFlow.RequireStoresMatch(expected, currentSaved, allowEmptyComposer: false);
                await NativeTodoRestoreFlow.Close(daily);
                WriteNew(Path.Combine(root, phase + "-result.json"), JsonSerializer.SerializeToUtf8Bytes(new
                {
                    passed = true, phase, workspaceId = sha[..20], backupSha256 = sha,
                    entities = expected.GetProperty("entities").GetArrayLength(),
                    outbox = expected.GetProperty("outbox").GetArrayLength(),
                    conflicts = expected.GetProperty("conflicts").GetArrayLength(),
                    meta = expected.GetProperty("meta").GetArrayLength(),
                    nativeMenus = !restart, saveCancelled = !restart, existingDestinationPreserved = !restart,
                    createdAndVerifiedBackup = !restart, restoredFromSavedBytes = !restart,
                    independentProcessReopen = restart, sourceRecordsPreserved = true, backupUnchanged = true,
                    interactive = Environment.UserInteractive, sessionId = Process.GetCurrentProcess().SessionId,
                }));
                Console.WriteLine("PASS " + phase + " native standalone backup and recovery");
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

    private static async Task<string> SaveFromMenu(OriginalUiWindow daily, string root, string backup, JsonElement expected)
    {
        var existing = Path.Combine(root, "synthetic-existing-backup-destination.json");
        var sentinel = "{\"syntheticExistingDestination\":true}"u8.ToArray();
        WriteNew(existing, sentinel);

        var dialog = await OpenMenuDialog<TodoBackupWindow>(daily, "备份本机数据");
        try
        {
            await OwnedRestoreDialogs.Save(dialog, SaveTitle, null);
            Require(!File.Exists(backup) && dialog.StatusText.StartsWith("已取消保存本机备份。", StringComparison.Ordinal),
                "Canceling the native save picker did not show cancellation or created a backup file.");
            NativeTodoRestoreFlow.RequireStoresMatch(expected, await NativeTodoRestoreFlow.ReadStores(daily), allowEmptyComposer: false);

            await OwnedRestoreDialogs.Save(dialog, SaveTitle, existing);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.StatusText.StartsWith("无法使用所选位置。", StringComparison.Ordinal));
            Require(File.ReadAllBytes(existing).SequenceEqual(sentinel), "Selecting an existing file changed its bytes.");
            NativeTodoRestoreFlow.RequireStoresMatch(expected, await NativeTodoRestoreFlow.ReadStores(daily), allowEmptyComposer: false);
            Console.WriteLine("PASS native save canceled and existing destination retained");

            await OwnedRestoreDialogs.Save(dialog, SaveTitle, backup);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.StatusText.StartsWith("已保存并校验本机逻辑备份。", StringComparison.Ordinal));
            var bytes = File.ReadAllBytes(backup);
            var sha = Hash(bytes);
            Require(dialog.StatusText.Contains(sha, StringComparison.Ordinal), "Saved file hash did not match visible backup status.");
            Require(File.ReadAllBytes(existing).SequenceEqual(sentinel), "Standalone save changed the existing-file sentinel.");
            NativeTodoRestoreFlow.RequireStoresMatch(expected, await NativeTodoRestoreFlow.ReadStores(daily), allowEmptyComposer: false);
            WindowControls.CaptureFrame(new WindowInteropHelper(dialog).Handle, Path.Combine(root, "daily-backup-preview.png"));
            return sha;
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("Standalone backup acceptance failed at visible status: " + dialog.StatusText, error);
        }
        finally { dialog.Close(); }
    }

    internal static async Task<T> OpenMenuDialog<T>(OriginalUiWindow daily, string label) where T : Window
    {
        // Keep this helper loadable against the pinned old HostPolicy assembly during rollback.
        // Only canonical hrefs produced by the frozen navigation are used by this UI harness.
        bool AtSettings() => Uri.TryCreate(daily.Core.Source, UriKind.Absolute, out var uri) &&
            uri.Query.TrimStart('?').Split('&').Contains("page=settings", StringComparer.Ordinal);
        var layout = daily.Content is DockPanel oldLayout ? oldLayout :
            ((Grid)daily.Content).Children.OfType<DockPanel>().Single();
        ItemsControl data;
        if (layout.Children.OfType<Menu>().SingleOrDefault() is { } legacyMenu)
        {
            // The same harness still exercises the pinned old binary during rollback.
            data = legacyMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "本机数据");
        }
        else
        {
            var tools = layout.Children.OfType<Border>().Single();
            var button = (Button)tools.Child;
            Require(button.Content as string == "导入、备份与恢复", "The compact data entry is missing.");
            if (!AtSettings())
            {
                Require(tools.Visibility == Visibility.Collapsed, "Native data tools leaked outside settings.");
                var clicked = await daily.Core.ExecuteScriptAsync("""
                    (() => { const link = document.querySelector('#site-nav a[href*="page=settings"]');
                      if (!link) return false; link.click(); return true; })()
                    """);
                Require(clicked == "true", "The existing settings navigation is missing.");
            }
            await NativeTodoRestoreFlow.WaitUntil(() => tools.Visibility == Visibility.Visible &&
                AtSettings());
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            Require(button.ContextMenu is { IsOpen: true }, "The settings data menu did not open.");
            var contextMenu = button.ContextMenu ?? throw new InvalidOperationException("The settings data menu is missing.");
            data = contextMenu;
            contextMenu.IsOpen = false;
        }
        var action = data.Items.OfType<MenuItem>().Single(item => item.Header as string == label);
        // Invoke the actual menu item's click handler. It presents an owned modal window.
        _ = daily.Dispatcher.InvokeAsync(() => action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, action)));
        T? dialog = null;
        await NativeTodoRestoreFlow.WaitUntil(() =>
        {
            dialog = Application.Current.Windows.OfType<T>().SingleOrDefault(window =>
                window.IsVisible && ReferenceEquals(window.Owner, daily));
            return dialog is not null;
        });
        return dialog!;
    }

    private static async Task<JsonElement> ReadBackup(string path, string sha)
    {
        await using var saved = await TodoRestoreFiles.OpenAsync(path, sha);
        using var document = JsonDocument.Parse(saved.Json);
        var envelope = document.RootElement;
        var payload = envelope.GetProperty("payload");
        Require(Hash(Encoding.UTF8.GetBytes(payload.GetRawText())) == envelope.GetProperty("sha256").GetString(),
            "The saved logical payload checksum is invalid.");
        return payload.GetProperty("stores").Clone();
    }

    private static void RequireFixtureCounts(JsonElement stores)
    {
        Require(stores.GetProperty("entities").GetArrayLength() == 2 &&
            stores.GetProperty("outbox").GetArrayLength() == 1 &&
            stores.GetProperty("conflicts").GetArrayLength() == 1 &&
            stores.GetProperty("meta").GetArrayLength() >= 1, "The synthetic four-store fixture is incomplete.");
    }

    private static async Task Seed(OriginalUiWindow daily)
    {
        var before = await NativeTodoRestoreFlow.ReadStores(daily);
        Require(new[] { "entities", "outbox", "conflicts" }.All(store => before.GetProperty(store).GetArrayLength() == 0),
            "The synthetic seed refused a nonempty workbench.");
        await daily.Core.ExecuteScriptAsync("""
            globalThis.syntheticNativeBackupSeed = null;
            ((rows) => {
              const request = indexedDB.open('haoduoyu-standalone-local-v1');
              const failure = () => { globalThis.syntheticNativeBackupSeed = false; };
              request.onupgradeneeded = () => request.transaction.abort();
              request.onerror = failure;
              request.onsuccess = () => {
                const db = request.result;
                const tx = db.transaction(Object.keys(rows), 'readwrite', {durability: 'strict'});
                for (const [store, records] of Object.entries(rows)) {
                  for (const record of records) tx.objectStore(store).add(record);
                }
                tx.onabort = () => { db.close(); failure(); };
                tx.oncomplete = () => { db.close(); globalThis.syntheticNativeBackupSeed = true; };
              };
            })(
            """ + JsonSerializer.Serialize(SeedRows()) + ")");
        var timer = Stopwatch.StartNew();
        while (true)
        {
            var result = await daily.Core.ExecuteScriptAsync("globalThis.syntheticNativeBackupSeed").WaitAsync(TimeSpan.FromSeconds(3));
            if (result == "true") return;
            if (result == "false" || timer.Elapsed > TimeSpan.FromSeconds(10))
                throw new InvalidOperationException("The synthetic source transaction did not commit.");
            await Task.Delay(40);
        }
    }

    private static object SeedRows()
    {
        static object Todo(string id, string text, string? deleted) => new
        {
            id, key = Key("todo", id), kind = "todo", scope = Scope,
            value = new { id, date = Date, text, completed = false, version = 1, created_at = Stamp, updated_at = Stamp, deleted_at = deleted }
        };
        const long time = 1794268800000;
        var operation = new
        {
            key = Key("operation:" + OperationId), id = OperationId, scope = Scope, entity_type = "todo",
            entity_id = "todo:" + ActiveId, source_id = ActiveId, protocol = 1, method = "PATCH",
            path = "/todos/" + ActiveId, body = new { completed = true, version = 1 },
            expected_version = 1, save_id = SaveId, created_at = time, attempts = 1, next_attempt_at = 0,
            status = "archived", @base = new { id = ActiveId, version = 1, completed = false },
            local = new { id = ActiveId, version = 2, completed = true }, claim_owner = (string?)null, error = "version", seq = 1
        };
        return new
        {
            entities = new[] { Todo(ActiveId, ActiveText, null), Todo(DeletedId, "Synthetic archived todo", Stamp) },
            outbox = new[] { operation },
            conflicts = new[] { new {
                key = Key("conflict:" + OperationId), scope = Scope, entity_id = "todo:" + ActiveId, operation,
                local = operation.local, remote = operation.@base, reason = "version",
                created_at = time, resolved_at = time + 1
            } },
            meta = new[] { new { key = Key("native-backup-test"), value = "synthetic metadata retained" } },
        };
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
