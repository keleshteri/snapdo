using System.Net;
using System.Text.Json;
using SnapDo.Core;
using SnapDo.Core.Sync.Todoist;

namespace SnapDo.Tests;

public class SourceTagTests
{
    private static TaskSource Src(string? app, string? process, string? title = null, string? url = null) =>
        new(app, process, process is null ? null : $@"C:\Apps\{process}.exe", title, url);

    private static TaskItem Task(long id, TaskSource? source) =>
        new(id, $"task {id}", DateTimeOffset.UtcNow, false, null, source);

    [Theory]
    [InlineData("Slack", "slack", "slack", "Slack")]
    [InlineData("ClickUp", "ClickUp.exe", "clickup", "ClickUp")]
    [InlineData("Microsoft Teams", "ms-teams", "teams", "Teams")]
    [InlineData("Outlook", "olk", "outlook", "Outlook")]
    [InlineData("Visual Studio Code", "Code", "vscode", "VS Code")]
    [InlineData("Paint.NET", "paintdotnet", "paintdotnet", "Paint.NET")]
    [InlineData(null, "My Tool_2", "my-tool-2", "My Tool_2")]
    public void DesktopApps(string? app, string process, string key, string display)
    {
        var tag = SourceTag.For(Src(app, process, "whatever"));
        Assert.Equal(key, tag.Key);
        Assert.Equal(display, tag.DisplayName);
    }

    [Theory]
    [InlineData("https://app.clickup.com/t/86abc", "clickup")]
    [InlineData("https://acme.slack.com/archives/C01", "slack")]
    [InlineData("https://app.slack.com/client/T1/C1", "slack")]
    [InlineData("https://github.com/keleshteri/snapdo/pull/5", "github")]
    [InlineData("https://acme.atlassian.net/browse/APP-1", "jira")]
    [InlineData("https://mail.google.com/mail/u/0/#inbox", "gmail")]
    [InlineData("https://notgithub.com/x", "browser")]
    [InlineData("https://example.com/", "browser")]
    public void WebApps_ByUrl(string url, string key) =>
        Assert.Equal(key, SourceTag.For(Src("Microsoft Edge", "msedge", "Page - Microsoft Edge", url)).Key);

    [Theory]
    [InlineData("Fix login bug | ClickUp - Google Chrome", "clickup")]
    [InlineData("ClickUp | Sprint 3 - Google Chrome", "clickup")]
    [InlineData("design (Channel) - Acme - Slack - Google Chrome", "slack")]
    [InlineData("Inbox (3) - me@example.com - Gmail - Google Chrome", "gmail")]
    [InlineData("How to use Slack effectively - Blog - Google Chrome", "browser")]
    [InlineData("Recipes - Google Chrome", "browser")]
    public void WebApps_ByTitle_WhenNoUrl(string title, string key) =>
        Assert.Equal(key, SourceTag.For(Src("Google Chrome", "chrome", title)).Key);

    [Fact]
    public void NoSource_IsManual()
    {
        Assert.Equal(SourceTag.ManualKey, SourceTag.For(null).Key);
        Assert.Equal(SourceTag.ManualKey, SourceTag.For(new TaskSource(null, null, null, null, null)).Key);
    }

    [Theory]
    [InlineData("  Hello, World!  ", "hello-world")]
    [InlineData("a__b--c", "a-b-c")]
    [InlineData("Ünïcode App", "ünïcode-app")]
    [InlineData("!!!", "")]
    public void ToKey_IsLabelSafe(string text, string expected) => Assert.Equal(expected, SourceTag.ToKey(text));

    [Fact]
    public void ToKey_IsCapped() =>
        Assert.True(SourceTag.ToKey(new string('x', 100)).Length <= SourceTag.MaxKeyLength);

    // ClickUp titles

