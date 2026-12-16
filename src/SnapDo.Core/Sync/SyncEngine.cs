namespace SnapDo.Core.Sync;

public sealed record SyncResult(int Created, int Updated, int CompletedFromRemote, int TaskErrors, SyncException? Stopped)
{
    public bool Succeeded => Stopped is null && TaskErrors == 0;
}

/// <summary>
/// One-way-first sync: local changes are pushed, and the only thing pulled back is
/// "this task was completed or deleted in the service", which marks it done locally.
/// Rules:
///  - Open local tasks without a remote id are created remotely.
///  - Done local tasks without a remote id are never pushed (no flood of old tasks).
///  - A local done/undone change is pushed as close/reopen.
///  - Reopening a task that was deleted remotely creates it again.
///  - Deleting a task locally only unlinks it; the remote copy is left alone.
/// </summary>
public sealed class SyncEngine(TaskStore store, ITaskSyncProvider provider)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<SyncResult> RunOnceAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await RunCoreAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SyncResult> RunCoreAsync(CancellationToken ct)
    {
        int created = 0, updated = 0, pulled = 0, errors = 0;
        try
        {
            // 1. Push: create and close/reopen.
            foreach (var task in store.GetAll())
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (task.RemoteId is null)
                    {
                        if (!task.IsDone)
                        {
                            var remoteId = await provider.CreateTaskAsync(task, ct);
                            store.SetRemote(task.Id, remoteId, remoteDone: false);
                            created++;
                        }
                    }
                    else if (task.IsDone != task.RemoteDone)
                    {
                        await PushDoneStateAsync(task, ct);
                        updated++;
                    }
                }
                catch (SyncException ex) when (!ex.StopsRun)
                {
                    store.SetSyncError(task.Id, ex.Message);
                    errors++;
                }
            }

            // 2. Pull: linked open tasks that are no longer open remotely were completed (or deleted) there.
            var linkedOpen = store.GetAll().Where(t => t is { IsDone: false, RemoteDone: false, RemoteId: not null }).ToList();
            if (linkedOpen.Count > 0)
            {
                var stillOpen = await provider.GetOpenIdsAsync(linkedOpen.Select(t => t.RemoteId!).ToList(), ct);
                foreach (var task in linkedOpen.Where(t => !stillOpen.Contains(t.RemoteId!)))
                {
                    store.SetDone(task.Id, true);
                    store.SetRemote(task.Id, task.RemoteId, remoteDone: true);
                    pulled++;
                }
            }

            return new SyncResult(created, updated, pulled, errors, null);
        }
        catch (SyncException ex) when (ex.StopsRun)
        {
            Log.Error($"{provider.Name} sync stopped: {ex.Message}");
            return new SyncResult(created, updated, pulled, errors, ex);
        }
    }

    private async Task PushDoneStateAsync(TaskItem task, CancellationToken ct)
    {
        try
        {
            await provider.SetCompletedAsync(task.RemoteId!, task.IsDone, ct);
            store.SetRemote(task.Id, task.RemoteId, task.IsDone);
        }
        catch (SyncException ex) when (ex.Failure == SyncFailure.NotFound)
        {
            if (task.IsDone)
            {
                // Completed locally, already gone remotely: nothing left to do.
                store.SetRemote(task.Id, task.RemoteId, remoteDone: true);
            }
            else
            {
                // Reopened locally but deleted remotely: put it back.
                var remoteId = await provider.CreateTaskAsync(task, ct);
                store.SetRemote(task.Id, remoteId, remoteDone: false);
            }
        }
    }
}
