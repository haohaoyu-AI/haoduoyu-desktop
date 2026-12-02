using System.Text;
using System.Text.RegularExpressions;

namespace Haoduoyu.NativeSticky;

/// <summary>
/// "#标签" in the widget's note box. Only labels that already exist are recognised; a recognised tag is
/// saved as a label and removed from the text. Anything else (an unknown "#词") stays in the text as typed.
/// New labels are created in the main window, never here.
/// </summary>
public static class NoteTags
{
    public const int MaxSuggestions = 8;

    private static bool IsHash(char value) => value is '#' or '＃';

    /// <summary>The tag being typed at the caret: the nearest "#" before it with no space in between.</summary>
    public static (int Start, string Query)? ActiveQuery(string text, int caret)
    {
        if (caret < 1 || caret > text.Length) return null;
        for (var index = caret - 1; index >= 0; index--)
        {
            var value = text[index];
            if (char.IsWhiteSpace(value)) return null;
            if (IsHash(value)) return (index, text[(index + 1)..caret]);
        }
        return null;
    }

    /// <summary>Existing labels matching the query: prefix matches first, then shorter names.</summary>
    public static IReadOnlyList<string> Suggest(string query, IEnumerable<string> labels) =>
        labels.Where(label => label.Length > 0 && label.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(label => label.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(label => label.Length).ThenBy(label => label, StringComparer.Ordinal)
            .Take(MaxSuggestions).ToArray();

    /// <summary>Puts "#label " in place of the query being typed; returns the new text and caret.</summary>
    public static (string Text, int Caret) Accept(string text, int start, int caret, string label)
    {
        var tail = text[caret..];
        var spacer = tail.Length > 0 && char.IsWhiteSpace(tail[0]) ? "" : " ";
        var inserted = "#" + label + spacer;
        return (text[..start] + inserted + tail, start + inserted.Length);
    }

    /// <summary>Removes recognised "#label" tokens and returns the remaining text and the labels, in order.</summary>
    public static (string Text, string[] Labels) Extract(string text, IEnumerable<string> known)
    {
        // Longest first, so "#想法池" is not read as "#想法" followed by "池".
        var ordered = known.Where(label => label.Length > 0).Distinct(StringComparer.Ordinal)
            .OrderByDescending(label => label.Length).ToArray();
        var labels = new List<string>();
        var output = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            if (IsHash(text[index]))
            {
                var at = index + 1;
                var match = ordered.FirstOrDefault(label => at + label.Length <= text.Length &&
                    string.CompareOrdinal(text, at, label, 0, label.Length) == 0 && Ends(text, at + label.Length));
                if (match is not null)
                {
                    if (!labels.Contains(match, StringComparer.Ordinal)) labels.Add(match);
                    index += match.Length;
                    continue;
                }
            }
            output.Append(text[index]);
        }
        if (labels.Count == 0) return (text.Trim(), []);
        return (Regex.Replace(output.ToString(), "[ 　\t]{2,}", " ").Trim(), labels.ToArray());
    }

    private static bool Ends(string text, int index) =>
        index >= text.Length || char.IsWhiteSpace(text[index]) || IsHash(text[index]) ||
        char.IsPunctuation(text[index]) && text[index] is not ('_' or '-');
}
