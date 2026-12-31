using System.Text;
using System.Text.RegularExpressions;

namespace SnapDo.Core.Voice;

/// <summary>One fix: what the recognizer writes, and what you want instead.</summary>
public sealed record VoiceReplacement(string From, string To);

/// <summary>
/// Your fixes for words speech recognition keeps getting wrong, such as names and terms ("snap do → SnapDo").
/// Whole words only, any case; kept in settings as one "from → to" per line.
/// </summary>
public sealed class VoiceReplacements
{
    public const string SettingKey = "voice.replacements";
    public const int MaxCount = 200;

    private static readonly string[] Arrows = ["→", "=>", "->"];
    private readonly List<(VoiceReplacement Fix, Regex Pattern)> _fixes;

    private VoiceReplacements(IEnumerable<VoiceReplacement> fixes)
    {
        // Longest first, so "snap do app" wins over "snap do".
        _fixes = fixes
            .OrderByDescending(f => f.From.Length)
            .Select(f => (f, new Regex(
                @"(?<![\p{L}\p{N}])" + string.Join(@"\s+", f.From.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape)) + @"(?![\p{L}\p{N}])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
            .ToList();
    }

    public static readonly VoiceReplacements None = new([]);

    public IReadOnlyList<VoiceReplacement> Items => _fixes.Select(f => f.Fix).OrderBy(f => f.From, StringComparer.CurrentCultureIgnoreCase).ToList();

    public int Count => _fixes.Count;

    /// <summary>Reads lines such as "snap do → SnapDo" (or => / ->). Blank lines and lines without an arrow are skipped.</summary>
    public static VoiceReplacements Parse(string? text)
    {
        var fixes = new Dictionary<string, VoiceReplacement>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var line in (text ?? string.Empty).Split('\n'))
        {
            var arrow = Arrows.Select(a => (a, at: line.IndexOf(a, StringComparison.Ordinal))).Where(x => x.at > 0).OrderBy(x => x.at).FirstOrDefault();
            if (arrow.a is null)
            {
                continue;
            }
            var from = Collapse(line[..arrow.at]);
            var to = line[(arrow.at + arrow.a.Length)..].Trim();
            if (from.Length > 0 && fixes.Count < MaxCount)
            {
                fixes[from] = new VoiceReplacement(from, to);
            }
        }
        return new VoiceReplacements(fixes.Values);
    }

    /// <summary>One "from → to" per line, as kept in settings and shown in the settings box.</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        foreach (var fix in Items)
        {
            text.Append(fix.From).Append(" → ").Append(fix.To).Append('\n');
        }
        return text.ToString().TrimEnd('\n');
    }

    public string Apply(string text)
    {
        foreach (var (fix, pattern) in _fixes)
        {
            text = pattern.Replace(text, fix.To.Replace("$", "$$"));
        }
        return Collapse(text);
    }

    public static VoiceReplacements Load(TaskStore store) => Parse(store.GetSetting(SettingKey));

    public void Save(TaskStore store) => store.SetSetting(SettingKey, Count == 0 ? null : ToString());

    /// <summary>Runs of spaces become one (a fix to "" can leave two), without touching new lines.</summary>
    private static string Collapse(string text) => Regex.Replace(text, " {2,}", " ").Trim(' ');
}
