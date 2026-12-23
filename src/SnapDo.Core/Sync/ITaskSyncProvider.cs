namespace SnapDo.Core.Sync;

/// <summary>A task as the online service has it, from a pull.</summary>
/// <param name="Title">The task's title (Todoist "content").</param>
/// <param name="Notes">The task's notes (Todoist "description"), or null.</param>
/// <param name="Done">Completed in the service.</param>
/// <param name="Deleted">Deleted in the service.</param>
/// <param name="AddedAt">When it was created in the service, if known.</param>
/// <param name="InSyncProject">It is in the project SnapDo adds tasks to.</param>
public sealed record RemoteTask(
    string Id,
    string Title,
    string? Notes,
    bool Done,
    bool Deleted,
    DateTimeOffset? AddedAt,
    bool InSyncProject);

/// <summary>What changed in the service since the last pull.</summary>
/// <param name="Full">
/// True when the service sent everything instead of only changes (first sync, or a reset).
/// A full list holds open tasks only: a linked task that is missing was completed or deleted.
/// </param>
/// <param name="Cursor">Pass back next time to get only what changed after this pull.</param>
public sealed record RemoteChanges(IReadOnlyList<RemoteTask> Tasks, bool Full, string Cursor);

/// <summary>
/// An online to-do service SnapDo syncs with. The local database stays the main copy:
/// local changes not yet pushed win over changes made in the service.
/// </summary>
public interface ITaskSyncProvider
{
    string Name { get; }

    /// <param name="createKey">
    /// Stays the same when a create is retried, so the service makes only one copy even if an
    /// earlier attempt went through and only the reply was lost.
    /// </param>
    /// <returns>The new task's id in the service.</returns>
    Task<string> CreateTaskAsync(TaskItem task, string createKey, CancellationToken ct = default);

    /// <summary>Completes or reopens a task. Throws <see cref="SyncException"/> with NotFound if it no longer exists.</summary>
    Task SetCompletedAsync(string remoteId, bool completed, CancellationToken ct = default);

    /// <summary>Replaces a task's text. Throws <see cref="SyncException"/> with NotFound if it no longer exists.</summary>
    Task UpdateTaskAsync(string remoteId, TaskItem task, CancellationToken ct = default);

    /// <summary>Deletes a task. Throws <see cref="SyncException"/> with NotFound if it no longer exists.</summary>
    Task DeleteTaskAsync(string remoteId, CancellationToken ct = default);

    /// <summary>Moves a task into the project SnapDo adds tasks to. Throws NotFound if it no longer exists.</summary>
    Task MoveToSyncProjectAsync(string remoteId, CancellationToken ct = default);

    /// <summary>What changed since <paramref name="cursor"/>; null asks for everything.</summary>
    Task<RemoteChanges> GetChangesAsync(string? cursor, CancellationToken ct = default);

    /// <summary>One task, looked up directly. Null if the service no longer has it at all.</summary>
    Task<RemoteTask?> GetTaskAsync(string remoteId, CancellationToken ct = default);

    /// <summary>
    /// The local text after a change made in the service, or null if the service copy still
    /// matches what SnapDo last sent.
    /// </summary>
    string? MergeRemoteText(TaskItem local, RemoteTask remote);

    /// <summary>True if <paramref name="remote"/> is what creating <paramref name="local"/> would have made.</summary>
    bool IsCopyOf(TaskItem local, RemoteTask remote);

    /// <summary>Text and source for a task created in the service and brought into SnapDo.</summary>
    (string Text, TaskSource Source) ForImport(RemoteTask remote);
}
