using SnapDo.Core;

namespace SnapDo.Tests;

public class SourceContextTests
{
    [Theory]
    [InlineData("chrome", SourceContext.BrowserKind.Chromium)]
    [InlineData("msedge.exe", SourceContext.BrowserKind.Chromium)]
    [InlineData("brave", SourceContext.BrowserKind.Chromium)]
    [InlineData("vivaldi", SourceContext.BrowserKind.Chromium)]
    [InlineData("firefox", SourceContext.BrowserKind.Firefox)]
    [InlineData("slack", SourceContext.BrowserKind.None)]
    [InlineData(null, SourceContext.BrowserKind.None)]
    public void GetBrowserKind(string? process, SourceContext.BrowserKind expected) =>
        Assert.Equal(expected, SourceContext.GetBrowserKind(process));

    [Theory]
    [InlineData("New Tab - Google Chrome (Incognito)", true)]
    [InlineData("Bing - [InPrivate] - Microsoft\u200b Edge", true)]
    [InlineData("Mozilla Firefox Private Browsing", true)]
    [InlineData("GitHub — Mozilla Firefox Private Browsing", true)]
    [InlineData("Search - Brave - Private", true)]
    [InlineData("Pull request #1 - Google Chrome", false)]
    [InlineData(null, false)]
    public void IsPrivateWindow(string? title, bool expected) =>
        Assert.Equal(expected, SourceContext.IsPrivateWindow(title));

    [Theory]
    [InlineData("https://github.com/keleshteri/snapdo/pull/1", "https://github.com/keleshteri/snapdo/pull/1")]
    [InlineData("github.com/keleshteri/snapdo", "https://github.com/keleshteri/snapdo")]
    [InlineData("  example.com  ", "https://example.com/")]
    [InlineData("localhost:5173/app", "https://localhost:5173/app")]
    [InlineData("http://intranet.local/page", "http://intranet.local/page")]
    [InlineData("how to make tea", null)]
    [InlineData("chrome://settings", null)]
    [InlineData("edge://newtab", null)]
    [InlineData("about:blank", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void NormalizeUrl(string? input, string? expected) =>
        Assert.Equal(expected, SourceContext.NormalizeUrl(input));

    [Theory]
    [InlineData("slack", "design (Channel) - Acme - Slack", "#design (Acme)")]
    [InlineData("slack", "Sara Kim (DM) - Acme - Slack", "Sara Kim (Acme)")]
    [InlineData("slack", "#design - Acme - Slack", "#design (Acme)")]
    [InlineData("slack", "Slack", "")]
    [InlineData("chrome", "Pull request #1 - Google Chrome", "Pull request #1")]
    [InlineData("msedge", "Docs and 3 more pages - Work - Microsoft\u200b Edge", "Docs")]
    [InlineData("msedge", "Docs - Microsoft Edge", "Docs")]
    [InlineData("firefox", "MDN Web Docs — Mozilla Firefox", "MDN Web Docs")]
    [InlineData("ms-teams", "Weekly sync | Microsoft Teams", "Weekly sync")]
    [InlineData("olk", "Re: Budget - jane@contoso.com - Outlook", "Re: Budget")]
    [InlineData("notepad", "todo.txt - Notepad", "todo.txt")]
    public void CleanTitle(string process, string title, string expected)
    {
        var appName = process == "notepad" ? "Notepad" : null;
        Assert.Equal(expected, SourceContext.CleanTitle(process, title, appName));
    }

    [Fact]
    public void Describe_CombinesAppAndContext()
    {
        var source = new TaskSource("Slack", "slack", null, "design (Channel) - Acme - Slack", null);
        Assert.Equal("Slack · #design (Acme)", source.Label);
    }

    [Fact]
    public void Describe_AppOnly_WhenTitleIsJustTheAppName()
    {
        var source = new TaskSource("Slack", "slack", null, "Slack", null);
        Assert.Equal("Slack", source.Label);
    }

    [Fact]
    public void Describe_IsCapped()
    {
        var source = new TaskSource("App", "app", null, new string('x', 300), null);
        Assert.Equal(SourceContext.MaxLabelLength, source.Label.Length);
        Assert.EndsWith("…", source.Label);
    }
}
