using System.Net;
using System.Text;
using System.Text.Json;
using SnapDo.Core;
using SnapDo.Core.Sync;
using SnapDo.Core.Sync.Todoist;

namespace SnapDo.Tests;

/// <summary>Records requests and replies with queued responses.</summary>
internal sealed class RecordingHandler : HttpMessageHandler
{
    public List<(HttpMethod Method, string Url, string? Auth, string? Body)> Requests { get; } = new();
    public Queue<HttpResponseMessage> Responses { get; } = new();

    public void Reply(HttpStatusCode status, string? json = null) =>
        Responses.Enqueue(new HttpResponseMessage(status)
        {
            Content = json is null ? null : new StringContent(json, Encoding.UTF8, "application/json"),
        });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
        return Responses.Dequeue();
    }
}

public class TodoistClientTests
{
    private readonly RecordingHandler _handler = new();

    private TodoistClient Client(string? project = null) => new("tok123", project, _handler);

    [Fact]
    public async Task CreateTask_PostsContentDescriptionAndProject()
    {
        _handler.Reply(HttpStatusCode.OK, """{"id":"6XGgmFVcrG5RRjVr","content":"x","checked":false}""");
        var task = new TaskItem(1, "Review PR", DateTimeOffset.UtcNow, false, null,
            new TaskSource("Google Chrome", "chrome", null, "PR #1 - Google Chrome", "https://github.com/x/y/pull/1"));

        var id = await Client("proj9").CreateTaskAsync(task);

        Assert.Equal("6XGgmFVcrG5RRjVr", id);
        var req = Assert.Single(_handler.Requests);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("https://api.todoist.com/api/v1/tasks", req.Url);
        Assert.Equal("Bearer tok123", req.Auth);
        using var json = JsonDocument.Parse(req.Body!);
        Assert.Equal("Review PR", json.RootElement.GetProperty("content").GetString());
        Assert.Equal("proj9", json.RootElement.GetProperty("project_id").GetString());
        var description = json.RootElement.GetProperty("description").GetString()!;
        Assert.Contains("From GitHub · PR #1", description);
        Assert.Contains("https://github.com/x/y/pull/1", description);
    }

    [Fact]
    public async Task CreateTask_WithoutProject_OmitsProjectId()
    {
        _handler.Reply(HttpStatusCode.OK, """{"id":"1"}""");
        await Client().CreateTaskAsync(new TaskItem(1, "a", DateTimeOffset.UtcNow, false, null));
        Assert.DoesNotContain("project_id", _handler.Requests[0].Body);
    }

    [Theory]
    [InlineData(true, "close")]
    [InlineData(false, "reopen")]
    public async Task SetCompleted_PostsCloseOrReopen(bool completed, string action)
    {
        _handler.Reply(HttpStatusCode.NoContent);
        await Client().SetCompletedAsync("abc", completed);
        Assert.Equal($"https://api.todoist.com/api/v1/tasks/abc/{action}", _handler.Requests[0].Url);
        Assert.Equal(HttpMethod.Post, _handler.Requests[0].Method);
    }

    [Fact]
    public async Task UpdateTask_PostsContentAndDescription_NotProjectOrLabels()
    {
        _handler.Reply(HttpStatusCode.OK, """{"id":"abc","content":"x"}""");
        var task = new TaskItem(1, "New title\nmore detail", DateTimeOffset.UtcNow, false, null,
            new TaskSource("Slack", "slack", null, "#design - Acme - Slack", null));

        await new TodoistClient("tok123", "proj9", _handler, addSourceLabel: true).UpdateTaskAsync("abc", task);

        var req = Assert.Single(_handler.Requests);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("https://api.todoist.com/api/v1/tasks/abc", req.Url);
        using var json = JsonDocument.Parse(req.Body!);
        Assert.Equal("New title", json.RootElement.GetProperty("content").GetString());
        Assert.StartsWith("more detail", json.RootElement.GetProperty("description").GetString());
        Assert.False(json.RootElement.TryGetProperty("project_id", out _));
        Assert.False(json.RootElement.TryGetProperty("labels", out _));
    }

