using SnapDo.Core;

namespace SnapDo.Tests;

public class TaskTextTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \r\n\t ")]
    public void Normalize_EmptyInput_ReturnsEmpty(string? input) =>
        Assert.Equal(string.Empty, TaskText.Normalize(input));

    [Fact]
    public void Normalize_TrimsAndCollapsesBlankLines()
    {
        var input = "  Fix login bug   \r\n\r\n\r\n\r\nsee ticket 42  \n";
        var expected = $"Fix login bug{Environment.NewLine}{Environment.NewLine}see ticket 42";
        Assert.Equal(expected, TaskText.Normalize(input));
    }

    [Fact]
    public void Normalize_CapsLength()
    {
        var result = TaskText.Normalize(new string('a', TaskText.MaxLength + 500));
        Assert.Equal(TaskText.MaxLength + 1, result.Length);
        Assert.EndsWith("…", result);
    }
}

public class CaptureSafetyTests
{
    [Theory]
    [InlineData("WindowsTerminal")]
    [InlineData("windowsterminal.exe")]
    [InlineData("cmd")]
    [InlineData("pwsh")]
    public void Terminals_AreNotSafe(string name) => Assert.False(CaptureSafety.IsSafeToCopy(name));

    [Theory]
    [InlineData("slack")]
    [InlineData("chrome")]
    [InlineData("msedge")]
    [InlineData(null)]
    public void OtherApps_AreSafe(string? name) => Assert.True(CaptureSafety.IsSafeToCopy(name));
}
