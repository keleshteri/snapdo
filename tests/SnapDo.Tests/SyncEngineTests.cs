using SnapDo.Core;
using SnapDo.Core.Sync;

namespace SnapDo.Tests;

/// <summary>
/// In-memory stand-in for Todoist. The first pull is a full list of open tasks; later pulls
/// return every task (done and deleted ones too), which the engine must treat as "maybe changed".
/// </summary>
internal sealed class FakeProvider : ITaskSyncProvider
{
    private int _next = 1;
    private int _cursor;
    public Dictionary<string, (string Text, bool Done)> Remote { get; } = new();
    public HashSet<string> Deleted { get; } = new();
    public Dictionary<string, DateTimeOffset> AddedAt { get; } = new();
    public HashSet<string> OutsideProject { get; } = new();
    public Dictionary<string, string> CreateKeys { get; } = new();
    public List<string> Moved { get; } = new();
    public List<string> PulledWith { get; } = new();
    public SyncException? FailCreateWith { get; set; }
    public SyncException? FailAllWith { get; set; }

    /// <summary>The next create goes through but the reply is lost (timeout).</summary>
    public bool LoseNextCreateReply { get; set; }

    /// <summary>A repeated create key answers "ok" without the id (Todoist may do this).</summary>
    public bool RepeatHasNoId { get; set; }

    public bool ForceFull { get; set; }

    /// <summary>Pulls return nothing (to test the push on its own).</summary>
    public bool HideAllFromPull { get; set; }
    public int Calls { get; private set; }

    public string Name => "Fake";

    /// <summary>Someone adds a task in the service.</summary>
    public string AddInService(string text, bool inProject = true, DateTimeOffset? addedAt = null)
    {
        var id = $"r{_next++}";
        Remote[id] = (text, false);
        AddedAt[id] = addedAt ?? DateTimeOffset.UtcNow.AddSeconds(1);
        if (!inProject) OutsideProject.Add(id);
        return id;
    }

    public Task<string> CreateTaskAsync(TaskItem task, string createKey, CancellationToken ct = default)
    {
        Calls++;
        if (FailAllWith is not null) throw FailAllWith;
        if (FailCreateWith is not null) throw FailCreateWith;
        if (CreateKeys.TryGetValue(createKey, out var existing))
        {
            if (RepeatHasNoId) throw new SyncException(SyncFailure.Rejected, "no id yet");
            return Task.FromResult(existing);
        }
        var id = $"r{_next++}";
        Remote[id] = (task.Text, false);
        AddedAt[id] = DateTimeOffset.UtcNow;
        CreateKeys[createKey] = id;
        if (LoseNextCreateReply)
        {
            LoseNextCreateReply = false;
            throw new SyncException(SyncFailure.Unavailable, "timeout");
        }
        return Task.FromResult(id);
    }

    private void Check(string remoteId)
    {
        Calls++;
        if (FailAllWith is not null) throw FailAllWith;
        if (Deleted.Contains(remoteId) || !Remote.ContainsKey(remoteId))
            throw new SyncException(SyncFailure.NotFound, "gone");
    }

    public Task SetCompletedAsync(string remoteId, bool completed, CancellationToken ct = default)
    {
        Check(remoteId);
        Remote[remoteId] = (Remote[remoteId].Text, completed);
        return Task.CompletedTask;
    }

    public Task UpdateTaskAsync(string remoteId, TaskItem task, CancellationToken ct = default)
    {
        Check(remoteId);
        Remote[remoteId] = (task.Text, Remote[remoteId].Done);
        return Task.CompletedTask;
    }

    public Task DeleteTaskAsync(string remoteId, CancellationToken ct = default)
    {
        Check(remoteId);
        Remote.Remove(remoteId);
        Deleted.Add(remoteId);
        return Task.CompletedTask;
    }

    public Task MoveToSyncProjectAsync(string remoteId, CancellationToken ct = default)
    {
        Check(remoteId);
        Moved.Add(remoteId);
        OutsideProject.Remove(remoteId);
        return Task.CompletedTask;
    }

