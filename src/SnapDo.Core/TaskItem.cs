namespace SnapDo.Core;

/// <summary>A single captured task.</summary>
/// <param name="RemoteId">Id of the copy in the online service (Todoist), or null if not synced.</param>
/// <param name="RemoteDone">Done state the online copy had at the last sync.</param>
/// <param name="SyncError">Last error syncing this task, or null.</param>
/// <param name="TextDirty">The text was edited since it was last pushed to the online service.</param>
/// <param name="CreateKey">Key of a create request that may have reached the online service without a reply.
/// A retry sends the same key, so the service doesn't make a second copy.</param>
public sealed record TaskItem(
    long Id,
    string Text,
    DateTimeOffset CreatedAt,
    bool IsDone,
    DateTimeOffset? CompletedAt,
    TaskSource? Source = null,
    string? RemoteId = null,
    bool RemoteDone = false,
    string? SyncError = null,
    bool TextDirty = false,
    string? CreateKey = null);
