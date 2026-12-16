using System.Windows;
using System.Windows.Media;
using SnapDo.App.Capture;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>What the task list binds to: a task plus display helpers.</summary>
public sealed class TaskRow
{
    public TaskRow(TaskItem item)
    {
        Item = item;
        Tag = SourceTag.For(item.Source);

        // A web app inside a browser shows its own badge ("C" for ClickUp), not the browser's icon.
        var isWebApp = SourceContext.GetBrowserKind(item.Source?.ProcessName) != SourceContext.BrowserKind.None
                       && Tag.Key != SourceTag.BrowserKey;
        Icon = item.Source is null || isWebApp ? null : AppIcons.For(item.Source);
    }

    public TaskItem Item { get; }

    /// <summary>Where the task came from, e.g. slack / Slack.</summary>
    public SourceTag Tag { get; }

    public long Id => Item.Id;
    public string Text => Item.Text;
    public bool IsDone => Item.IsDone;

    public string? SourceLabel => Item.Source?.Label;
    public Visibility SourceVisibility => Item.Source is null ? Visibility.Collapsed : Visibility.Visible;

    public ImageSource? Icon { get; }
    public Visibility IconVisibility => Icon is null ? Visibility.Collapsed : Visibility.Visible;

    public string BadgeLetter => Tag.DisplayName.Length > 0 ? char.ToUpperInvariant(Tag.DisplayName[0]).ToString() : "?";
    public Brush BadgeBrush => AppIcons.BadgeBrush(Tag.Key);
    public Visibility BadgeVisibility => Icon is null && Item.Source is not null ? Visibility.Visible : Visibility.Collapsed;
    public string SourceToolTip => Tag.DisplayName;

    public Visibility OpenVisibility => SourceOpener.CanOpen(Item.Source) ? Visibility.Visible : Visibility.Collapsed;
    public string? OpenToolTip => Item.Source is null ? null : SourceOpener.Describe(Item.Source);

    public string? SyncError => Item.SyncError;
    public string SyncWarning => "⚠ Not synced to Todoist (hover for details)";
    public Visibility SyncWarningVisibility => Item.SyncError is null ? Visibility.Collapsed : Visibility.Visible;

    public override string ToString() => Text;
}