    private RemoteTask ToRemote(string id) => Remote.TryGetValue(id, out var r) && !Deleted.Contains(id)
        ? new RemoteTask(id, r.Text, null, r.Done, false, AddedAt.GetValueOrDefault(id), !OutsideProject.Contains(id))
        : new RemoteTask(id, "", null, false, true, null, false);

    public Task<RemoteChanges> GetChangesAsync(string? cursor, CancellationToken ct = default)
    {
        Calls++;
        if (FailAllWith is not null) throw FailAllWith;
        PulledWith.Add(cursor ?? "*");
        var full = cursor is null || ForceFull;
        ForceFull = false;
        var ids = full
            ? Remote.Where(kv => !kv.Value.Done && !Deleted.Contains(kv.Key)).Select(kv => kv.Key)
            : Remote.Keys.Concat(Deleted).Distinct();
        List<RemoteTask> tasks = HideAllFromPull ? [] : ids.Select(ToRemote).ToList();
        return Task.FromResult(new RemoteChanges(tasks, full, $"c{++_cursor}"));
    }

    public HashSet<string> GoneWithoutTrace { get; } = new();

    public Task<RemoteTask?> GetTaskAsync(string remoteId, CancellationToken ct = default)
    {
        Calls++;
        return Task.FromResult(GoneWithoutTrace.Contains(remoteId) ? null : ToRemote(remoteId));
    }

    public string? MergeRemoteText(TaskItem local, RemoteTask remote) =>
        remote.Title.Length > 0 && remote.Title != local.Text ? remote.Title : null;

    public bool IsCopyOf(TaskItem local, RemoteTask remote) => remote.Title == local.Text;

    public (string Text, TaskSource Source) ForImport(RemoteTask remote) =>
        (remote.Title, new TaskSource("Fake", "fake", null, null, null));
}

