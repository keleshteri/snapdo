using System.Text.RegularExpressions;

namespace SnapDo.Core;

/// <summary>Cleans up captured text before it becomes a task.</summary>
public static partial class TaskText
{
    public const int MaxLength = 4000;

    /// <summary>
    /// Normalizes line endings, trims each line's trailing spaces, collapses runs of
    /// blank lines to one, trims the whole text and caps its length.
    /// Returns an empty string for null / whitespace input.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var s = text.Replace("\r\n", "\n").Replace('\r', '\n');
        s = TrailingSpaces().Replace(s, "\n");
        s = BlankLineRuns().Replace(s, "\n\n");
        s = s.Trim();

        if (s.Length > MaxLength)
        {
            s = s[..MaxLength].TrimEnd() + "…";
        }
        return s.Replace("\n", Environment.NewLine);
    }

    /// <summary>First line of the text, cut to <paramref name="maxLength"/> characters, for notifications.</summary>
    public static string Preview(string? text, int maxLength = 60)
    {
        var s = Normalize(text);
        var newline = s.IndexOfAny(['\r', '\n']);
        var first = newline < 0 ? s : s[..newline];
        return first.Length <= maxLength ? first : first[..(maxLength - 1)].TrimEnd() + "…";
    }

    [GeneratedRegex(@"[ \t]+\n")]
    private static partial Regex TrailingSpaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLineRuns();
}
