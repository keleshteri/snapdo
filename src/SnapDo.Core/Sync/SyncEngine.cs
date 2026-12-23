using System.Globalization;

namespace SnapDo.Core.Sync;

public sealed record SyncResult(int Created, int Updated, int CompletedFromRemote, int TaskErrors, SyncException? Stopped,
    int Deleted = 0, int ReopenedFromRemote = 0, int EditedFromRemote = 0, int DeletedFromRemote = 0, int Imported = 0,
    int Moved = 0)
{
    public bool Succeeded => Stopped is null && TaskErrors == 0;

    /// <summary>Local tasks were changed by the pull, so lists should refresh.</summary>
    public bool ChangedLocalTasks =>
        CompletedFromRemote + ReopenedFromRemote + EditedFromRemote + DeletedFromRemote + Imported > 0;
}

/// <param name="ImportNew">Bring tasks created in the service's sync project into SnapDo.</param>
public sealed record SyncOptions(bool ImportNew = true);

/// <summary>
/// Two-way sync with one online service. Each run:
///  1. Pull: take what changed in the service. Completing, reopening, editing and deleting there
///     are copied here, unless the same task was changed here since the last sync (then the local
///     change wins and is pushed in step 4). New tasks added to the sync project are imported.
///  2. Deletes made here remove the remote copy.
///  3. If the sync project changed, open tasks are moved there.
///  4. Push: create, update text, close/reopen.
/// Done local tasks that were never synced are not pushed (no flood of old tasks).
/// </summary>
public sealed class SyncEngine(TaskStore store, ITaskSyncProvider provider, SyncOptions? options = null)
{
    /// <summary>Where the last pull ended, so the next one gets only changes.</summary>
    public const string CursorKey = "sync.cursor";

    /// <summary>Remote tasks added after this time (ISO 8601) count as new and are imported.</summary>
    public const string ImportSinceKey = "sync.import_since";

    /// <summary>Set to "1" when open tasks should be moved to a newly chosen project.</summary>
    public const string MovePendingKey = "sync.move_pending";

    private readonly SyncOptions _options = options ?? new SyncOptions();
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

    private sealed class Counts
    {
        public int Created, Updated, Completed, Reopened, Edited, RemoteDeleted, Imported, Errors, Deleted, Moved;

        public SyncResult ToResult(SyncException? stopped) =>
            new(Created, Updated, Completed, Errors, stopped, Deleted, Reopened, Edited, RemoteDeleted, Imported, Moved);
    }

    private async Task<SyncResult> RunCoreAsync(CancellationToken ct)
    {
        var n = new Counts();
        try
        {
            await PullAsync(n, ct);
            await PushDeletesAsync(n, ct);
            await MoveIfPendingAsync(n, ct);
            await PushAsync(n, ct);
            return n.ToResult(null);
        }
        catch (SyncException ex) when (ex.StopsRun)
        {
            Log.Error($"{provider.Name} sync stopped: {ex.Message}");
            return n.ToResult(ex);
        }
    }

    // ---- 1. Pull ----------------------------------------------------------

    private async Task PullAsync(Counts n, CancellationToken ct)
    {
        var changes = await provider.GetChangesAsync(store.GetSetting(CursorKey), ct);

        var all = store.GetAll();
        var linked = all.Where(t => t.RemoteId is not null)
            .GroupBy(t => t.RemoteId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var pendingDelete = store.GetPendingDeletes().Select(p => p.RemoteId).ToHashSet(StringComparer.Ordinal);
        var waitingForCreate = all.Where(t => t is { RemoteId: null, CreateKey: not null, IsDone: false }).ToList();
        var importSince = ParseTime(store.GetSetting(ImportSinceKey));
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var remote in changes.Tasks)
        {
            ct.ThrowIfCancellationRequested();
            seen.Add(remote.Id);
            if (pendingDelete.Contains(remote.Id))
            {
                continue; // Deleted here; step 2 deletes it there.
            }
            if (linked.TryGetValue(remote.Id, out var local))
            {
                Apply(local, remote, n);
                continue;
            }
            if (remote.Done || remote.Deleted)
            {
                continue;
            }

            // A create whose reply was lost: link it instead of importing a copy.
            var orphan = waitingForCreate.FirstOrDefault(t => provider.IsCopyOf(t, remote));
            if (orphan is not null)
            {
                waitingForCreate.Remove(orphan);
                store.SetRemote(orphan.Id, remote.Id, remoteDone: false);
                continue;
            }

            if (_options.ImportNew && !changes.Full && remote.InSyncProject
                && importSince is { } since && remote.AddedAt is { } added && added > since)
            {
                var (text, source) = provider.ForImport(remote);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    store.AddFromRemote(text, source, remote.Id);
                    n.Imported++;
                }
            }
        }

        if (changes.Full)
        {
            // A full list has open tasks only. Linked open tasks that are missing were completed or deleted there.
            foreach (var local in linked.Values.Where(t => t is { IsDone: false, RemoteDone: false } && !seen.Contains(t.RemoteId!)))
            {
                ct.ThrowIfCancellationRequested();
                var remote = await provider.GetTaskAsync(local.RemoteId!, ct);
                if (remote is not null)
                {
                    Apply(local, remote, n);
                }
                else
                {
                    // Gone without saying how: keep it here, as done.
                    store.SetDone(local.Id, true);
                    store.SetRemote(local.Id, local.RemoteId, remoteDone: true);
                    n.Completed++;
                }
            }

            // From now on, tasks added in the service are new and get imported.
            store.SetSetting(ImportSinceKey, DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }

        store.SetSetting(CursorKey, changes.Cursor);
    }

