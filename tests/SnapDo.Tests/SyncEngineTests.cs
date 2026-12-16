using SnapDo.Core;
using SnapDo.Core.Sync;

namespace SnapDo.Tests;

/// <summary>In-memory stand-in for Todoist.</summary>
internal sealed class FakeProvider : ITaskSyncProvider
{
    private int _next = 1;
    public Dictionary<string, (string Text, bool Done)> Remote { get; } = new();
    public HashSet<string> Deleted { get; } = new();
    public SyncException? FailCreateWith { get; set; }
    public SyncException? FailAllWith { get; set; }
    public int Calls { get; private set; }

    public string Name => "Fake";

    public Task<string> CreateTaskAsync(TaskItem task, CancellationToken ct = default)
    {
        Calls++;
        if (FailAllWith is not null) throw FailAllWith;
        if (FailCreateWith is not null) throw FailCreateWith;
        var id = $"r{_next++}";
        Remote[id] = (task.Text, false);
        return Task.FromResult(id);
    }

    public Task SetCompletedAsync(string remoteId, bool completed, CancellationToken ct = default)
    {
        Calls++;
        if (FailAllWith is not null) throw FailAllWith;
        if (Deleted.Contains(remoteId) || !Remote.ContainsKey(remoteId))
            throw new SyncException(SyncFailure.NotFound, "gone");
        Remote[remoteId] = (Remote[remoteId].Text, completed);
        return Task.CompletedTask;
    }

    public Task<IReadOnlySet<string>> GetOpenIdsAsync(IReadOnlyCollection<string> remoteIds, CancellationToken ct = default)
    {
        Calls++;
        if (FailAllWith is not null) throw FailAllWith;
        IReadOnlySet<string> open = remoteIds
            .Where(id => Remote.TryGetValue(id, out var r) && !r.Done && !Deleted.Contains(id))
            .ToHashSet();
        return Task.FromResult(open);
    }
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
    public async Task UnlinkAll_MakesTasksPushAgain()
    {
        _store.Add("a");
        await _engine.RunOnceAsync();

        _store.UnlinkAll();
        var result = await _engine.RunOnceAsync();

        Assert.Equal(1, result.Created);
        Assert.Equal(2, _remote.Remote.Count);
    }
}
