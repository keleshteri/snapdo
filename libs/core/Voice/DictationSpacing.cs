namespace SnapDo.Core.Voice;

/// <summary>
/// Voice typing in pieces: when you speak again into the same window soon after, the new words need a space
/// before them ("buy milk" then "and eggs" → "buy milk and eggs"). SnapDo can't see what's in the other app's
/// text box, so it goes by what it typed there itself.
/// </summary>
public sealed class DictationSpacing
{
    /// <summary>After this long, the cursor has probably moved: start fresh.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(2);

    /// <summary>Punctuation that sticks to the word before it (Latin, Arabic and Persian).</summary>
    private const string NoSpaceBefore = ".,!?;:)]}…%،؛؟";

    private nint _target;
    private DateTimeOffset _at;
    private string _last = string.Empty;

    /// <summary>The text to type into <paramref name="target"/> now, with a leading space when it continues the last piece.</summary>
    public string Prepare(nint target, string text, DateTimeOffset now)
    {
        if (text.Length == 0 || char.IsWhiteSpace(text[0]) || NoSpaceBefore.Contains(text[0]))
        {
            return text;
        }
        var continues = target == _target && _target != 0 && now - _at < Window && _last.Length > 0 && !char.IsWhiteSpace(_last[^1]);
        return continues ? " " + text : text;
    }

    /// <summary>Remembers what was just typed, and where.</summary>
    public void Typed(nint target, string text, DateTimeOffset now)
    {
        _target = target;
        _at = now;
        _last = text;
    }
}
