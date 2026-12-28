using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SnapDo.Core;
using SnapDo.Core.ClickUp;

namespace SnapDo.Tests;

public sealed class ClickUpTwoWayTests : IDisposable
{
    private static readonly Uri ApiBase = new("https://api.test/api/v2/");
    private static readonly ClickUpWorkspace Acme = new("9001", "Acme");
    private static readonly ClickUpAccount Account = new("acc1", 42, "Sam", null, [Acme]);
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    private const string Statuses = """
        {"statuses":[{"status":"complete","type":"closed","orderindex":3},{"status":"to do","type":"open","orderindex":0},
                     {"status":"in progress","type":"custom","orderindex":1},{"status":"review","type":"done","orderindex":2}]}
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"snapdo-clickup2-{Guid.NewGuid():N}");
    private readonly TaskStore _store;
    private readonly RecordingHandler _handler = new();
    private readonly ClickUpPusher _pusher;
    private readonly ClickUpSync _sync;

    public ClickUpTwoWayTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new TaskStore(Path.Combine(_dir, "tasks.db"));
        _store.Initialize();
        _pusher = new ClickUpPusher(_store);
        _sync = new ClickUpSync(_store);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private ClickUpClient NewClient(ClickUpAccount _) => new("pk_123_ABC", _handler, ApiBase);

    private Task<ClickUpPushResult> Push(params ClickUpAccount[] accounts) =>
        _pusher.PushAsync(accounts.Length == 0 ? [Account] : accounts, NewClient, Now);

    private static ClickUpTask Remote(string id, string name, bool closed = false, DateTimeOffset? updated = null, string? listId = "L1") =>
        new(id, name, closed ? "complete" : "to do", closed, null, false, $"https://app.clickup.com/t/{id}", "Sprint 3", updated, listId);

    private static string TaskJson(string id, string name, string listId = "L1") =>
        $$"""{"id":"{{id}}","name":"{{name}}","status":{"status":"to do","type":"open"},"url":"https://app.clickup.com/t/{{id}}","list":{"id":"{{listId}}","name":"Sprint 3"},"date_updated":"1767000000000"}""";

    /// <summary>A ClickUp task already synced into SnapDo, linked to <see cref="Account"/>.</summary>
    private TaskItem Synced(string id = "abc", string name = "Write the report")
    {
        _sync.Apply([Remote(id, name)], Acme, Account);
        return _store.FindByExternalKey(ClickUpSync.KeyFor(id))!;
    }

    // ---- Queueing --------------------------------------------------------------

    [Fact]
    public void UserChanges_ToClickUpTasks_AreQueued_AndCoalesced()
    {
        var task = Synced();
        Assert.Empty(_store.GetAllClickUpOutbox()); // Syncing itself queues nothing.

        _store.SetDone(task.Id, true);
        _store.UpdateText(task.Id, "Write the final report");
        var entry = Assert.Single(_store.GetAllClickUpOutbox());

        Assert.Equal("clickup:abc", entry.Key);
        Assert.Equal(ClickUpFields.Done | ClickUpFields.Name, entry.Fields);
        Assert.Equal(2, entry.Version);
    }

    [Fact]
    public void NothingIsQueued_ForOtherTasks_SyncChanges_NoOps_OrReminderOnlyChanges()
    {
        var plain = _store.Add("Buy milk");
        _store.SetDone(plain.Id, true);

        var task = Synced();
        _store.SetDone(task.Id, true, ChangeOrigin.Sync);
        _store.UpdateText(task.Id, "Write the report"); // Same text.
        _store.SetDone(task.Id, true); // Already done.

        var withDue = Synced("d1", "Due one");
        _store.SetDue(withDue.Id, TaskDue.OnDate(new DateTime(2027, 1, 5)), ChangeOrigin.Sync);
        _store.SetDue(withDue.Id, TaskDue.OnDate(new DateTime(2027, 1, 5), remind: true)); // Only "Remind me" changed.

        Assert.Empty(_store.GetAllClickUpOutbox());
    }

    [Fact]
    public void QueueingRaisesTheEvent()
    {
        var task = Synced();
        var raised = 0;
        _store.ClickUpChangeQueued += (_, _) => raised++;

        _store.SetDone(task.Id, true);

        Assert.Equal(1, raised);
    }

    [Fact]
    public void ASuccessfulPush_KeepsChangesMadeWhileItWasSending()
    {
        var task = Synced();
        _store.SetDone(task.Id, true);
        var sending = Assert.Single(_store.GetAllClickUpOutbox());

        _store.UpdateText(task.Id, "Renamed meanwhile");
        _store.ClickUpPushSucceeded(sending);

        Assert.Single(_store.GetAllClickUpOutbox());
    }

    // ---- Pushing ---------------------------------------------------------------

    [Fact]
    public async Task TickingOff_MovesTheTaskToTheListsClosedStatus()
    {
        var task = Synced();
        _store.SetDone(task.Id, true);
        _handler.Reply(HttpStatusCode.OK, Statuses);
        _handler.Reply(HttpStatusCode.OK, TaskJson("abc", "Write the report"));

        var result = await Push();

        Assert.Equal(new ClickUpPushResult(1, 0, 0, null), result);
        Assert.Equal((HttpMethod.Get, "https://api.test/api/v2/list/L1"), (_handler.Requests[0].Method, _handler.Requests[0].Url));
        var put = _handler.Requests[1];
        Assert.Equal((HttpMethod.Put, "https://api.test/api/v2/task/abc"), (put.Method, put.Url));
        Assert.Equal("""{"status":"complete"}""", put.Body);
        Assert.Empty(_store.GetAllClickUpOutbox());
    }

    [Fact]
    public async Task Untick_MovesItBackToTheFirstOpenStatus()
    {
        var task = Synced();
        _store.SetDone(task.Id, true, ChangeOrigin.Sync);
        _store.SetDone(task.Id, false);
        _handler.Reply(HttpStatusCode.OK, Statuses);
        _handler.Reply(HttpStatusCode.OK, TaskJson("abc", "Write the report"));

        await Push();

        Assert.Equal("""{"status":"to do"}""", _handler.Requests[1].Body);
    }

    [Fact]
    public async Task NameAndDueDate_AreSentWithoutAskingForStatuses()
    {
        var task = Synced();
        var due = new DateTime(2027, 1, 5, 15, 30, 0);
        _store.UpdateText(task.Id, "Write the final report");
        _store.SetDue(task.Id, TaskDue.OnDateTime(due));
        _handler.Reply(HttpStatusCode.OK, TaskJson("abc", "Write the final report"));

        await Push();

        var put = Assert.Single(_handler.Requests);
        using var body = JsonDocument.Parse(put.Body!);
        Assert.Equal("Write the final report", body.RootElement.GetProperty("name").GetString());
        Assert.Equal(new DateTimeOffset(due, TimeZoneInfo.Local.GetUtcOffset(due)).ToUnixTimeMilliseconds(),
            body.RootElement.GetProperty("due_date").GetInt64());
        Assert.True(body.RootElement.GetProperty("due_date_time").GetBoolean());
    }

    [Fact]
    public async Task ClearingTheDueDate_SendsNull()
    {
        _sync.Apply([Remote("abc", "Report") with { Due = Now, DueHasTime = true }], Acme, Account);
        var task = _store.FindByExternalKey("clickup:abc")!;
        _store.SetDue(task.Id, null);
        _handler.Reply(HttpStatusCode.OK, TaskJson("abc", "Report"));

        await Push();

        Assert.Equal("""{"due_date":null,"due_date_time":false}""", Assert.Single(_handler.Requests).Body);
    }

    [Fact]
    public async Task DeletedTasks_AndAccountsWithSendingOff_SendNothing()
    {
        var deleted = Synced("gone", "Deleted one");
        _store.SetDone(deleted.Id, true);
        _store.Delete(deleted.Id);

        var task = Synced();
        _store.SetDone(task.Id, true);

        var result = await Push(Account with { WriteBack = false });

        Assert.Equal(2, result.Dropped);
        Assert.Empty(_handler.Requests);
        Assert.Empty(_store.GetAllClickUpOutbox());
    }

    [Fact]
    public async Task ServerErrors_AreRetriedLater_NotFound_IsDropped()
    {
        var a = Synced("a1", "First");
        var b = Synced("b1", "Second");
        _store.UpdateText(a.Id, "First, renamed");
        _store.UpdateText(b.Id, "Second, renamed");
        _handler.Reply(HttpStatusCode.InternalServerError);
        _handler.Reply(HttpStatusCode.NotFound);

        var result = await Push();

        Assert.Equal((0, 1, 1), (result.Sent, result.Failed, result.Dropped));
        var waiting = Assert.Single(_store.GetAllClickUpOutbox());
        Assert.Equal(("clickup:a1", 1), (waiting.Key, waiting.Attempts));
        Assert.NotNull(waiting.LastError);
        Assert.Empty(_store.GetClickUpOutbox(Now)); // Waits before trying again.
        Assert.Single(_store.GetClickUpOutbox(Now.AddMinutes(2)));
    }

    [Fact]
    public async Task RateLimit_StopsTheRun()
    {
        _store.UpdateText(Synced("a1", "First").Id, "First, renamed");
        _store.UpdateText(Synced("b1", "Second").Id, "Second, renamed");
        _handler.Reply(HttpStatusCode.TooManyRequests);

        var result = await Push();

        Assert.Equal(1, result.Failed);
        Assert.Single(_handler.Requests);
        Assert.Equal(2, _store.GetAllClickUpOutbox().Count);
    }

    [Fact]
    public async Task TasksWithoutALink_AreLookedUpInEachAccount()
    {
        // Synced by 0.12, which didn't remember the account.
        _sync.Apply([Remote("abc", "Old task")], Acme);
        var task = _store.FindByExternalKey("clickup:abc")!;
        _store.UpdateText(task.Id, "Old task, renamed");
        var other = new ClickUpAccount("acc2", 7, "Work", null, [Acme]);
        _handler.Reply(HttpStatusCode.Unauthorized); // acc2 can't see it.
        _handler.Reply(HttpStatusCode.OK, TaskJson("abc", "Old task", "L9")); // acc1 can.
        _handler.Reply(HttpStatusCode.OK, TaskJson("abc", "Old task, renamed", "L9"));

        var result = await Push(other, Account);

        Assert.Equal(1, result.Sent);
        Assert.Equal(new ClickUpLink("clickup:abc", "acc1", "L9"), _store.GetClickUpLink("clickup:abc"));
    }

    [Fact]
    public void TurningSendingOff_DropsOnlyThatAccountsUnsentChanges()
    {
        _store.SetDone(Synced("a1", "Mine").Id, true);
        _sync.Apply([Remote("b1", "Theirs")], Acme, new ClickUpAccount("acc2", 7, "Work", null, [Acme]));
        _store.SetDone(_store.FindByExternalKey("clickup:b1")!.Id, true);

        _store.DropClickUpPushesFor("acc1");

        Assert.Equal("clickup:b1", Assert.Single(_store.GetAllClickUpOutbox()).Key);
        Assert.NotNull(_store.GetClickUpLink("clickup:a1")); // Still linked, for when it is turned back on.
    }

    [Fact]
    public void RemovingAnAccount_ForgetsItsLinksAndUnsentChanges()
    {
        var task = Synced();
        _store.SetDone(task.Id, true);

        _store.ForgetClickUpAccount("acc1");

        Assert.Null(_store.GetClickUpLink("clickup:abc"));
        Assert.Empty(_store.GetAllClickUpOutbox());
    }

    // ---- Pulling ---------------------------------------------------------------

    [Fact]
    public void Sync_DoesNotOverwriteChangesWaitingToBeSent()
    {
        var task = Synced();
        _store.UpdateText(task.Id, "My new name");
        _store.SetDone(task.Id, true);

        _sync.Apply([Remote("abc", "Write the report", updated: Now.AddDays(1))], Acme, Account);

        var after = _store.Get(task.Id)!;
        Assert.Equal("My new name", after.Text);
        Assert.True(after.IsDone);
    }

    [Fact]
    public void Sync_ReopensTasksReopenedInClickUp_OnlyWhenTwoWay()
    {
        var task = Synced();
        _store.SetDone(task.Id, true, ChangeOrigin.Sync);
        var completed = _store.Get(task.Id)!.CompletedAt!.Value;

        _sync.Apply([Remote("abc", "Write the report", updated: completed.AddMinutes(1))], Acme, Account with { WriteBack = false });
        Assert.True(_store.Get(task.Id)!.IsDone);

        _sync.Apply([Remote("abc", "Write the report", updated: completed.AddMinutes(-1))], Acme, Account);
        Assert.True(_store.Get(task.Id)!.IsDone); // The ClickUp change is older than the tick.

        _sync.Apply([Remote("abc", "Write the report", updated: completed.AddMinutes(1))], Acme, Account);
        Assert.False(_store.Get(task.Id)!.IsDone);
        Assert.Empty(_store.GetAllClickUpOutbox());
    }

    // ---- Small parts -----------------------------------------------------------

    [Fact]
    public void PickStatus_PrefersClosed_ThenDone_AndOpen_ThenNotClosed()
    {
        ClickUpStatus open = new("to do", "open", 0), custom = new("doing", "custom", 1),
            done = new("review", "done", 2), closed = new("complete", "closed", 3);

        Assert.Equal(closed, ClickUpPusher.PickStatus([open, custom, done, closed], done: true));
        Assert.Equal(done, ClickUpPusher.PickStatus([open, custom, done], done: true));
        Assert.Equal(open, ClickUpPusher.PickStatus([custom, open, closed], done: false));
        Assert.Equal(custom, ClickUpPusher.PickStatus([custom, closed], done: false));
        Assert.Null(ClickUpPusher.PickStatus([open], done: true));
    }

    [Fact]
    public void DateOnlyDueDates_GoToClickUpAt4amLocal_AndReadBackAsDateOnly()
    {
        var sent = ClickUpPusher.ToClickUpDue(TaskDue.OnDate(new DateTime(2027, 3, 9)));

        Assert.Equal(new DateTime(2027, 3, 9, 4, 0, 0), sent.ToLocalTime().DateTime);
        Assert.False(ClickUpClient.DueHasTime(sent, null));
    }

    [Fact]
    public void AccountsSavedBefore013_SendChangesBackByDefault()
    {
        var account = JsonSerializer.Deserialize<ClickUpAccount>(
            """{"id":"a","userId":1,"userName":"Sam","email":null,"workspaces":[],"lastSyncAt":null,"lastError":null}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        Assert.True(account.WriteBack);
    }
}
