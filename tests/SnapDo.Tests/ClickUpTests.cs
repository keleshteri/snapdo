using System.Net;
using Microsoft.Data.Sqlite;
using SnapDo.Core;
using SnapDo.Core.ClickUp;

namespace SnapDo.Tests;

public sealed class ClickUpTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"snapdo-clickup-{Guid.NewGuid():N}");
    private readonly TaskStore _store;
    private readonly RecordingHandler _handler = new();
    private readonly ClickUpClient _client;
    private static readonly ClickUpWorkspace Acme = new("9001", "Acme");

    public ClickUpTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new TaskStore(Path.Combine(_dir, "tasks.db"));
        _store.Initialize();
        _client = new ClickUpClient("pk_123_ABC", _handler, new Uri("https://api.test/api/v2/"));
    }

    public void Dispose()
    {
        _client.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Reverses the text: enough to prove the stored value isn't the token itself.</summary>
    private sealed class FakeProtector : ISecretProtector
    {
        public string Protect(string secret) => "enc:" + new string(secret.Reverse().ToArray());

        public string Unprotect(string protectedSecret) =>
            protectedSecret.StartsWith("enc:", StringComparison.Ordinal)
                ? new string(protectedSecret[4..].Reverse().ToArray())
                : throw new System.Security.Cryptography.CryptographicException("not ours");
    }

    private static string TaskJson(string id, string name, string type = "open", string? due = null, string? listName = "Sprint 3") =>
        $$"""{"id":"{{id}}","name":"{{name}}","status":{"status":"{{type}}","type":"{{type}}"},"due_date":{{(due is null ? "null" : $"\"{due}\"")}},"url":"https://app.clickup.com/t/{{id}}","list":{"name":"{{listName}}"},"date_updated":"1767000000000"}""";

    private static ClickUpTask Task(string id, string name, bool closed = false, DateTimeOffset? due = null, bool hasTime = false) =>
        new(id, name, closed ? "complete" : "open", closed, due, hasTime, $"https://app.clickup.com/t/{id}", "Sprint 3", null);

    // ---- Client ----------------------------------------------------------------

    [Fact]
    public async Task Client_SendsTheTokenAsIs_AndReadsUserAndWorkspaces()
    {
        _handler.Reply(HttpStatusCode.OK, """{"user":{"id":42,"username":"Sam Lee","email":"sam@example.com"}}""");
        _handler.Reply(HttpStatusCode.OK, """{"teams":[{"id":"9001","name":"Acme"},{"id":"9002","name":"Side project"}]}""");

        var user = await _client.GetUserAsync();
        var workspaces = await _client.GetWorkspacesAsync();

        Assert.Equal(new ClickUpUser(42, "Sam Lee", "sam@example.com"), user);
        Assert.Equal([Acme, new ClickUpWorkspace("9002", "Side project")], workspaces);
        Assert.Equal("https://api.test/api/v2/user", _handler.Requests[0].Url);
        Assert.Equal("pk_123_ABC", _handler.Requests[0].Auth);
    }

    [Fact]
    public async Task Client_PagesThroughAssignedTasks_WithFilters()
    {
        var page0 = string.Join(",", Enumerable.Range(0, ClickUpClient.PageSize).Select(i => TaskJson($"t{i}", $"Task {i}")));
        _handler.Reply(HttpStatusCode.OK, $$"""{"tasks":[{{page0}}],"last_page":false}""");
        _handler.Reply(HttpStatusCode.OK, $$"""{"tasks":[{{TaskJson("last", "Last", "closed", "1767225600000")}}],"last_page":true}""");

        var since = DateTimeOffset.FromUnixTimeMilliseconds(1767000000000);
        var tasks = await _client.GetAssignedTasksAsync("9001", 42, since, includeClosed: true);

        Assert.Equal(ClickUpClient.PageSize + 1, tasks.Count);
        Assert.Contains("team/9001/task?page=0&", _handler.Requests[0].Url);
        Assert.Contains("assignees%5B%5D=42", _handler.Requests[0].Url);
        Assert.Contains("include_closed=true", _handler.Requests[0].Url);
        Assert.Contains("date_updated_gt=1767000000000", _handler.Requests[0].Url);
        Assert.Contains("page=1", _handler.Requests[1].Url);
        var last = tasks[^1];
        Assert.True(last.IsClosed);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1767225600000), last.Due);
        Assert.Equal("https://app.clickup.com/t/last", last.Url);
        Assert.Equal("Sprint 3", last.ListName);
    }

    [Fact]
    public async Task Client_ExplainsBadTokensAndOutages()
    {
        _handler.Reply(HttpStatusCode.Unauthorized, """{"err":"Token invalid"}""");
        var bad = await Assert.ThrowsAsync<ClickUpException>(() => _client.GetUserAsync());
        Assert.True(bad.Unauthorized);

        _handler.Reply(HttpStatusCode.TooManyRequests);
        Assert.Contains("slow down", (await Assert.ThrowsAsync<ClickUpException>(() => _client.GetUserAsync())).Message);

        _handler.Reply(HttpStatusCode.OK, "not json");
        await Assert.ThrowsAsync<ClickUpException>(() => _client.GetUserAsync());
    }

    [Theory]
    [InlineData("pk_123_ABCDEF", true)]
    [InlineData("  pk_123_ABCDEF  ", true)]
    [InlineData("pk_1 23", false)]
    [InlineData("sk_123_ABCDEF", false)]
    [InlineData("", false)]
    public void TokenShape_IsChecked(string token, bool ok) => Assert.Equal(ok, ClickUpClient.LooksLikeToken(token));

    [Fact]
    public void DueTime_IsDetected()
    {
        var midnight = new DateTimeOffset(new DateTime(2027, 3, 1, 0, 0, 0), TimeZoneInfo.Local.GetUtcOffset(new DateTime(2027, 3, 1)));
        Assert.False(ClickUpClient.DueHasTime(midnight, null));
        Assert.False(ClickUpClient.DueHasTime(midnight.AddHours(4), null));
        Assert.True(ClickUpClient.DueHasTime(midnight.AddHours(15), null));
        Assert.True(ClickUpClient.DueHasTime(midnight, true));
        Assert.False(ClickUpClient.DueHasTime(null, true));
    }

    // ---- Accounts --------------------------------------------------------------

    [Fact]
    public void Accounts_StoreTokensEncrypted_OneEntryPerUser()
    {
        var accounts = new ClickUpAccounts(_store, new FakeProtector());
        var sam = accounts.Save(new ClickUpUser(42, "Sam", "sam@example.com"), [Acme], "pk_old");
        var again = accounts.Save(new ClickUpUser(42, "Sam", "sam@example.com"), [Acme], "pk_new");
        var other = accounts.Save(new ClickUpUser(7, "Work Sam", null), [], "pk_work");

        Assert.Equal(sam.Id, again.Id);
        Assert.Equal(2, accounts.All().Count);
        Assert.Equal("pk_new", accounts.TokenFor(sam.Id));
        Assert.DoesNotContain("pk_new", _store.GetSetting($"clickup.token.{sam.Id}"));
        Assert.DoesNotContain("pk_", _store.GetSetting("clickup.accounts"));

        _store.SetSetting($"clickup.token.{other.Id}", "garbage from another PC");
        Assert.Null(accounts.TokenFor(other.Id));

        accounts.Remove(sam.Id);
        Assert.Equal(7, Assert.Single(accounts.All()).UserId);
        Assert.Null(_store.GetSetting($"clickup.token.{sam.Id}"));
    }

    // ---- Sync ------------------------------------------------------------------

    [Fact]
    public void Sync_CreatesOpenTasks_SkipsClosedOnes()
    {
        var sync = new ClickUpSync(_store);
        var due = new DateTimeOffset(2027, 2, 1, 15, 30, 0, TimeSpan.Zero);

        var (created, updated) = sync.Apply([Task("a1", "Fix login", due: due, hasTime: true), Task("a2", "Old", closed: true)], Acme);

        var task = Assert.Single(created);
        Assert.Empty(updated);
        Assert.Equal("Fix login", task.Text);
        Assert.Equal("clickup:a1", task.ExternalKey);
        Assert.Equal(due, task.Due!.At);
        Assert.True(task.Due.HasTime);
        Assert.Equal(new TaskSource("ClickUp", "clickup", null, "Sprint 3 (Acme)", "https://app.clickup.com/t/a1"), task.Source);
        Assert.Equal("ClickUp · Sprint 3 (Acme)", task.Source!.Label);
    }

    [Fact]
    public void Sync_UpdatesNameDueAndDone_KeepingRemindMe()
    {
        var sync = new ClickUpSync(_store);
        var task = Assert.Single(sync.Apply([Task("a1", "Fix login", due: new DateTimeOffset(2027, 2, 1, 12, 0, 0, TimeSpan.Zero), hasTime: true)], Acme).Created);
        _store.SetDue(task.Id, task.Due! with { Remind = true });

        var later = new DateTimeOffset(2027, 2, 3, 12, 0, 0, TimeSpan.Zero);
        var (created, updated) = sync.Apply([Task("a1", "Fix login on mobile", due: later, hasTime: true)], Acme);

        Assert.Empty(created);
        var u = Assert.Single(updated);
        Assert.Equal("Fix login on mobile", u.Text);
        Assert.Equal(later, u.Due!.At);
        Assert.True(u.Due.Remind);

        Assert.True(Assert.Single(sync.Apply([Task("a1", "Fix login on mobile", closed: true, due: later, hasTime: true)], Acme).Updated).IsDone);
        Assert.Empty(sync.Apply([Task("a1", "Fix login on mobile", closed: true, due: later, hasTime: true)], Acme).Updated);
    }

    [Fact]
    public void Sync_LeavesTasksYouFinished_AndDoesNotBringBackDeletedOnes()
    {
        var sync = new ClickUpSync(_store);
        var a = Assert.Single(sync.Apply([Task("a1", "One")], Acme).Created);
        var b = Assert.Single(sync.Apply([Task("b1", "Two")], Acme).Created);
        _store.SetDone(a.Id, true);
        _store.Delete(b.Id);

        var (created, updated) = sync.Apply([Task("a1", "One"), Task("b1", "Two, renamed")], Acme);

        Assert.Empty(created);
        Assert.Empty(updated);
        Assert.True(_store.Get(a.Id)!.IsDone);
        Assert.Single(_store.GetAll());
    }

    [Fact]
    public async Task SyncAsync_FirstTimeOpenTasksOnly_ThenChangesSince()
    {
        var sync = new ClickUpSync(_store);
        var account = new ClickUpAccount("acc", 42, "Sam", null, []);
        var t0 = new DateTimeOffset(2027, 1, 1, 9, 0, 0, TimeSpan.Zero);

        _handler.Reply(HttpStatusCode.OK, """{"teams":[{"id":"9001","name":"Acme"}]}""");
        _handler.Reply(HttpStatusCode.OK, $$"""{"tasks":[{{TaskJson("a1", "Fix login")}}],"last_page":true}""");
        var (afterFirst, first) = await sync.SyncAsync(account, _client, t0);

        Assert.Single(first.Created);
        Assert.Equal(t0, afterFirst.LastSyncAt);
        Assert.Equal([Acme], afterFirst.Workspaces);
        Assert.Contains("include_closed=false", _handler.Requests[1].Url);
        Assert.DoesNotContain("date_updated_gt", _handler.Requests[1].Url);

        _handler.Reply(HttpStatusCode.OK, """{"teams":[{"id":"9001","name":"Acme"}]}""");
        _handler.Reply(HttpStatusCode.OK, $$"""{"tasks":[{{TaskJson("a1", "Fix login", "closed")}}],"last_page":true}""");
        var (_, second) = await sync.SyncAsync(afterFirst, _client, t0.AddMinutes(5));

        Assert.True(Assert.Single(second.Updated).IsDone);
        Assert.Contains("include_closed=true", _handler.Requests[3].Url);
        Assert.Contains($"date_updated_gt={t0.AddMinutes(-10).ToUnixTimeMilliseconds()}", _handler.Requests[3].Url);
    }
}
