using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class NativeSyntheticUpgradeCandidateFlow
{
    private const string Apply = "synthetic-upgrade-candidate";
    private const string Restart = "synthetic-upgrade-candidate-restart";
    private const string OldSeed = "synthetic-upgrade-old-seed";
    private const string CandidateBackup = "synthetic-upgrade-candidate.json";
    private const string Caption = " · 合成升级候选";

    internal static bool IsPhase(string phase) => phase is Apply or Restart;

    internal static int Run(string phase, string root, string site)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                await ExerciseAsync(app, phase, root, site);
                Console.WriteLine("PASS " + phase + " isolated candidate upgrade, backup and recovery");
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
        Require(SyntheticTrial.Enabled, "The upgrade acceptance requires a synthetic build.");
        FileSystemTrust.RejectLinksInExistingPath(root);
        var candidateRoot = Path.Combine(root, "HaoduoyuCandidate", "v1");
        var expectedProfile = Path.Combine(candidateRoot, "Haoduoyu", "OriginalWebWorkbench", "v1", "WebView2");
        Require(Directory.Exists(expectedProfile), "Copy the closed synthetic old profile before starting the candidate.");
        var (profile, recoveryRoot) = SyntheticTrial.PrepareWorkspace(root);
        Require(profile == expectedProfile && recoveryRoot == Path.Combine(candidateRoot, "Recovery"),
            "The candidate must keep its profile and recovery under the dedicated synthetic root.");

        using var oldSeed = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, OldSeed + "-result.json")));
        var seed = oldSeed.RootElement;
        Require(seed.GetProperty("passed").GetBoolean() && seed.GetProperty("processId").GetInt32() != Environment.ProcessId &&
            !StringComparer.OrdinalIgnoreCase.Equals(seed.GetProperty("profile").GetString(), profile) &&
            !StringComparer.OrdinalIgnoreCase.Equals(seed.GetProperty("recoveryRoot").GetString(), recoveryRoot),
            "Use evidence from the closed old process and a distinct candidate profile.");
        var expected = seed.GetProperty("stores");
        var receiptId = seed.GetProperty("receiptId").GetString()!;
        var noteText = seed.GetProperty("noteText").GetString()!;
        var preBackupSha256 = seed.GetProperty("preBackupSha256").GetString()!;
        VerifyIdentity(expected, receiptId, noteText);

        using var manifest = typeof(OriginalUiWindow).Assembly.GetManifestResourceStream("HostAssetManifest")
            ?? throw new InvalidDataException("The candidate host must embed the frozen site manifest.");
        using var buffer = new MemoryStream();
        await manifest.CopyToAsync(buffer);
        var main = new OriginalUiWindow(AssetCatalog.Load(site, buffer.ToArray()), profile, recoveryRoot);
        Require(main.Title.EndsWith(Caption, StringComparison.Ordinal), "Expected the dedicated candidate window.");
        app.MainWindow = main;
        main.Show();
        await main.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        var opened = await NativeTodoRestoreFlow.ReadStores(main);
        NativeTodoRestoreFlow.RequireStoresMatch(expected, opened, allowEmptyComposer: true);
        VerifyIdentity(opened, receiptId, noteText);

        var backupPath = Path.Combine(SyntheticTrial.FileDialogDirectory, CandidateBackup);
        string backupHash;
        JsonElement backedUp;
        if (phase == Apply)
        {
            Require(!File.Exists(backupPath) && RecoveryWorkspace.CompletedIds(recoveryRoot).Length == 0,
                "The candidate backup and recovery must start in a fresh test scope.");
            backupHash = await SaveBackupAsync(main, backupPath);
            backedUp = await ReadBackupAsync(backupPath, backupHash);
            NativeTodoRestoreFlow.RequireStoresMatch(opened, backedUp, allowEmptyComposer: true);
            await RestoreBackupAsync(main, backupPath, backupHash, backedUp.GetProperty("entities").GetArrayLength());
        }
        else
        {
            using var previous = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, Apply + "-result.json")));
            var result = previous.RootElement;
            Require(result.GetProperty("passed").GetBoolean() && result.GetProperty("processId").GetInt32() != Environment.ProcessId &&
                result.GetProperty("profile").GetString() == profile && result.GetProperty("receiptId").GetString() == receiptId,
                "Restart must use the verified candidate profile in a different process.");
            NativeTodoRestoreFlow.RequireStoresMatch(result.GetProperty("stores"), opened, allowEmptyComposer: true);
            backupHash = result.GetProperty("candidateBackupSha256").GetString()!;
            backedUp = await ReadBackupAsync(backupPath, backupHash);
            Require(result.GetProperty("recoveryWorkspaceId").GetString() == backupHash[..20],
                "Restart must select the previously recovered candidate workspace.");
            await ReopenRecoveryAsync(main, backupHash[..20]);
        }

        var recoveryId = backupHash[..20];
        var recovered = NativeTodoRestoreFlow.VisibleRecovery(recoveryId);
        await recovered.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        Require(recovered.Title.EndsWith(Caption, StringComparison.Ordinal), "Expected a dedicated candidate recovery window.");
        await NativeTodoRestoreFlow.VerifyTarget(recovered, backedUp, recoveryId, allowEmptyComposer: true);
        VerifyIdentity(await NativeTodoRestoreFlow.ReadStores(recovered), receiptId, noteText);
        await NativeSyntheticUpgradeOldFlow.WaitForTodosAsync(recovered, backedUp);
        WindowControls.CaptureFrame(new WindowInteropHelper(recovered).Handle, Path.Combine(root, phase + "-recovery.png"));
        await NativeTodoRestoreFlow.Close(recovered);

        Require(RecoveryWorkspace.CompletedIds(recoveryRoot).SequenceEqual(new[] { recoveryId }),
            "Expected exactly one completed candidate recovery workspace.");
        var final = await NativeTodoRestoreFlow.ReadStores(main);
        NativeTodoRestoreFlow.RequireStoresMatch(opened, final, allowEmptyComposer: true);
        Require(Hash(await File.ReadAllBytesAsync(backupPath)) == backupHash, "Recovery changed the candidate backup.");
        await NativeSyntheticUpgradeOldFlow.WaitForTodosAsync(main, final);
        await NativeTodoRestoreFlow.Close(main);

        using var output = new FileStream(Path.Combine(root, phase + "-result.json"), FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(output, new
        {
            passed = true, phase, processId = Environment.ProcessId, profile, recoveryRoot,
            receiptId, noteText, preBackupSha256, candidateBackupSha256 = backupHash, recoveryWorkspaceId = recoveryId,
            stores = final, independentProcessReopen = phase == Restart,
        });
    }

    private static async Task<string> SaveBackupAsync(OriginalUiWindow main, string path)
    {
        var dialog = await NativeTodoBackupFlow.OpenMenuDialog<TodoBackupWindow>(main, "备份本机数据");
        try
        {
            await OwnedRestoreDialogs.Save(dialog, "另存本机逻辑备份", path);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.StatusText.StartsWith("已保存并校验本机逻辑备份。", StringComparison.Ordinal));
            var hash = Hash(await File.ReadAllBytesAsync(path));
            Require(dialog.StatusText.Contains(hash, StringComparison.Ordinal), "The visible candidate backup digest differs.");
            return hash;
        }
        finally { dialog.Close(); }
    }

    private static async Task RestoreBackupAsync(OriginalUiWindow main, string path, string hash, int records)
    {
        var dialog = await NativeTodoBackupFlow.OpenMenuDialog<TodoRestoreWindow>(main, "从本机备份恢复到独立工作区");
        try
        {
            await OwnedRestoreDialogs.Pick(dialog, "选择可信的本机逻辑备份", path);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.CanConfirm &&
                dialog.StatusText.StartsWith("已通过备份预览。", StringComparison.Ordinal));
            Require(dialog.StatusText.Contains(hash, StringComparison.Ordinal) &&
                dialog.StatusText.Contains($"业务记录：{records}    ", StringComparison.Ordinal),
                "The candidate restore preview differs from the selected backup digest or record count.");
            await OwnedRestoreDialogs.Confirm(dialog, NativeTodoRestoreFlow.ConfirmationTitle,
                NativeTodoRestoreFlow.ConfirmationBody, yes: true);
            await NativeTodoRestoreFlow.WaitUntil(() => dialog.LastFailure is not null ||
                dialog.StatusText.StartsWith("已恢复到独立工作区。", StringComparison.Ordinal));
            if (dialog.LastFailure is { } failure) throw failure;
            Require(dialog.StatusText.Contains(hash[..20], StringComparison.Ordinal), "The candidate restore did not identify its workspace.");
        }
        finally { dialog.Close(); }
    }

    private static async Task ReopenRecoveryAsync(OriginalUiWindow main, string id)
    {
        var picker = await NativeTodoBackupFlow.OpenMenuDialog<Window>(main, "打开已恢复的工作区");
        var controls = (DockPanel)picker.Content;
        var list = controls.Children.OfType<ListBox>().Single();
        Require(list.Items.Count == 1 && list.Items.Contains(id), "The candidate recovery is missing from the reopen menu.");
        list.SelectedItem = id;
        var button = controls.Children.OfType<Button>().Single();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        await NativeTodoRestoreFlow.WaitUntil(() => Application.Current.Windows.OfType<OriginalUiWindow>().Any(window =>
            window.IsVisible && window.IsEnabled && window.Title.Contains("恢复工作区 " + id, StringComparison.Ordinal)));
    }

    private static void VerifyIdentity(JsonElement stores, string receiptId, string noteText)
    {
        var rows = stores.GetProperty("entities").EnumerateArray().ToArray();
        Require(rows.Count(row => row.GetProperty("kind").GetString() == "todo") == 2 &&
            rows.Count(row => row.GetProperty("kind").GetString() == "note_entry" &&
                row.GetProperty("value").GetProperty("text").GetString() == noteText) == 1,
            "The copied workspace must contain both imported todos and the exact saved synthetic note.");
        Require(Guid.TryParseExact(receiptId, "D", out _) && stores.GetProperty("meta").EnumerateArray().Any(row =>
            row.TryGetProperty("state", out var state) && state.GetString() == "applied" &&
            row.TryGetProperty("payload", out var payload) && payload.TryGetProperty("receiptId", out var id) &&
            id.GetString() == receiptId), "The original applied import receipt did not survive.");
    }

    private static async Task<JsonElement> ReadBackupAsync(string path, string hash)
    {
        await using var file = await TodoRestoreFiles.OpenAsync(path, hash);
        using var document = JsonDocument.Parse(file.Json);
        return document.RootElement.GetProperty("payload").GetProperty("stores").Clone();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
