using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haoduoyu.OriginalUi;

if (SyntheticTrial.Enabled)
    throw new InvalidOperationException("Build this console test against the standard host.");

var sandbox = Directory.CreateTempSubdirectory("HaoduoyuRecoveryFileTests-").FullName;
Console.WriteLine($"Synthetic fixtures: {sandbox}");
var recovery = Path.Combine(sandbox, "recovery");
const string Sentinel = "keep synthetic data";

var blockedDigest = new string('a', 64);
var blocked = RecoveryWorkspace.Begin(recovery, blockedDigest);
var blockedFolder = Path.GetDirectoryName(blocked.Profile)!;
var blockedIntent = Path.Combine(blockedFolder, "intent.json");
var intentBytes = File.ReadAllBytes(blockedIntent);
var completeDirectory = Directory.CreateDirectory(Path.Combine(blockedFolder, "complete.json")).FullName;
var sentinelPath = Path.Combine(completeDirectory, "sentinel");
File.WriteAllText(sentinelPath, Sentinel);
RejectWorkspace(() => RecoveryWorkspace.Begin(recovery, blockedDigest), "directory at completion-marker path");
Check(!Path.Exists(blocked.Profile) && File.ReadAllBytes(blockedIntent).SequenceEqual(intentBytes) &&
    File.ReadAllText(sentinelPath) == Sentinel, "completion collision leaves pending intent and directory unchanged");

var malformedDigest = new string('b', 64);
var malformedFolder = Directory.CreateDirectory(Path.Combine(recovery, malformedDigest[..RecoveryWorkspace.IdLength])).FullName;
var malformedTemp = Path.Combine(malformedFolder, "intent.json.tmp");
File.WriteAllText(malformedTemp, Sentinel);
RejectWorkspace(() => RecoveryWorkspace.Begin(recovery, malformedDigest), "short interrupted intent marker name");
Check(!Path.Exists(Path.Combine(malformedFolder, "intent.json")) && File.ReadAllText(malformedTemp) == Sentinel,
    "unrecognized marker remains unchanged");

var retryDigest = new string('c', 64);
var retryFolder = Directory.CreateDirectory(Path.Combine(recovery, retryDigest[..RecoveryWorkspace.IdLength])).FullName;
var interruptedIntent = Path.Combine(retryFolder, "intent.json." + Guid.NewGuid().ToString("N") + ".tmp");
File.WriteAllText(interruptedIntent, Sentinel);
var pending = RecoveryWorkspace.Begin(recovery, retryDigest);
var resumed = RecoveryWorkspace.Begin(recovery, retryDigest);
Check(!pending.Completed && !resumed.Completed && pending.Profile == resumed.Profile &&
    RecoveryWorkspace.CompletedIds(recovery).Length == 0, "interrupted intent resumes in the same unlisted workspace");
Directory.CreateDirectory(resumed.Profile);
resumed.MarkComplete();
var completePath = Path.Combine(retryFolder, "complete.json");
var completeBytes = File.ReadAllBytes(completePath);
var repeated = RecoveryWorkspace.Begin(recovery, retryDigest);
repeated.MarkComplete();
Check(repeated.Completed && RecoveryWorkspace.Open(recovery, repeated.Id).Profile == pending.Profile &&
    RecoveryWorkspace.CompletedIds(recovery).SequenceEqual([repeated.Id]) &&
    File.ReadAllBytes(completePath).SequenceEqual(completeBytes) &&
    File.ReadAllText(interruptedIntent) == Sentinel, "repeat preserves the completed marker and interrupted file");
var samePrefix = retryDigest[..RecoveryWorkspace.IdLength] + new string('d', 64 - RecoveryWorkspace.IdLength);
RejectWorkspace(() => RecoveryWorkspace.Begin(recovery, samePrefix), "different full digest with the same folder identifier");
Check(File.ReadAllBytes(completePath).SequenceEqual(completeBytes), "digest collision leaves the completed marker unchanged");

