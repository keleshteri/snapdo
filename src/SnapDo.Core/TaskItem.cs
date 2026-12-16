namespace SnapDo.Core;

/// <summary>A single captured task.</summary>
public sealed record TaskItem(
    long Id,
    string Text,
    DateTimeOffset CreatedAt,
    bool IsDone,
    DateTimeOffset? CompletedAt,
    TaskSource? Source = null);