    private void Apply(TaskItem local, RemoteTask remote, Counts n)
    {
        var changedHere = local.IsDone != local.RemoteDone;
        if (remote.Deleted)
        {
            if (!changedHere && !local.TextDirty)
            {
                store.RemoveForGood(local.Id);
                n.RemoteDeleted++;
            }
            // Otherwise it was changed here since the last sync: the push puts it back (or settles it as done).
            return;
        }

        if (!changedHere && remote.Done != local.RemoteDone)
        {
            store.SetDone(local.Id, remote.Done);
            store.SetRemote(local.Id, local.RemoteId, remote.Done);
            if (remote.Done)
            {
                n.Completed++;
            }
            else
            {
                n.Reopened++;
            }
        }
        else if (changedHere && remote.Done == local.IsDone)
        {
            // Both sides already agree; nothing to push.
            store.SetRemote(local.Id, local.RemoteId, remote.Done);
        }

        if (!local.TextDirty && provider.MergeRemoteText(local, remote) is { } text && store.ApplyRemoteText(local.Id, text))
        {
            n.Edited++;
        }
    }

    // ---- 2. Deletes made here --------------------------------------------

    private async Task PushDeletesAsync(Counts n, CancellationToken ct)
    {
        foreach (var (id, remoteId) in store.GetPendingDeletes())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await provider.DeleteTaskAsync(remoteId, ct);
            }
            catch (SyncException ex) when (ex.Failure == SyncFailure.NotFound)
            {
                // Already gone remotely.
            }
            catch (SyncException ex) when (!ex.StopsRun)
            {
                Log.Error($"{provider.Name}: couldn't delete task {id}: {ex.Message}");
                n.Errors++;
                continue;
            }
            store.Purge(id);
            n.Deleted++;
        }
    }

    // ---- 3. Project changed ----------------------------------------------

    private async Task MoveIfPendingAsync(Counts n, CancellationToken ct)
    {
        if (store.GetSetting(MovePendingKey) != "1")
        {
            return;
        }
        foreach (var task in store.GetAll().Where(t => t is { IsDone: false, RemoteId: not null }))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await provider.MoveToSyncProjectAsync(task.RemoteId!, ct);
                n.Moved++;
            }
            catch (SyncException ex) when (ex.Failure == SyncFailure.NotFound)
            {
                // Gone remotely; the next pull or push deals with it.
            }
            catch (SyncException ex) when (!ex.StopsRun)
            {
                Log.Error($"{provider.Name}: couldn't move task {task.Id}: {ex.Message}");
                n.Errors++;
            }
        }
        store.SetSetting(MovePendingKey, null);
    }

    // ---- 4. Push ----------------------------------------------------------

    private async Task PushAsync(Counts n, CancellationToken ct)
    {
        foreach (var task in store.GetAll())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (task.RemoteId is null)
                {
                    if (!task.IsDone)
                    {
                        await CreateAsync(task, ct);
                        n.Created++;
                    }
                    continue;
                }

                var current = task;
                if (task.TextDirty)
                {
                    current = await PushTextAsync(task, ct);
                    n.Updated++;
                }
                if (current.IsDone != current.RemoteDone)
                {
                    await PushDoneStateAsync(current, ct);
                    if (!task.TextDirty)
                    {
                        n.Updated++;
                    }
                }
            }
            catch (SyncException ex) when (!ex.StopsRun)
            {
                store.SetSyncError(task.Id, ex.Message);
                n.Errors++;
            }
        }
    }

    private async Task<string> CreateAsync(TaskItem task, CancellationToken ct)
    {
        var key = store.EnsureCreateKey(task.Id);
        var remoteId = await provider.CreateTaskAsync(task, key, ct);
        store.SetRemote(task.Id, remoteId, remoteDone: false);
        return remoteId;
    }

    /// <returns>The task as it now stands remotely (its remote id and done state may have changed).</returns>
    private async Task<TaskItem> PushTextAsync(TaskItem task, CancellationToken ct)
    {
        try
        {
            await provider.UpdateTaskAsync(task.RemoteId!, task, ct);
            store.MarkTextSynced(task.Id, task.Text);
            store.SetSyncError(task.Id, null);
            return task;
        }
        catch (SyncException ex) when (ex.Failure == SyncFailure.NotFound)
        {
            if (task.IsDone)
            {
                // Edited a done task that is gone remotely: nothing to bring back.
                store.SetRemote(task.Id, task.RemoteId, remoteDone: true);
                store.MarkTextSynced(task.Id, task.Text);
                return task with { RemoteDone = true };
            }

            // Edited an open task that was deleted remotely: put it back with the new text.
            var remoteId = await RecreateAsync(task, ct);
            store.MarkTextSynced(task.Id, task.Text);
            return task with { RemoteId = remoteId, RemoteDone = false };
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
                await RecreateAsync(task, ct);
            }
        }
    }

    /// <summary>Creates a fresh remote copy; the old link is dropped first so a new create key is used.</summary>
    private async Task<string> RecreateAsync(TaskItem task, CancellationToken ct)
    {
        store.SetRemote(task.Id, null, remoteDone: false);
        return await CreateAsync(task with { RemoteId = null }, ct);
    }

    private static DateTimeOffset? ParseTime(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
}
