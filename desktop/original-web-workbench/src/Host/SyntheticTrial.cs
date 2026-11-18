using System.IO;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

// Separate build target. There is no command-line or environment switch from the daily workbench.
internal static class SyntheticTrial
{
#if DESKTOP_SYNTHETIC_TRIAL
    internal static bool Enabled => true;
#else
    internal static bool Enabled => false;
#endif
#if DESKTOP_READ_ONLY_SYNC_CANDIDATE
    internal const string WorkspaceDirectoryName = "HaoduoyuWindowsPreview20261118R3.1";
    internal const string CaptionSuffix = " · Windows 只读同步候选 R3.1";
    private static readonly Guid PickerId = new("29e1dfd0-4e24-4737-9d6e-0beba5411170");
#elif DESKTOP_PUBLIC_CONNECTION_CANDIDATE
    internal const string WorkspaceDirectoryName = "HaoduoyuPublicConnectionCandidate";
    internal const string CaptionSuffix = " · 网站连接候选";
    private static readonly Guid PickerId = new("aa7c7eab-1bc7-422a-911a-c8ad7769ced7");
#elif DESKTOP_SETTINGS_CANDIDATE
    internal const string WorkspaceDirectoryName = "HaoduoyuSettingsCandidate";
    internal const string CaptionSuffix = " · 设置入口候选";
    private static readonly Guid PickerId = new("0286bcd5-76ac-4c61-8ad3-c8a48c1bd93e");
#elif DESKTOP_UPGRADE_CANDIDATE
    internal const string WorkspaceDirectoryName = "HaoduoyuCandidate";
    internal const string CaptionSuffix = " · 合成升级候选";
    private static readonly Guid PickerId = new("e91347d0-9b4a-4fe2-8e42-44d7929c526b");
#else
    internal const string WorkspaceDirectoryName = "HaoduoyuTrial";
    internal const string CaptionSuffix = " · 合成资料试用";
    private static readonly Guid PickerId = new("ac11c83d-e29d-45d3-99cb-22378abb8f02");
#endif
    private static string FilesDirectory => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "TrialFiles"));
    internal static string FileDialogDirectory => Enabled ? FilesDirectory : string.Empty;
    internal static Guid? FileDialogClientGuid => Enabled ? PickerId : null;
    internal const string FileScopeMessage = "合成资料试用仅允许在 TrialFiles 文件夹直接打开或保存 JSON。";

    internal static (string Profile, string Recovery) PrepareWorkspace(string localAppData)
    {
        if (!Path.IsPathFullyQualified(localAppData))
            throw new InvalidDataException("无法确定合成试用的本机资料位置。");
        var files = FilesDirectory;
        FileSystemTrust.RejectLinksInExistingPath(files);
        if (!Directory.Exists(files))
            throw new DirectoryNotFoundException("试用版缺少 TrialFiles 文件夹，请使用完整的试用目录。");

        var root = Path.Combine(localAppData, WorkspaceDirectoryName, "v1");
        var recovery = Path.Combine(root, "Recovery");
        FileSystemTrust.RejectLinksInExistingPath(recovery);
        return (FileSystemTrust.PrepareProfile(root), recovery);
    }

    internal static void RequireFile(string path)
    {
        if (!Enabled) return;
        if (!Path.IsPathFullyQualified(path) ||
            !StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), FilesDirectory))
            throw new SyntheticTrialFileException();
    }
}

internal sealed class SyntheticTrialFileException() : IOException(SyntheticTrial.FileScopeMessage);
