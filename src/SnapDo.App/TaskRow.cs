using System.Windows;
using SnapDo.App.Capture;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>What the task list binds to: a task plus display helpers.</summary>
public sealed class TaskRow(TaskItem item)
{
    public TaskItem Item { get; } = item;

    public long Id => Item.Id;
    public string Text => Item.Text;
    public bool IsDone => Item.IsDone;

    public string? SourceLabel => Item.Source?.Label;
    public Visibility SourceVisibility => Item.Source is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility OpenVisibility => SourceOpener.CanOpen(Item.Source) ? Visibility.Visible : Visibility.Collapsed;
    public string? OpenToolTip => Item.Source is null ? null : SourceOpener.Describe(Item.Source);

    public string? SyncError => Item.SyncError;
    public string SyncWarning => "⚠ Not synced to Todoist (hover for details)";
    public Visibility SyncWarningVisibility => Item.SyncError is null ? Visibility.Collapsed : Visibility.Visible;

    public override string ToString() => Text;
}
