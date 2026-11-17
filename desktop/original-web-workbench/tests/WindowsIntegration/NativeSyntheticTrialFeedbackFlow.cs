using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class NativeSyntheticTrialFeedbackFlow
{
    private const string Seed = "synthetic-trial-feedback";
    private const string Restart = "synthetic-trial-feedback-restart";

    internal static bool IsPhase(string phase) => phase is Seed or Restart;

    internal static int Run(string phase, string root, string site)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                await ExerciseAsync(app, phase, root, site);
                Console.WriteLine("PASS " + phase + " native preview and cancellation leave the isolated workspace unchanged");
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
        Require(SyntheticTrial.Enabled, "The feedback acceptance requires a synthetic trial build.");
        var files = Path.Combine(AppContext.BaseDirectory, "TrialFiles");
        var importPath = Path.Combine(files, "Synthetic-Import-Todos.json");
        var restorePath = Path.Combine(files, "Synthetic-Restore-Backup.json");
        var backupPath = Path.Combine(files, Path.GetFileName(root) + "-feedback-before.json");
        var importBytes = await File.ReadAllBytesAsync(importPath);
        var restoreBytes = await File.ReadAllBytesAsync(restorePath);
        using var sample = JsonDocument.Parse(importBytes);
        var source = sample.RootElement;
        var sourceNamespace = source.GetProperty("namespace").GetString()!;
        var ownerId = source.GetProperty("owner_id").GetString()!;
        var rows = source.GetProperty("todos").GetArrayLength();
        Require(sourceNamespace.StartsWith("synthetic:", StringComparison.Ordinal) && rows == 2,
            "The feedback acceptance must use the two supplied synthetic import rows.");

        using var manifest = typeof(OriginalUiWindow).Assembly.GetManifestResourceStream("HostAssetManifest")
            ?? throw new InvalidDataException("The trial host must embed the frozen site manifest.");
        using var buffer = new MemoryStream();
        await manifest.CopyToAsync(buffer);
        var (profile, recovery) = SyntheticTrial.PrepareWorkspace(root);
        var trialRoot = Path.Combine(root, "HaoduoyuTrial", "v1");
        Require(profile == Path.Combine(trialRoot, "Haoduoyu", "OriginalWebWorkbench", "v1", "WebView2") &&
            recovery == Path.Combine(trialRoot, "Recovery"), "The workspaces must be contained within the synthetic test root.");
        var main = new OriginalUiWindow(AssetCatalog.Load(site, buffer.ToArray()), profile, recovery);
        app.MainWindow = main;
        Require(main.Title.EndsWith(" · 合成资料试用", StringComparison.Ordinal), "A daily host must not run this acceptance.");
        main.Show();
        await main.Ready.WaitAsync(TimeSpan.FromSeconds(30));

        var before = await NativeTodoRestoreFlow.ReadStores(main);
        Require(before.GetProperty("entities").GetArrayLength() == 0, "The trial test requires an empty synthetic workbench.");
        RequireNoRecovery(recovery);
        string backupHash;
        object? visible = null;
        if (phase == Seed)
        {
            Require(!File.Exists(backupPath), "Expected an unused pre-import backup name.");
            var originalFiles = FileNames(files);
            var import = await NativeTodoBackupFlow.OpenMenuDialog<TodoImportWindow>(main, "导入待办（先预览和备份）");
            var (_, _, importStatus) = NativeWebTodoExportFlow.Controls(import);
            string importPreview, importBackupCancelled, importDeclined;
            try
            {
                await OwnedRestoreDialogs.PickTodoExport(import, importPath);
                await NativeTodoRestoreFlow.WaitUntil(() => importStatus.Text.Contains("新增：2    完全重复：0    冲突：0", StringComparison.Ordinal));
                importPreview = importStatus.Text;
                Require(importPreview.Contains("未导入", StringComparison.Ordinal) && !import.CanConfirm,
                    "The read-only import preview must distinguish its proposed rows from a committed import.");
                NativeTodoRestoreFlow.RequireStoresMatch(before, await NativeTodoRestoreFlow.ReadStores(main), allowEmptyComposer: false);

                await OwnedRestoreDialogs.SaveTodoImportBackup(import, null);
                await NativeTodoRestoreFlow.WaitUntil(() => importStatus.Text.StartsWith("已取消保存导入前备份。", StringComparison.Ordinal));
                importBackupCancelled = importStatus.Text;
                Require(importBackupCancelled.Contains("未导入", StringComparison.Ordinal) && !import.CanConfirm &&
                    FileNames(files).SequenceEqual(originalFiles), "Cancelling pre-import Save must leave files and the commit gate unchanged.");
                NativeTodoRestoreFlow.RequireStoresMatch(before, await NativeTodoRestoreFlow.ReadStores(main), allowEmptyComposer: false);

                await OwnedRestoreDialogs.SaveTodoImportBackup(import, backupPath);
                await NativeTodoRestoreFlow.WaitUntil(() => import.CanConfirm &&
                    importStatus.Text.StartsWith("已校验备份：", StringComparison.Ordinal));
                backupHash = Hash(await File.ReadAllBytesAsync(backupPath));
                Require(importStatus.Text.Contains(backupHash, StringComparison.Ordinal) &&
                    importStatus.Text.Contains("未导入", StringComparison.Ordinal), "The verified backup must still say import has not been committed.");
                await NativeWebTodoExportFlow.VerifyBackup(backupPath, backupHash, before);
                await OwnedRestoreDialogs.SaveTodoImportBackup(import, null);
                await NativeTodoRestoreFlow.WaitUntil(() => importStatus.Text.StartsWith("已取消保存导入前备份。", StringComparison.Ordinal));
                Require(import.CanConfirm && importStatus.Text.Contains(backupHash, StringComparison.Ordinal) &&
                    Hash(await File.ReadAllBytesAsync(backupPath)) == backupHash,
                    "Cancelling a second Save must preserve the existing verified backup and commit gate.");
                await OwnedRestoreDialogs.ConfirmTodoImport(import,
                    $"将从 {sourceNamespace}（所属人 {ownerId}）导入 {rows} 条新待办，跳过 0 条完全重复记录。", yes: false);
                await NativeTodoRestoreFlow.WaitUntil(() => importStatus.Text.StartsWith("已取消导入。", StringComparison.Ordinal));
                importDeclined = importStatus.Text;
                Require(import.CanConfirm, "Declining import must retain the verified backup and preview.");
                WindowControls.CaptureFrame(new WindowInteropHelper(import).Handle, Path.Combine(root, Seed + "-import-declined.png"));
            }
            finally { await NativeTodoRestoreFlow.Close(import); }
            NativeTodoRestoreFlow.RequireStoresMatch(before, await NativeTodoRestoreFlow.ReadStores(main), allowEmptyComposer: false);

            var restore = await NativeTodoBackupFlow.OpenMenuDialog<TodoRestoreWindow>(main, "从本机备份恢复到独立工作区");
            string restorePreview, restoreDeclined;
            try
            {
                await OwnedRestoreDialogs.Pick(restore, "选择可信的本机逻辑备份", restorePath);
                await NativeTodoRestoreFlow.WaitUntil(() => restore.CanConfirm &&
                    restore.StatusText.StartsWith("已通过备份预览。", StringComparison.Ordinal));
                restorePreview = restore.StatusText;
                Require(restorePreview.Contains("尚未恢复", StringComparison.Ordinal), "A restore preview must distinguish preview from completed recovery.");
                RequireNoRecovery(recovery);
                await OwnedRestoreDialogs.Confirm(restore, NativeTodoRestoreFlow.ConfirmationTitle,
                    NativeTodoRestoreFlow.ConfirmationBody, yes: false);
                await NativeTodoRestoreFlow.WaitUntil(() => restore.StatusText.StartsWith("已取消恢复。", StringComparison.Ordinal));
                restoreDeclined = restore.StatusText;
                Require(restore.CanConfirm, "Declining restore must retain the preview.");
                RequireNoRecovery(recovery);
                WindowControls.CaptureFrame(new WindowInteropHelper(restore).Handle, Path.Combine(root, Seed + "-restore-declined.png"));
            }
            finally { restore.Close(); }

            var backup = await NativeTodoBackupFlow.OpenMenuDialog<TodoBackupWindow>(main, "备份本机数据");
            string standaloneCancelled;
            try
            {
                await OwnedRestoreDialogs.Save(backup, "另存本机逻辑备份", null);
                await NativeTodoRestoreFlow.WaitUntil(() => backup.StatusText.StartsWith("已取消保存本机备份。", StringComparison.Ordinal));
                standaloneCancelled = backup.StatusText;
            }
            finally { backup.Close(); }

            Require(FileNames(files).SequenceEqual(originalFiles.Append(Path.GetFileName(backupPath)).Order(StringComparer.Ordinal)),
                "The only new file should be the explicitly saved pre-import backup.");
            visible = new { importPreview, importBackupCancelled, importDeclined, restorePreview, restoreDeclined, standaloneCancelled };
        }
        else
        {
            using var prior = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, Seed + "-result.json")));
            var evidence = prior.RootElement;
            Require(evidence.GetProperty("passed").GetBoolean() && evidence.GetProperty("processId").GetInt32() != Environment.ProcessId &&
                evidence.GetProperty("importHash").GetString() == Hash(importBytes) &&
                evidence.GetProperty("restoreHash").GetString() == Hash(restoreBytes),
                "Restart requires the same synthetic samples and an independent process.");
            backupHash = evidence.GetProperty("backupHash").GetString()!;
            NativeTodoRestoreFlow.RequireStoresMatch(evidence.GetProperty("stores"), before, allowEmptyComposer: true);
            await NativeWebTodoExportFlow.VerifyBackup(backupPath, backupHash, expectedStores: null);
        }

        RequireNoRecovery(recovery);
        var stores = await NativeTodoRestoreFlow.ReadStores(main);
        NativeTodoRestoreFlow.RequireStoresMatch(before, stores, allowEmptyComposer: false);
        Require((await File.ReadAllBytesAsync(importPath)).SequenceEqual(importBytes) &&
            (await File.ReadAllBytesAsync(restorePath)).SequenceEqual(restoreBytes) &&
            Hash(await File.ReadAllBytesAsync(backupPath)) == backupHash, "An input or the verified backup changed.");
        await NativeTodoRestoreFlow.Close(main);
        using var output = new FileStream(Path.Combine(root, phase + "-result.json"), FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(output, new
        {
            passed = true, phase, processId = Environment.ProcessId, importedRecords = 0, recoveredWorkspaces = 0,
            independentProcessReopen = phase == Restart, visible, stores,
            importHash = Hash(importBytes), restoreHash = Hash(restoreBytes), backupHash,
        });
    }

    private static void RequireNoRecovery(string path) =>
        Require(!Directory.Exists(path) || !Directory.EnumerateFileSystemEntries(path).Any(),
            "Preview or decline created a recovery workspace.");

    private static string[] FileNames(string path) =>
        Directory.EnumerateFiles(path).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToArray();

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
