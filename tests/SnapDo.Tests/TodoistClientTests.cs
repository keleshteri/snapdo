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

    private TodoistClient Client(string? project = null, bool labels = false) => new("tok123", project, _handler, addSourceLabel: labels);

    /// <summary>The single command in a recorded Sync request.</summary>
    private static JsonElement Command(string body)
    {
        var form = body.Split('&').Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));
        using var doc = JsonDocument.Parse(form["commands"]);
        return Assert.Single(doc.RootElement.EnumerateArray()).Clone();
    }

    private static Dictionary<string, string> Form(string body) =>
        body.Split('&').Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));

    private void ReplyOk(string uuid, string extra = "") =>
        _handler.Reply(HttpStatusCode.OK, $$"""{"sync_status":{"{{uuid}}":"ok"}{{extra}},"sync_token":"t"}""");

    [Fact]
    public async Task CreateTask_SendsItemAdd_WithKeyAsUuidAndTempId_NoLabelParsing()
    {
        ReplyOk("key-1", ""","temp_id_mapping":{"key-1":"6XGg"}""");
        var task = new TaskItem(1, "Ask @john about the PR", DateTimeOffset.UtcNow, false, null,
            new TaskSource("Google Chrome", "chrome", null, "PR #1 - Google Chrome", "https://github.com/x/y/pull/1"));

        var id = await Client("proj9", labels: true).CreateTaskAsync(task, "key-1");

        Assert.Equal("6XGg", id);
        var req = Assert.Single(_handler.Requests);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("https://api.todoist.com/api/v1/sync", req.Url);
        Assert.Equal("Bearer tok123", req.Auth);
        var cmd = Command(req.Body!);
        Assert.Equal("item_add", cmd.GetProperty("type").GetString());
        Assert.Equal("key-1", cmd.GetProperty("uuid").GetString());
        Assert.Equal("key-1", cmd.GetProperty("temp_id").GetString());
        var args = cmd.GetProperty("args");
        Assert.Equal("Ask @john about the PR", args.GetProperty("content").GetString());
        Assert.False(args.GetProperty("auto_parse_labels").GetBoolean());
        Assert.Equal("proj9", args.GetProperty("project_id").GetString());
        Assert.Equal(["github"], args.GetProperty("labels").EnumerateArray().Select(l => l.GetString()));
        var description = args.GetProperty("description").GetString()!;
        Assert.Contains("From GitHub · PR #1", description);
        Assert.Contains("https://github.com/x/y/pull/1", description);
    }

    [Fact]
    public async Task CreateTask_WithoutProject_OmitsProjectId()
    {
        ReplyOk("k", ""","temp_id_mapping":{"k":"1"}""");
        await Client().CreateTaskAsync(new TaskItem(1, "a", DateTimeOffset.UtcNow, false, null), "k");
        Assert.False(Command(_handler.Requests[0].Body!).GetProperty("args").TryGetProperty("project_id", out _));
    }

    [Fact]
    public async Task CreateTask_OkWithoutId_IsRejectedForNow()
    {
        ReplyOk("k");
        var ex = await Assert.ThrowsAsync<SyncException>(() =>
            Client().CreateTaskAsync(new TaskItem(1, "a", DateTimeOffset.UtcNow, false, null), "k"));
        Assert.Equal(SyncFailure.Rejected, ex.Failure);
    }

    private async Task<JsonElement> RunAndCapture(Func<TodoistClient, Task> action, string status = "\"ok\"")
    {
        // The uuid is random, so reply after seeing the request.
        var handler = new EchoHandler(status);
        using var client = new TodoistClient("tok123", "proj9", handler);
        await action(client);
        return Command(handler.Body!);
    }

    [Theory]
    [InlineData(true, "item_close")]
    [InlineData(false, "item_uncomplete")]
    public async Task SetCompleted_SendsCloseOrUncomplete(bool completed, string type)
    {
        var cmd = await RunAndCapture(c => c.SetCompletedAsync("abc", completed));
        Assert.Equal(type, cmd.GetProperty("type").GetString());
        Assert.Equal("abc", cmd.GetProperty("args").GetProperty("id").GetString());
    }

    [Fact]
    public async Task UpdateTask_SendsContentAndDescription_NotProjectOrLabels()
    {
        var task = new TaskItem(1, "New title\nmore detail", DateTimeOffset.UtcNow, false, null,
            new TaskSource("Slack", "slack", null, "#design - Acme - Slack", null));

        var cmd = await RunAndCapture(c => c.UpdateTaskAsync("abc", task));

        Assert.Equal("item_update", cmd.GetProperty("type").GetString());
        var args = cmd.GetProperty("args");
        Assert.Equal("abc", args.GetProperty("id").GetString());
        Assert.Equal("New title", args.GetProperty("content").GetString());
        Assert.StartsWith("more detail", args.GetProperty("description").GetString());
        Assert.False(args.TryGetProperty("project_id", out _));
        Assert.False(args.TryGetProperty("labels", out _));
    }

    [Fact]
    public async Task MoveTask_SendsItemMove_ToTheSyncProject()
    {
        var cmd = await RunAndCapture(c => c.MoveToSyncProjectAsync("abc"));
        Assert.Equal("item_move", cmd.GetProperty("type").GetString());
        Assert.Equal("proj9", cmd.GetProperty("args").GetProperty("project_id").GetString());
    }

    [Fact]
    public async Task DeleteTask_SendsItemDelete()
    {
        var cmd = await RunAndCapture(c => c.DeleteTaskAsync("abc"));
        Assert.Equal("item_delete", cmd.GetProperty("type").GetString());
    }

    [Theory]
    [InlineData(404, SyncFailure.NotFound)]
    [InlineData(403, SyncFailure.Unauthorized)]
    [InlineData(429, SyncFailure.RateLimited)]
    [InlineData(500, SyncFailure.Unavailable)]
    [InlineData(400, SyncFailure.Rejected)]
    public async Task CommandErrors_AreMapped(int http, SyncFailure expected)
    {
        var status = $$$"""{"error_code":22,"error":"Item not there","http_code":{{{http}}},"error_extra":{"retry_after":42}}""";
        var ex = await Assert.ThrowsAsync<SyncException>(() => RunAndCapture(c => c.DeleteTaskAsync("abc"), status));
        Assert.Equal(expected, ex.Failure);
        if (expected == SyncFailure.RateLimited)
        {
            Assert.Equal(TimeSpan.FromSeconds(42), ex.RetryAfter);
        }
    }

    [Fact]
    public async Task GetChanges_FirstTimeAsksForEverything_ThenUsesTheToken()
    {
        _handler.Reply(HttpStatusCode.OK, """
            {"sync_token":"T1","full_sync":true,"items":[
              {"id":"a","project_id":"proj9","content":"Open","description":"d","checked":false,"is_deleted":false,"added_at":"2026-12-20T10:00:00Z"},
              {"id":"b","project_id":"other","content":"Elsewhere","checked":false,"is_deleted":false}
            ]}
            """);
        _handler.Reply(HttpStatusCode.OK, """
            {"sync_token":"T2","full_sync":false,"items":[
              {"id":"a","project_id":"proj9","content":"Open","checked":true,"is_deleted":false},
              {"id":"c","project_id":"proj9","content":"x","checked":false,"is_deleted":true}
            ]}
            """);
        using var client = Client("proj9");

        var first = await client.GetChangesAsync(null);
        var second = await client.GetChangesAsync(first.Cursor);

        Assert.Equal("*", Form(_handler.Requests[0].Body!)["sync_token"]);
        Assert.Equal("""["items"]""", Form(_handler.Requests[0].Body!)["resource_types"]);
        Assert.True(first.Full);
        Assert.Equal("T1", first.Cursor);
        Assert.Equal(new RemoteTask("a", "Open", "d", false, false, DateTimeOffset.Parse("2026-12-20T10:00:00Z"), true), first.Tasks[0]);
        Assert.False(first.Tasks[1].InSyncProject);

        Assert.Equal("T1", Form(_handler.Requests[1].Body!)["sync_token"]);
        Assert.False(second.Full);
        Assert.True(second.Tasks[0].Done);
        Assert.True(second.Tasks[1].Deleted);
    }

    [Fact]
    public async Task GetChanges_InboxProject_IsLookedUpOnce()
    {
        _handler.Reply(HttpStatusCode.OK, """{"sync_token":"T1","full_sync":true,"items":[{"id":"a","project_id":"inbox1","content":"x"}]}""");
        _handler.Reply(HttpStatusCode.OK, """{"results":[{"id":"inbox1","name":"Inbox","inbox_project":true,"is_archived":false,"is_deleted":false}]}""");
        _handler.Reply(HttpStatusCode.OK, """{"sync_token":"T2","full_sync":false,"items":[{"id":"a","project_id":"inbox1","content":"x"}]}""");
        using var client = Client();

        Assert.True((await client.GetChangesAsync(null)).Tasks[0].InSyncProject);
        Assert.True((await client.GetChangesAsync("T1")).Tasks[0].InSyncProject);
        Assert.Equal(3, _handler.Requests.Count);
    }

    [Fact]
    public async Task GetTask_NotFound_IsNull()
    {
        _handler.Reply(HttpStatusCode.NotFound, "{}");
        Assert.Null(await Client().GetTaskAsync("gone"));

        _handler.Reply(HttpStatusCode.OK, """{"id":"x","content":"t","checked":false,"is_deleted":true}""");
        Assert.True((await Client().GetTaskAsync("x"))!.Deleted);
    }

    [Fact]
    public async Task RateLimit_ReadsRetryAfterHeader()
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") };
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
        _handler.Responses.Enqueue(response);

        var ex = await Assert.ThrowsAsync<SyncException>(() => Client().GetChangesAsync(null));

        Assert.Equal(SyncFailure.RateLimited, ex.Failure);
        Assert.Equal(TimeSpan.FromSeconds(90), ex.RetryAfter);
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
    [InlineData(HttpStatusCode.BadGateway, SyncFailure.Unavailable)]
    [InlineData(HttpStatusCode.BadRequest, SyncFailure.Rejected)]
    public async Task HttpErrors_AreMapped(HttpStatusCode status, SyncFailure expected)
    {
        _handler.Reply(status, """{"error":"x"}""");
        var ex = await Assert.ThrowsAsync<SyncException>(() => Client().GetChangesAsync(null));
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

    // ---- Text mapping -----------------------------------------------------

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

    private static readonly TaskSource Slack = new("Slack", "slack", null, "#design - Acme - Slack", null);

    private static RemoteTask Remote(string title, string? notes) => new("r", title, notes, false, false, null, true);

    [Fact]
    public void MergeRemoteText_Unchanged_IsNull()
    {
        var local = new TaskItem(1, "Title\nbody", DateTimeOffset.UtcNow, false, null, Slack);
        var (content, description) = TodoistClient.BuildContent(local);

        Assert.Null(Client().MergeRemoteText(local, Remote(content, description)));
    }

    [Fact]
    public void MergeRemoteText_NewTitle_KeepsBody_DropsTrailer()
    {
        var local = new TaskItem(1, "Title\nbody", DateTimeOffset.UtcNow, false, null, Slack);
        var (_, description) = TodoistClient.BuildContent(local);

        Assert.Equal("Renamed\nbody", Client().MergeRemoteText(local, Remote("Renamed", description)));
    }

    [Fact]
    public void MergeRemoteText_EditedBody_IsTaken_TrailerStillDropped()
    {
        var local = new TaskItem(1, "Title\nbody", DateTimeOffset.UtcNow, false, null, Slack);
        var notes = "new body\n\nFrom Slack · somewhere else\n\nCaptured with SnapDo";

        Assert.Equal("Title\nnew body", Client().MergeRemoteText(local, Remote("Title", notes)));
    }

    [Fact]
    public void MergeRemoteText_TrailerOnly_MeansNoBody()
    {
        var local = new TaskItem(1, "Title\nbody", DateTimeOffset.UtcNow, false, null);

        Assert.Equal("Title", Client().MergeRemoteText(local, Remote("Title", "Captured with SnapDo")));
    }

    [Fact]
    public void MergeRemoteText_CutTitle_IsLeftAlone()
    {
        var local = new TaskItem(1, new string('a', 800), DateTimeOffset.UtcNow, false, null);

        Assert.Null(Client().MergeRemoteText(local, Remote("short", null)));
    }

    [Fact]
    public void ImportedTask_RoundTrips_WithoutSnapDoTrailerOrLabel()
    {
        var client = Client(labels: true);
        var (text, source) = client.ForImport(Remote("Buy milk", "2 litres"));
        var local = new TaskItem(1, text, DateTimeOffset.UtcNow, false, null, source, "r");

        Assert.Equal("Buy milk\n2 litres", text);
        Assert.True(TodoistClient.IsImported(local));
        Assert.Equal(("Buy milk", "2 litres"), TodoistClient.BuildContent(local));
        Assert.Null(client.BuildLabels(local));
        Assert.Null(client.MergeRemoteText(local, Remote("Buy milk", "2 litres")));
        Assert.Equal("Buy oat milk\n2 litres", client.MergeRemoteText(local, Remote("Buy oat milk", "2 litres")));
    }

    [Fact]
    public void IsCopyOf_MatchesWhatCreateSends()
    {
        var local = new TaskItem(1, "Title\nbody", DateTimeOffset.UtcNow, false, null, Slack);
        var (content, description) = TodoistClient.BuildContent(local);

        Assert.True(Client().IsCopyOf(local, Remote(content, description)));
        Assert.False(Client().IsCopyOf(local, Remote("Other", description)));
    }
}

/// <summary>Replies to one Sync command with the given status, echoing its uuid.</summary>
internal sealed class EchoHandler(string status) : HttpMessageHandler
{
    public string? Body { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Body = await request.Content!.ReadAsStringAsync(ct);
        var form = Body.Split('&').Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));
        using var doc = JsonDocument.Parse(form["commands"]);
        var uuid = doc.RootElement[0].GetProperty("uuid").GetString();
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""{"sync_status":{"{{uuid}}":{{status}}},"sync_token":"t"}""", Encoding.UTF8, "application/json"),
        };
    }
}