var syntheticDaily = Directory.CreateDirectory(Path.Combine(sandbox, "daily")).FullName;
var dailyFile = Path.Combine(syntheticDaily, "sentinel");
File.WriteAllText(dailyFile, Sentinel);
var nested = Directory.CreateDirectory(Path.Combine(resumed.Profile, "nested")).FullName;
var profileFile = Path.Combine(nested, "independent");
File.WriteAllText(profileFile, Sentinel);
RecoveryWorkspace.ValidateProfile(resumed.Profile);
var alias = Path.Combine(nested, "alias");
if (!CreateHardLink(alias, dailyFile, IntPtr.Zero))
    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the synthetic hardlink fixture.");
Expect<InvalidDataException>(() => RecoveryWorkspace.ValidateProfile(resumed.Profile), "hardlink inside existing recovery profile");
Check(File.ReadAllText(dailyFile) == Sentinel && File.ReadAllText(profileFile) == Sentinel,
    "hardlink rejection preserves source and independent profile files");

var json = BackupJson(TodoRestoreFiles.Format);
var sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
var backup = new TodoImportBackup(json, sha256);
var backupPath = Path.Combine(sandbox, "backup.json");
await TodoImportFiles.SaveNewBackupAsync(backupPath, backup);
await using (var opened = await TodoRestoreFiles.OpenAsync(backupPath, sha256))
    Check(opened.Json == json && opened.Sha256 == sha256, "saved backup reopens with the exact digest and bytes");
var collision = Path.Combine(sandbox, "collision.json");
File.WriteAllText(collision, Sentinel);
await ExpectAsync<IOException>(() => TodoImportFiles.SaveNewBackupAsync(collision, backup), "existing backup destination");
Check(File.ReadAllText(collision) == Sentinel && File.ReadAllText(backupPath) == json,
    "failed create-only save preserves the existing destination and original backup");

var truncated = Path.Combine(sandbox, "truncated.json");
File.WriteAllText(truncated, json[..^1]);
await ExpectAsync<JsonException>(async () =>
{
    await using var opened = await TodoRestoreFiles.OpenAsync(truncated);
}, "truncated backup");
var future = Path.Combine(sandbox, "future.json");
var futureJson = BackupJson("haoduoyu-desktop-logical-backup-v2");
File.WriteAllText(future, futureJson);
await ExpectAsync<InvalidDataException>(async () =>
{
    await using var opened = await TodoRestoreFiles.OpenAsync(future);
}, "future backup format with a valid payload checksum");
Check(File.ReadAllText(truncated) == json[..^1] && File.ReadAllText(future) == futureJson &&
    File.ReadAllText(backupPath) == json && File.ReadAllText(dailyFile) == Sentinel,
    "rejected backup inputs leave the synthetic files unchanged");

static string BackupJson(string format)
{
    // Use the same sorted property order as the JavaScript backup encoder.
    var payload = new
    {
        format,
        name = TodoRestoreFiles.DatabaseName,
        stores = new { conflicts = Array.Empty<object>(), entities = Array.Empty<object>(),
            meta = Array.Empty<object>(), outbox = Array.Empty<object>() },
    };
    var sha256 = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload)));
    return JsonSerializer.Serialize(new { payload, sha256 });
}

static void RejectWorkspace(Action action, string reason)
{
    try { action(); }
    catch (TodoImportException ex) when (ex.Code == "RESTORE_WORKSPACE_INVALID")
    {
        Console.WriteLine("PASS " + reason);
        return;
    }
    throw new InvalidOperationException("Expected invalid recovery workspace: " + reason);
}

static void Expect<TException>(Action action, string reason) where TException : Exception
{
    try { action(); }
    catch (TException)
    {
        Console.WriteLine("PASS " + reason);
        return;
    }
    throw new InvalidOperationException("Expected rejection: " + reason);
}

static async Task ExpectAsync<TException>(Func<Task> action, string reason) where TException : Exception
{
    try { await action(); }
    catch (TException)
    {
        Console.WriteLine("PASS " + reason);
        return;
    }
    throw new InvalidOperationException("Expected rejection: " + reason);
}

static void Check(bool condition, string reason)
{
    if (!condition) throw new InvalidOperationException("FAIL " + reason);
    Console.WriteLine("PASS " + reason);
}

[DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
[return: MarshalAs(UnmanagedType.Bool)]
static extern bool CreateHardLink(string newPath, string existingPath, IntPtr securityAttributes);
