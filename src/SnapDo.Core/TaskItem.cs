namespace SnapDo.Core;

/// <summary>A single captured task.</summary>
/// <param name="RemoteId">Id of the copy in the online service (Todoist), or null if not synced.</param>
/// <param name="RemoteDone">Done state the online copy had at the last sync.</param>
/// <param name="SyncError">Last error syncing this task, or null.</param>
public sealed record TaskItem(
    long Id,
    string Text,
    DateTimeOffset CreatedAt,
    bool IsDone,
    DateTimeOffset? CompletedAt,
    TaskSource? Source = null,
    string? RemoteId = null,
    bool RemoteDone = false,
    string? SyncError = null);
