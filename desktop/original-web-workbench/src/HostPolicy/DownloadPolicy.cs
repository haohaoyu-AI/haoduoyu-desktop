namespace Haoduoyu.OriginalUi.Policy;

/// <summary>哪些下载可以存到电脑上，以及存的时候用什么名字。</summary>
public static class DownloadPolicy
{
    public const string SiteOrigin = "https://haoduoyu.xyz";
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>页面和文件都得是好多鱼网站自己的：同源地址，或者这个网页自己生成的 blob。</summary>
    public static bool Allowed(string? page, string? download) =>
        IsSite(page) && (IsSite(download) || download is not null &&
            download.StartsWith("blob:" + SiteOrigin + "/", StringComparison.Ordinal));

    private static bool IsSite(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.IdnHost == "haoduoyu.xyz" && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    public static string AudioName(string title, string? date, string extension)
    {
        var name = title.Replace('/', '_').Replace('\\', '_');
        if (date != null && DateOnly.TryParseExact(date, "yyyy-MM-dd", out _) &&
            !name[..Math.Min(name.Length, 100)].Contains(date, StringComparison.Ordinal))
        {
            // 留出日期的位置，避免长标题把日期挤掉。
            if (name.Length > 88) name = name[..(char.IsHighSurrogate(name[87]) ? 87 : 88)];
            name += " " + date;
        }
        return FileName(name + extension);
    }

    /// <summary>只留文件名，去掉 Windows 不收的字符、保留名字和看不见的控制字符，太长就截短，后缀保留。</summary>
    public static string FileName(string? suggested)
    {
        var name = (suggested ?? "").Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        var clean = new System.Text.StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            // Unicode 格式字符能把「文件gpj.exe」显示成「文件exe.jpg」，一并去掉。
            if (System.Text.Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or
                System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or
                System.Globalization.UnicodeCategory.ParagraphSeparator) continue;
            clean.Append(rune.Value < 128 && "<>:\"|?*".Contains((char)rune.Value) ? "_" : rune.ToString());
        }
        name = clean.ToString().Trim().TrimEnd('.', ' ');
        var dot = name.LastIndexOf('.');
        var extension = dot >= 0 && name.Length - dot <= 12 ? name[dot..] : "";
        var stem = name[..^extension.Length].TrimEnd('.', ' ');
        if (stem.Length > 100) stem = stem[..(char.IsHighSurrogate(stem[99]) ? 99 : 100)].TrimEnd('.', ' ');
        if (stem.Length == 0) stem = "好多鱼下载";
        if (Reserved.Contains(stem.Split('.')[0])) stem = "_" + stem;
        return stem + extension;
    }
}
