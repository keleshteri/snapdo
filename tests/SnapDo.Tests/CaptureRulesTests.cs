using SnapDo.Core;

namespace SnapDo.Tests;

public class CaptureRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Selection_Wins_EvenWithRecentCopy()
    {
        var choice = CaptureRules.Choose("selected", "copied", Now.AddSeconds(-2), Now);
        Assert.Equal(new CaptureChoice("selected", CaptureOrigin.Selection), choice);
    }

    [Fact]
    public void NoSelection_UsesRecentCopy()
    {
        var choice = CaptureRules.Choose(null, "copied", Now.AddSeconds(-5), Now);

        Assert.Equal("copied", choice.Text);
        Assert.Equal(CaptureOrigin.RecentClipboard, choice.Origin);
        Assert.Equal(TimeSpan.FromSeconds(5), choice.ClipboardAge);
    }

    [Theory]
    [InlineData(31)]     // too old
    [InlineData(-1)]     // clock weirdness: copy "in the future"
    public void NoSelection_IgnoresCopyOutsideWindow(int secondsAgo)
    {
        var choice = CaptureRules.Choose("  ", "copied", Now.AddSeconds(-secondsAgo), Now);
        Assert.Equal(CaptureOrigin.None, choice.Origin);
        Assert.Null(choice.Text);
    }

    [Fact]
    public void NoSelection_UnknownCopyTime_IsIgnored()
    {
        // Clipboard content that was there before SnapDo started: we don't know when it was copied.
        Assert.Equal(CaptureOrigin.None, CaptureRules.Choose(null, "old", null, Now).Origin);
    }

    [Fact]
    public void NoSelection_EmptyClipboard_IsNone() =>
        Assert.Equal(CaptureOrigin.None, CaptureRules.Choose(null, " \n", Now, Now).Origin);

    [Theory]
    [InlineData(0.5, "just now")]
    [InlineData(5.7, "5 s ago")]
    public void DescribeAge(double seconds, string expected) =>
        Assert.Equal(expected, CaptureRules.DescribeAge(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData("Reply to Sara\nabout the budget", "Reply to Sara")]
    [InlineData("  short  ", "short")]
    [InlineData(null, "")]
    public void Preview_FirstLine(string? input, string expected) =>
        Assert.Equal(expected, TaskText.Preview(input));

    [Fact]
    public void Preview_IsCapped()
    {
        var preview = TaskText.Preview(new string('x', 100), 20);
        Assert.Equal(20, preview.Length);
        Assert.EndsWith("…", preview);
    }
}