public sealed class SyncEngineTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"snapdo-sync-{Guid.NewGuid():N}.db");
    private readonly TaskStore _store;
    private readonly FakeProvider _remote = new();
    private readonly SyncEngine _engine;

    public SyncEngineTests()
    {
        _store = new TaskStore(_dbPath);
        _store.Initialize();
        _engine = new SyncEngine(_store, _remote);
    }

    public void Dispose()
    {
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }

    private TaskItem Get(long id) => _store.GetAll().Single(t => t.Id == id);

    [Fact]
    public async Task OpenTasks_AreCreated_DoneUnsyncedTasks_AreNot()
    {
        var open = _store.Add("open");
        var done = _store.Add("old done");
        _store.SetDone(done.Id, true);

        var result = await _engine.RunOnceAsync();

        Assert.Equal(1, result.Created);
        Assert.True(result.Succeeded);
        Assert.NotNull(Get(open.Id).RemoteId);
        Assert.Null(Get(done.Id).RemoteId);
        Assert.Single(_remote.Remote);
    }

    [Fact]
    public async Task SecondRun_DoesNothing()
    {
        _store.Add("a");
        await _engine.RunOnceAsync();

        var result = await _engine.RunOnceAsync();

        Assert.Equal(0, result.Created + result.Updated + result.CompletedFromRemote);
        Assert.Single(_remote.Remote);
    }

    [Fact]
    public async Task LocalDone_ClosesRemote_AndLocalUndone_ReopensIt()
    {
        var t = _store.Add("a");
        await _engine.RunOnceAsync();
        var rid = Get(t.Id).RemoteId!;

        _store.SetDone(t.Id, true);
        Assert.Equal(1, (await _engine.RunOnceAsync()).Updated);
        Assert.True(_remote.Remote[rid].Done);
        Assert.True(Get(t.Id).RemoteDone);

        _store.SetDone(t.Id, false);
        Assert.Equal(1, (await _engine.RunOnceAsync()).Updated);
        Assert.False(_remote.Remote[rid].Done);
    }

    [Fact]
    public async Task CompletedInTodoist_MarksLocalDone()
    {
        var t = _store.Add("a");
        await _engine.RunOnceAsync();
        var rid = Get(t.Id).RemoteId!;
        _remote.Remote[rid] = (_remote.Remote[rid].Text, true);

        var result = await _engine.RunOnceAsync();

        Assert.Equal(1, result.CompletedFromRemote);
        Assert.True(Get(t.Id).IsDone);
        Assert.True(Get(t.Id).RemoteDone);
    }

    [Fact]
    public async Task ReopenedLocally_AfterRemoteDelete_IsCreatedAgain()
    {
        var t = _store.Add("a");
        await _engine.RunOnceAsync();
        _store.SetDone(t.Id, true);
        await _engine.RunOnceAsync();
        var oldId = Get(t.Id).RemoteId!;
        _remote.Deleted.Add(oldId);

        _store.SetDone(t.Id, false);
        await _engine.RunOnceAsync();

        var newId = Get(t.Id).RemoteId;
        Assert.NotNull(newId);
        Assert.NotEqual(oldId, newId);
        Assert.False(_remote.Remote[newId!].Done);
    }

    [Fact]
    public async Task RejectedTask_RecordsError_AndOthersContinue()
    {
        var t = _store.Add("bad");
        _remote.FailCreateWith = new SyncException(SyncFailure.Rejected, "too long");

        var result = await _engine.RunOnceAsync();

        Assert.Equal(1, result.TaskErrors);
        Assert.Null(result.Stopped);
        Assert.Equal("too long", Get(t.Id).SyncError);

        _remote.FailCreateWith = null;
        await _engine.RunOnceAsync();
        Assert.Null(Get(t.Id).SyncError);
        Assert.NotNull(Get(t.Id).RemoteId);
    }

    [Fact]
    public async Task Unauthorized_StopsRun_WithoutTouchingTasks()
    {
        _store.Add("a");
        _store.Add("b");
        _remote.FailAllWith = new SyncException(SyncFailure.Unauthorized, "bad token");

        var result = await _engine.RunOnceAsync();

        Assert.Equal(SyncFailure.Unauthorized, result.Stopped?.Failure);
        Assert.Equal(1, _remote.Calls); // stopped at the first call
        Assert.All(_store.GetAll(), t => Assert.Null(t.SyncError));
    }

    [Fact]
    public async Task EditedText_IsPushed_Once()
    {
        var t = _store.Add("old");
        await _engine.RunOnceAsync();
        var rid = Get(t.Id).RemoteId!;

        _store.UpdateText(t.Id, "new");
        Assert.True(Get(t.Id).TextDirty);
        var result = await _engine.RunOnceAsync();

        Assert.Equal(1, result.Updated);
        Assert.Equal("new", _remote.Remote[rid].Text);
        Assert.False(Get(t.Id).TextDirty);
        Assert.Equal(0, (await _engine.RunOnceAsync()).Updated);
    }

    [Fact]
    public async Task EditBeforeFirstSync_IsJustCreatedWithNewText()
    {
        var t = _store.Add("old");
        _store.UpdateText(t.Id, "new");
        Assert.False(Get(t.Id).TextDirty);

        await _engine.RunOnceAsync();

        Assert.Equal("new", Assert.Single(_remote.Remote).Value.Text);
    }

    [Fact]
    public async Task EditAndComplete_BothPushed()
    {
        var t = _store.Add("old");
        await _engine.RunOnceAsync();
        var rid = Get(t.Id).RemoteId!;

        _store.UpdateText(t.Id, "new");
        _store.SetDone(t.Id, true);
        await _engine.RunOnceAsync();

        Assert.Equal(("new", true), _remote.Remote[rid]);
    }

    [Fact]
    public async Task EditedOpenTask_DeletedRemotely_IsCreatedAgain()
    {
        var t = _store.Add("old");
        await _engine.RunOnceAsync();
        var oldId = Get(t.Id).RemoteId!;
        _remote.Deleted.Add(oldId);

        _store.UpdateText(t.Id, "new");
        var result = await _engine.RunOnceAsync();

        Assert.True(result.Succeeded);
        var newId = Get(t.Id).RemoteId!;
        Assert.NotEqual(oldId, newId);
        Assert.Equal(("new", false), _remote.Remote[newId]);
        Assert.False(Get(t.Id).IsDone);
    }

    [Fact]
    public async Task DeletedLocally_IsDeletedRemotely_ThenPurged()
    {
        var keep = _store.Add("keep");
        var drop = _store.Add("drop");
        await _engine.RunOnceAsync();
        var rid = Get(drop.Id).RemoteId!;

        Assert.True(_store.Delete(drop.Id));
        Assert.Single(_store.GetAll()); // hidden straight away
        Assert.Single(_store.GetPendingDeletes());

        var result = await _engine.RunOnceAsync();

        Assert.Equal(1, result.Deleted);
        Assert.Contains(rid, _remote.Deleted);
        Assert.Empty(_store.GetPendingDeletes());
        Assert.Equal(keep.Id, Assert.Single(_store.GetAll()).Id);
    }

    [Fact]
    public async Task DeletedLocally_AlreadyGoneRemotely_IsPurged()
    {
        var t = _store.Add("a");
        await _engine.RunOnceAsync();
        _remote.Deleted.Add(Get(t.Id).RemoteId!);

        _store.Delete(t.Id);
        var result = await _engine.RunOnceAsync();

        Assert.True(result.Succeeded);
        Assert.Empty(_store.GetPendingDeletes());
    }

    [Fact]
    public async Task DeleteWhileOffline_IsRetriedNextRun()
    {
        var t = _store.Add("a");
        await _engine.RunOnceAsync();
        _store.Delete(t.Id);

        _remote.FailAllWith = new SyncException(SyncFailure.Unavailable, "offline");
        var failed = await _engine.RunOnceAsync();
        Assert.NotNull(failed.Stopped);
        Assert.Single(_store.GetPendingDeletes());

        _remote.FailAllWith = null;
        await _engine.RunOnceAsync();
        Assert.Empty(_store.GetPendingDeletes());
        Assert.Empty(_remote.Remote);
    }

    [Fact]
    public async Task UnlinkAll_DropsPendingDeletes()
    {
        var t = _store.Add("a");
        await _engine.RunOnceAsync();
        _store.Delete(t.Id);

        _store.UnlinkAll();

        Assert.Empty(_store.GetPendingDeletes());
        Assert.Empty(_store.GetAll());
    }

    [Fact]
    public async Task UnlinkAll_MakesTasksPushAgain()
    {
        _store.Add("a");
        await _engine.RunOnceAsync();

        _store.UnlinkAll();
        var result = await _engine.RunOnceAsync();

        Assert.Equal(1, result.Created);
        Assert.Equal(2, _remote.Remote.Count);
    }

    // ---- v9: two-way ------------------------------------------------------

    private async Task<(TaskItem Task, string RemoteId)> SyncedTask(string text = "a")
    {
        var t = _store.Add(text);
        await _engine.RunOnceAsync();
        return (Get(t.Id), Get(t.Id).RemoteId!);
    }

    [Fact]
    public async Task PullsIncrementally_AfterTheFirstFullSync()
    {
        await SyncedTask();
        await _engine.RunOnceAsync();

        Assert.Equal("*", _remote.PulledWith[0]);
        Assert.Equal("c1", _remote.PulledWith[1]);
        Assert.Equal("c2", _store.GetSetting(SyncEngine.CursorKey));
    }

    [Fact]
    public async Task ReopenedInTodoist_ReopensLocally()
    {
        var (t, rid) = await SyncedTask();
        _remote.Remote[rid] = ("a", true);
        await _engine.RunOnceAsync();
        Assert.True(Get(t.Id).IsDone);

        _remote.Remote[rid] = ("a", false);
        var result = await _engine.RunOnceAsync();

        Assert.Equal(1, result.ReopenedFromRemote);
        Assert.True(result.ChangedLocalTasks);
        Assert.False(Get(t.Id).IsDone);
        Assert.False(Get(t.Id).RemoteDone);
    }

    [Fact]
    public async Task CompletedHere_AndStillOpenThere_IsPushed_NotUndone()
    {
        var (t, rid) = await SyncedTask();
        _store.SetDone(t.Id, true);

        var result = await _engine.RunOnceAsync();

        Assert.Equal(0, result.ReopenedFromRemote);
        Assert.True(Get(t.Id).IsDone);
        Assert.True(_remote.Remote[rid].Done);
    }

    [Fact]
    public async Task EditedInTodoist_UpdatesLocalText_WithoutPushingBack()
    {
        var (t, rid) = await SyncedTask("old");
        _remote.Remote[rid] = ("renamed in todoist", false);

        var result = await _engine.RunOnceAsync();

        Assert.Equal(1, result.EditedFromRemote);
        Assert.Equal(0, result.Updated);
        Assert.Equal("renamed in todoist", Get(t.Id).Text);
        Assert.False(Get(t.Id).TextDirty);
    }

    [Fact]
    public async Task EditedInBothPlaces_LocalWins()
    {
        var (t, rid) = await SyncedTask("old");
        _remote.Remote[rid] = ("theirs", false);
        _store.UpdateText(t.Id, "mine");

        await _engine.RunOnceAsync();

        Assert.Equal("mine", Get(t.Id).Text);
        Assert.Equal("mine", _remote.Remote[rid].Text);
    }

    [Fact]
    public async Task DeletedInTodoist_RemovesLocally()
    {
        var (t, rid) = await SyncedTask();
        var keep = _store.Add("keep");
        await _engine.RunOnceAsync();
        _remote.Remote.Remove(rid);
        _remote.Deleted.Add(rid);

        var result = await _engine.RunOnceAsync();

        Assert.Equal(1, result.DeletedFromRemote);
        Assert.Equal(keep.Id, Assert.Single(_store.GetAll()).Id);
        Assert.Empty(_store.GetPendingDeletes());
    }

    [Fact]
    public async Task DeletedInTodoist_WhileDoneHere_IsKeptAsDone()
    {
        var (t, rid) = await SyncedTask();
        _store.SetDone(t.Id, true);
        _remote.Remote.Remove(rid);
        _remote.Deleted.Add(rid);

        await _engine.RunOnceAsync();

        Assert.True(Get(t.Id).IsDone);
        Assert.True(Get(t.Id).RemoteDone);
    }

    [Fact]
    public async Task AddedInTodoist_AfterConnecting_IsImported_Once()
    {
        await SyncedTask();
        var rid = _remote.AddInService("from my phone");

        var result = await _engine.RunOnceAsync();
        await _engine.RunOnceAsync();

        Assert.Equal(1, result.Imported);
        var imported = Assert.Single(_store.GetAll(), t => t.Text == "from my phone");
        Assert.Equal(rid, imported.RemoteId);
        Assert.Equal("Fake", imported.Source?.AppName);
        Assert.Equal(2, _remote.Remote.Count); // not pushed back as a new task
    }

    [Fact]
    public async Task TasksInTodoistBeforeConnecting_AreNotImported()
    {
        _remote.AddInService("old todoist task", addedAt: DateTimeOffset.UtcNow.AddDays(-3));

        var first = await _engine.RunOnceAsync();
        var second = await _engine.RunOnceAsync();

        Assert.Equal(0, first.Imported + second.Imported);
        Assert.Empty(_store.GetAll());
    }

    [Fact]
    public async Task AddedInTodoist_InAnotherProject_IsNotImported()
    {
        await SyncedTask();
        _remote.AddInService("other project", inProject: false);

        Assert.Equal(0, (await _engine.RunOnceAsync()).Imported);
    }

    [Fact]
    public async Task Import_CanBeTurnedOff()
    {
        var engine = new SyncEngine(_store, _remote, new SyncOptions(ImportNew: false));
        await engine.RunOnceAsync();
        _remote.AddInService("from my phone");

        Assert.Equal(0, (await engine.RunOnceAsync()).Imported);
    }

    [Fact]
    public async Task ImportedTask_CompletedHere_IsClosedThere()
    {
        await _engine.RunOnceAsync();
        var rid = _remote.AddInService("from my phone");
        await _engine.RunOnceAsync();
        var imported = _store.GetAll().Single();

        _store.SetDone(imported.Id, true);
        await _engine.RunOnceAsync();

        Assert.True(_remote.Remote[rid].Done);
    }

    [Fact]
    public async Task LostCreateReply_RetryUsesSameKey_NoDuplicate()
    {
        var t = _store.Add("a");
        _remote.LoseNextCreateReply = true;

        var failed = await _engine.RunOnceAsync();
        Assert.NotNull(failed.Stopped);
        var key = Get(t.Id).CreateKey;
        Assert.NotNull(key);

        _remote.HideAllFromPull = true; // so the pull cannot link it: the create retry must dedupe on its own
        await _engine.RunOnceAsync();

        Assert.Single(_remote.Remote);
        Assert.Equal(_remote.CreateKeys[key!], Get(t.Id).RemoteId);
        Assert.Null(Get(t.Id).CreateKey);
    }

    [Fact]
    public async Task LostCreateReply_WithoutId_IsLinkedByThePull()
    {
        await _engine.RunOnceAsync();
        var t = _store.Add("a");
        _remote.LoseNextCreateReply = true;
        _remote.RepeatHasNoId = true;
        await _engine.RunOnceAsync();

        var result = await _engine.RunOnceAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.Imported);
        Assert.Single(_remote.Remote);
        Assert.Equal(_remote.Remote.Keys.Single(), Get(t.Id).RemoteId);
        Assert.Single(_store.GetAll());
    }

    [Fact]
    public async Task FullSync_MissingTask_DeletedThere_IsRemoved_GoneWithoutTrace_IsDone()
    {
        var (a, ridA) = await SyncedTask("a");
        var (b, ridB) = await SyncedTask("b");
        _remote.Remote.Remove(ridA);
        _remote.Deleted.Add(ridA);
        _remote.Remote.Remove(ridB);
        _remote.GoneWithoutTrace.Add(ridB);
        _remote.ForceFull = true;

        var result = await _engine.RunOnceAsync();

        Assert.Equal(1, result.DeletedFromRemote);
        Assert.Equal(1, result.CompletedFromRemote);
        Assert.True(Assert.Single(_store.GetAll()).IsDone);
        Assert.Equal(b.Id, _store.GetAll().Single().Id);
    }

    [Fact]
    public async Task ProjectChanged_MovesOpenTasks_Once()
    {
        var (open, rid) = await SyncedTask("open");
        var (done, _) = await SyncedTask("done");
        _store.SetDone(done.Id, true);
        await _engine.RunOnceAsync();

        _store.SetSetting(SyncEngine.MovePendingKey, "1");
        var result = await _engine.RunOnceAsync();
        await _engine.RunOnceAsync();

        Assert.Equal(1, result.Moved);
        Assert.Equal([rid], _remote.Moved);
        Assert.Null(_store.GetSetting(SyncEngine.MovePendingKey));
    }

    [Fact]
    public async Task UnlinkAll_ResetsTheCursor()
    {
        await SyncedTask();
        Assert.NotNull(_store.GetSetting(SyncEngine.CursorKey));

        _store.UnlinkAll();

        Assert.Null(_store.GetSetting(SyncEngine.CursorKey));
        Assert.Null(_store.GetSetting(SyncEngine.ImportSinceKey));
    }
}
