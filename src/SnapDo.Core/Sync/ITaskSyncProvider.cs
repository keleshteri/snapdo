namespace SnapDo.Core.Sync;

/// <summary>An online to-do service SnapDo can push tasks to. The local database stays the source of truth.</summary>
public interface ITaskSyncProvider
{
    string Name { get; }

    /// <returns>The new task's id in the service.</returns>
    Task<string> CreateTaskAsync(TaskItem task, CancellationToken ct = default);

    /// <summary>Completes or reopens a task. Throws <see cref="SyncException"/> with NotFound if it no longer exists.</summary>
    Task SetCompletedAsync(string remoteId, bool completed, CancellationToken ct = default);

    /// <summary>Replaces a task's text. Throws <see cref="SyncException"/> with NotFound if it no longer exists.</summary>
    Task UpdateTaskAsync(string remoteId, TaskItem task, CancellationToken ct = default);

    /// <summary>Deletes a task. Throws <see cref="SyncException"/> with NotFound if it no longer exists.</summary>
    Task DeleteTaskAsync(string remoteId, CancellationToken ct = default);

    /// <returns>The subset of <paramref name="remoteIds"/> that are still open (not completed, not deleted).</returns>
    Task<IReadOnlySet<string>> GetOpenIdsAsync(IReadOnlyCollection<string> remoteIds, CancellationToken ct = default);
}
