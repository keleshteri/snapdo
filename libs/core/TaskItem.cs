namespace SnapDo.Core;

/// <summary>A single captured task.</summary>
/// <param name="ExternalKey">
/// Set for tasks that mirror something elsewhere, such as "clickup:86abc" or "slack:T1:C2:1712.34", so a later
/// notification or sync updates this task instead of adding another.
/// </param>
public sealed record TaskItem(
    long Id,
    string Text,
    DateTimeOffset CreatedAt,
    bool IsDone,
    DateTimeOffset? CompletedAt,
    TaskSource? Source = null,
    TaskDue? Due = null,
    DateTimeOffset? RemindedAt = null,
    string? ExternalKey = null);
