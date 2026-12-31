using System.Text;
using System.Text.Json;

namespace SnapDo.Core.Voice;

/// <summary>
/// Builds the text of one recognition from tinyasr's JSON events: "commit" appends final words, "partial" replaces
/// the words not final yet, "replace" replaces all final words. A word with "join": true is written without a space
/// before it.
/// </summary>
public sealed class Transcript
{
    private readonly List<Word> _committed = [];
    private List<Word> _partial = [];

    private readonly record struct Word(string Text, bool Join);

    /// <summary>The final words so far.</summary>
    public string Committed => Join(_committed);

    /// <summary>Final words plus the ones still being recognized: what to show live.</summary>
    public string Live => Join(_committed.Concat(_partial));

    /// <summary>Applies an event array; returns true if the text changed.</summary>
    public bool Apply(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return false;
        }
        var before = Live;
        using var doc = JsonDocument.Parse(json);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            switch (e.GetProperty("type").GetString())
            {
                case "commit":
                    _committed.AddRange(Words(e, "words"));
                    _partial = [];
                    break;
                case "replace":
                    _committed.Clear();
                    _committed.AddRange(Words(e, "words"));
                    _partial = [];
                    break;
                case "partial":
                    _partial = [.. Words(e, "open"), .. Words(e, "tail")];
                    break;
            }
        }
        return Live != before;
    }

    /// <summary>Text pieces from a file transcription's {"text","start","end"} array (tinyasr_file_next).</summary>
    public void ApplyFilePieces(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return;
        }
        using var doc = JsonDocument.Parse(json);
        foreach (var piece in doc.RootElement.EnumerateArray())
        {
            if (piece.GetProperty("text").GetString() is { Length: > 0 } text)
            {
                _committed.Add(new Word(text, false));
            }
        }
    }

    private static IEnumerable<Word> Words(JsonElement e, string property)
    {
        if (!e.TryGetProperty(property, out var words) || words.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }
        foreach (var w in words.EnumerateArray())
        {
            var join = w.TryGetProperty("join", out var j) && j.ValueKind == JsonValueKind.True;
            yield return new Word(w.GetProperty("text").GetString() ?? string.Empty, join);
        }
    }

    private static string Join(IEnumerable<Word> words)
    {
        var text = new StringBuilder();
        foreach (var w in words)
        {
            if (text.Length > 0 && !w.Join && !w.Text.StartsWith('\n') && text[^1] != '\n')
            {
                text.Append(' ');
            }
            text.Append(w.Text);
        }
        return text.ToString().Trim();
    }
}
