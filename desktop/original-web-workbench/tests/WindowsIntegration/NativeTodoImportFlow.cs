using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class NativeTodoImportFlow
{
    private const string Owner = "71000000-0000-4000-8000-000000000001";
    private const string SourceNamespace = "synthetic:native-daily-import";

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    // Called only from the test harness after it has checked the dedicated temp root.
    internal static int Run(string root, string site)
    {
        var resultPath = Path.Combine(root, "daily-import-result.json");
        var restart = File.Exists(resultPath);
        var phase = restart ? "daily-import-restart" : "daily-import";
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                using var manifest = typeof(OriginalUiWindow).Assembly.GetManifestResourceStream("HostAssetManifest")
                    ?? throw new InvalidDataException("The frozen site manifest was not embedded.");
                using var bytes = new MemoryStream();
                await manifest.CopyToAsync(bytes);
                var assets = AssetCatalog.Load(site, bytes.ToArray());
                var window = new OriginalUiWindow(assets, FileSystemTrust.PrepareProfile(root));
                app.MainWindow = window;
                window.Show();
                await window.Ready.WaitAsync(TimeSpan.FromSeconds(30));
                await Task.Delay(500);
                var dialog = window.OpenTodoImport() ?? throw new InvalidOperationException("The native daily import entry is unavailable.");
                dialog.Show();
                var source = Path.Combine(root, "synthetic-business-todos.json");
                if (!restart)
                {
                    var stamp = "2026-11-10T00:00:00.000Z";
                    var data = new
                    {
                        format = "haoduoyu-business-todos-v1", @namespace = SourceNamespace, owner_id = Owner,
                        exported_at = stamp, coverage = "todos-only-v1",
                        todos = new[] {
                            new { id = "72000000-0000-4000-8000-000000000001", date = "2026-11-10", text = "仅供测试的合成待办",
                                completed = 0, version = 1, created_at = stamp, updated_at = stamp, deleted_at = (string?)null },
                            new { id = "72000000-0000-4000-8000-000000000002", date = "2026-11-10", text = "合成删除标记",
                                completed = 1, version = 2, created_at = stamp, updated_at = stamp, deleted_at = (string?)stamp }
                        }
                    };
                    await File.WriteAllTextAsync(source, JsonSerializer.Serialize(data), new UTF8Encoding(false));
                }
                var sourceDigest = SHA256.HashData(await File.ReadAllBytesAsync(source));
                var preview = await dialog.PreviewFileAsync(source)
                    ?? throw new InvalidOperationException("The native file preview failed.");
                Require(preview.SourceOwnerId == Owner && preview.SourceNamespace == SourceNamespace &&
                    preview.NewCount == (restart ? 0 : 2) && preview.DuplicateCount == (restart ? 2 : 0) &&
                    preview.ConflictCount == 0, "Native preview counts did not match the actual isolated target.");
                Require(await window.Core.ExecuteScriptAsync("typeof globalThis.haoduoyuDesktopImport") == "\"undefined\"",
                    "The daily site's main world could access the native import controller.");
                Require(!dialog.CanConfirm && await dialog.ApplyConfirmedAsync() is null,
                    "Commit was available without a persisted backup.");
                string? receipt = null, backupHash = null;
                if (!restart)
                {
                    var alteredBackup = Path.Combine(root, "synthetic-altered-backup.json");
                    Require(await dialog.SaveBackupToAsync(alteredBackup) is not null && dialog.CanConfirm,
                        "The verified backup did not unlock confirmation.");
                    await File.AppendAllTextAsync(alteredBackup, " ");
                    Require(await dialog.ApplyConfirmedAsync() is null, "An altered backup authorized a write.");
                    var refreshed = await dialog.PreviewFileAsync(source);
                    Require(refreshed?.NewCount == 2, "A refused operation changed the target.");
                    var backup = Path.Combine(root, "synthetic-independent-backup.json");
                    backupHash = await dialog.SaveBackupToAsync(backup);
                    Require(backupHash is not null && dialog.CanConfirm, "The independent backup was not verified.");
                    Require(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(backup))) == backupHash,
                        "The persisted backup digest does not match.");
                    await Task.Delay(200);
                    WindowControls.CaptureFrame(new WindowInteropHelper(dialog).Handle, Path.Combine(root, "daily-import-frame.png"));
                    var committed = await dialog.ApplyConfirmedAsync() ?? throw new InvalidOperationException("The confirmed import failed.");
                    Require(committed.Inserted == 2 && committed.ReceiptId is not null, "The native confirmed import did not commit the batch.");
                    receipt = committed.ReceiptId;
                }
                Require(SHA256.HashData(await File.ReadAllBytesAsync(source)).SequenceEqual(sourceDigest),
                    "The native import changed the source file.");
                dialog.Close();
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.Closed += (_, _) => closed.TrySetResult();
                window.Close();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(15));
                await File.WriteAllTextAsync(Path.Combine(root, phase + "-result.json"), JsonSerializer.Serialize(new
                {
                    passed = true, phase, runtime = window.LastFailure is null ? "WebView2 ready" : "failed",
                    preview.NewCount, preview.DuplicateCount, preview.ConflictCount, receipt, backupHash,
                    sourceUnchanged = true, controllerHiddenFromPage = true, fileOnly = "synthetic",
                    userInteractive = Environment.UserInteractive,
                    sessionId = System.Diagnostics.Process.GetCurrentProcess().SessionId
                }));
                Console.WriteLine("PASS " + phase + " native daily import flow with synthetic files only");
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
}
