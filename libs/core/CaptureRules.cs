namespace SnapDo.Core;

public enum CaptureOrigin { None, Selection, RecentClipboard }

/// <summary>The text SnapDo decided to use, and where it came from.</summary>
public sealed record CaptureChoice(string? Text, CaptureOrigin Origin, TimeSpan? ClipboardAge = null);

/// <summary>Decides between the selected text and something the user copied a moment ago.</summary>
public static class CaptureRules
{
    /// <summary>How recent a copy must be to be used when nothing is selected.</summary>
    public static readonly TimeSpan RecentClipboardWindow = TimeSpan.FromSeconds(30);

    /// <param name="selected">Text captured from the selection, if any.</param>
    /// <param name="clipboardText">What was on the clipboard before SnapDo touched it.</param>
    /// <param name="lastUserCopyAt">When the user last changed the clipboard (not SnapDo itself).</param>
    public static CaptureChoice Choose(string? selected, string? clipboardText, DateTimeOffset? lastUserCopyAt, DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(selected))
        {
            return new CaptureChoice(selected, CaptureOrigin.Selection);
        }

        if (!string.IsNullOrWhiteSpace(clipboardText) && lastUserCopyAt is { } copiedAt)
        {
            var age = now - copiedAt;
            if (age >= TimeSpan.Zero && age <= RecentClipboardWindow)
            {
                return new CaptureChoice(clipboardText, CaptureOrigin.RecentClipboard, age);
            }
        }

        return new CaptureChoice(null, CaptureOrigin.None);
    }

    /// <summary>"just now", "5 s ago".</summary>
    public static string DescribeAge(TimeSpan age) =>
        age < TimeSpan.FromSeconds(2) ? "just now" : $"{(int)age.TotalSeconds} s ago";
}
