namespace SnapDo.Core.Voice;

/// <summary>
/// The last few things you said, newest first, so a dictation that went nowhere can be copied again.
/// Kept in memory only: never saved, gone when SnapDo closes.
/// </summary>
public sealed class RecentDictations(int capacity = 5)
{
    private readonly LinkedList<string> _items = new();

    public IReadOnlyList<string> Items => _items.ToList();

    public void Add(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        _items.Remove(text); // saying the same thing again moves it to the top
        _items.AddFirst(text);
        while (_items.Count > capacity)
        {
            _items.RemoveLast();
        }
    }

    public void Clear() => _items.Clear();

    /// <summary>A short one-line preview for a menu.</summary>
    public static string Preview(string text, int length = 50)
    {
        var line = string.Join(' ', text.Split((char[])['\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= length ? line : line[..(length - 1)].TrimEnd() + "…";
    }
}