    [Fact]
    public async Task DeleteTask_SendsDelete_AndMapsNotFound()
    {
        _handler.Reply(HttpStatusCode.NoContent);
        await Client().DeleteTaskAsync("abc");
        Assert.Equal(HttpMethod.Delete, _handler.Requests[0].Method);
        Assert.Equal("https://api.todoist.com/api/v1/tasks/abc", _handler.Requests[0].Url);

        _handler.Reply(HttpStatusCode.NotFound, "{}");
        var ex = await Assert.ThrowsAsync<SyncException>(() => Client().DeleteTaskAsync("gone"));
        Assert.Equal(SyncFailure.NotFound, ex.Failure);
    }

    [Fact]
    public async Task GetOpenIds_FiltersByIds_AndFollowsPages()
    {
        _handler.Reply(HttpStatusCode.OK, """{"results":[{"id":"a"}],"next_cursor":"c2"}""");
        _handler.Reply(HttpStatusCode.OK, """{"results":[{"id":"c"}],"next_cursor":null}""");

        var open = await Client().GetOpenIdsAsync(["a", "b", "c"]);

        Assert.Equal(new HashSet<string> { "a", "c" }, open);
        Assert.Equal("https://api.todoist.com/api/v1/tasks?ids=a%2Cb%2Cc&limit=200", _handler.Requests[0].Url);
        Assert.EndsWith("&cursor=c2", _handler.Requests[1].Url);
    }

    [Fact]
    public async Task GetProjects_SkipsArchived_InboxFirst()
    {
        _handler.Reply(HttpStatusCode.OK, """
            {"results":[
              {"id":"2","name":"Work","inbox_project":false,"is_archived":false,"is_deleted":false},
              {"id":"3","name":"Old","inbox_project":false,"is_archived":true,"is_deleted":false},
              {"id":"1","name":"Inbox","inbox_project":true,"is_archived":false,"is_deleted":false}
            ],"next_cursor":null}
            """);

        var projects = await Client().GetProjectsAsync();

        Assert.Equal(["Inbox", "Work"], projects.Select(p => p.Name));
        Assert.True(projects[0].IsInbox);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, SyncFailure.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, SyncFailure.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound, SyncFailure.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests, SyncFailure.RateLimited)]
    [InlineData(HttpStatusCode.BadGateway, SyncFailure.Unavailable)]
    [InlineData(HttpStatusCode.BadRequest, SyncFailure.Rejected)]
    public async Task Errors_AreMapped(HttpStatusCode status, SyncFailure expected)
    {
        _handler.Reply(status, """{"error":"x"}""");
        var ex = await Assert.ThrowsAsync<SyncException>(() => Client().SetCompletedAsync("abc", true));
        Assert.Equal(expected, ex.Failure);
    }

    [Fact]
    public async Task GetUser_ReadsIdAndName()
    {
        _handler.Reply(HttpStatusCode.OK, """{"id":"1234567","full_name":"Test User","email":"x@example.com","token":"secret"}""");

        var user = await Client().GetUserAsync();

        Assert.Equal(new TodoistUser("1234567", "Test User"), user);
        Assert.Equal("https://api.todoist.com/api/v1/user", _handler.Requests[0].Url);
    }

    [Fact]
    public void BuildContent_FirstLineIsTitle_RestGoesToDescription()
    {
        var task = new TaskItem(1, "Fix login\r\nsteps: open app\r\nclick login", DateTimeOffset.UtcNow, false, null);

        var (content, description) = TodoistClient.BuildContent(task);

        Assert.Equal("Fix login", content);
        Assert.StartsWith("steps: open app\nclick login", description);
        Assert.EndsWith("Captured with SnapDo", description);
    }

    [Fact]
    public void BuildContent_CapsTitleLength()
    {
        var task = new TaskItem(1, new string('a', 800), DateTimeOffset.UtcNow, false, null);

        var (content, description) = TodoistClient.BuildContent(task);

        Assert.Equal(TodoistClient.MaxContentLength, content.Length);
        Assert.StartsWith(new string('a', 301), description);
    }
}
