using System.Text.RegularExpressions;

namespace SnapDo.Core.Voice;

/// <summary>
/// Persian spelling clean-up for recognized speech: Persian ی and ک instead of the Arabic letters, and the
/// half-space (ZWNJ) where Persian writing joins a prefix or suffix to its word: «می‌خواهم», «کتاب‌ها», «بزرگ‌تر».
/// Only the common, safe cases: when unsure it leaves the text alone.
/// </summary>
public static partial class PersianText
{
    public const char HalfSpace = '‌';

    /// <summary>Words ending in ه that are whole words before «ای», not a noun taking it (که ای کاش).</summary>
    private static readonly HashSet<string> NotNouns = ["که", "چه", "به", "نه"];

    public static string Clean(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }
        text = text.Replace('ي', 'ی').Replace('ى', 'ی').Replace('ك', 'ک');
        text = MiPrefix().Replace(text, m => m.Groups[1].Value + m.Groups[2].Value + HalfSpace);
        text = Suffix().Replace(text, m => m.Groups[1].Value + HalfSpace + m.Groups[2].Value);
        text = HeYe().Replace(text, m => NotNouns.Contains(m.Groups[1].Value)
            ? m.Value
            : m.Groups[1].Value + HalfSpace + "ای");
        return text;
    }

    /// <summary>«می» / «نمی» as a separate word before a verb.</summary>
    [GeneratedRegex(@"(^|[\s(«""'])(ن?می) +(?=\p{L})")]
    private static partial Regex MiPrefix();

    /// <summary>Plural and comparative suffixes written as separate words.</summary>
    [GeneratedRegex(@"(\p{L}) +(هایشان|هایتان|هایمان|هایی|هایش|هایت|هایم|های|ها|ترین|تر)(?!\p{L})")]
    private static partial Regex Suffix();

    /// <summary>«خانه ای» → «خانه‌ای».</summary>
    [GeneratedRegex(@"(\p{L}*ه) +ای(?!\p{L})")]
    private static partial Regex HeYe();
}