    [Theory]
    [InlineData("ClickUp", "Fix login bug | ClickUp", "ClickUp · Fix login bug")]
    [InlineData("ClickUp", "ClickUp | Sprint 3", "ClickUp · Sprint 3")]
    [InlineData("ClickUp", "ClickUp", "ClickUp")]
    public void ClickUpDesktop_Labels(string app, string title, string expected) =>
        Assert.Equal(expected, Src(app, "ClickUp", title).Label);

    [Fact]
    public void ClickUpInBrowser_ReadsLikeTheApp() =>
        Assert.Equal("ClickUp · Fix login bug",
            Src("Microsoft Edge", "msedge", "Fix login bug | ClickUp and 3 more pages - Work - Microsoft\u200b Edge",
                "https://app.clickup.com/t/86abc").Label);

    [Fact]
    public void SlackInBrowser_ReadsLikeTheApp() =>
        Assert.Equal("Slack · #design (Acme)",
            Src("Google Chrome", "chrome", "design (Channel) - Acme - Slack - Google Chrome", "https://app.slack.com/client/T1/C1").Label);

    [Fact]
    public void OrdinaryPage_KeepsBrowserName() =>
        Assert.Equal("Google Chrome · Recipes", Src("Google Chrome", "chrome", "Recipes - Google Chrome", "https://example.com/").Label);

    // Filter

    [Fact]
    public void FilterOptions_AllFirst_BusiestNext_TypedLast()
    {
        var tasks = new[]
        {
            Task(1, null),
            Task(2, Src("Slack", "slack")),
            Task(3, Src("ClickUp", "ClickUp")),
            Task(4, Src("Slack", "slack")),
            Task(5, Src("Edge", "msedge", url: "https://app.clickup.com/t/1")),
            Task(6, Src("Edge", "msedge", url: "https://example.com/")),
            Task(7, Src("Slack", "slack")),
        };

        var options = SourceFilter.Options(tasks);

        Assert.Equal(["All sources (7)", "Slack (3)", "ClickUp (2)", "Browser (1)", "Typed in SnapDo (1)"],
            options.Select(o => o.Label));
        Assert.Null(options[0].Key);
        Assert.Equal([3L, 5L], SourceFilter.Apply(tasks, "clickup").Select(t => t.Id));
        Assert.Equal([1L], SourceFilter.Apply(tasks, SourceTag.ManualKey).Select(t => t.Id));
        Assert.Equal(7, SourceFilter.Apply(tasks, null).Count());
    }

    [Fact]
    public void FilterOptions_EmptyList() =>
        Assert.Equal("All sources (0)", Assert.Single(SourceFilter.Options([])).Label);

    // Todoist label

    [Fact]
    public async Task Todoist_AddsSourceLabel_WhenEnabled()
    {
        var handler = new RecordingHandler();
        handler.Reply(HttpStatusCode.OK, """{"id":"1"}""");
        using var client = new TodoistClient("tok", handler: handler, addSourceLabel: true);

        await client.CreateTaskAsync(Task(1, Src("Edge", "msedge", "Fix | ClickUp - Microsoft Edge", "https://app.clickup.com/t/1")));

        using var json = JsonDocument.Parse(handler.Requests[0].Body!);
        var labels = json.RootElement.GetProperty("labels").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(["clickup"], labels);
    }

    [Fact]
    public async Task Todoist_NoLabel_WhenDisabledOrTypedByHand()
    {
        var handler = new RecordingHandler();
        handler.Reply(HttpStatusCode.OK, """{"id":"1"}""");
        handler.Reply(HttpStatusCode.OK, """{"id":"2"}""");
        using var off = new TodoistClient("tok", handler: handler);
        using var on = new TodoistClient("tok", handler: handler, addSourceLabel: true);

        await off.CreateTaskAsync(Task(1, Src("Slack", "slack")));
        await on.CreateTaskAsync(Task(2, null));

        Assert.All(handler.Requests, r => Assert.DoesNotContain("labels", r.Body));
    }
}
