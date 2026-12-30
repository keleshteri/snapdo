using System.Windows;
using System.Windows.Media;
using SnapDo.App.Capture;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>What the task list binds to: a task plus display helpers.</summary>
public sealed class TaskRow
{
    private static readonly Brush OverdueBrush = Frozen(Color.FromRgb(0xDC, 0x26, 0x26));
    private static readonly Brush TodayBrush = Frozen(Color.FromRgb(0xD9, 0x77, 0x06));
    private static readonly Brush LaterBrush = Frozen(Color.FromRgb(0x25, 0x63, 0xEB));

    public TaskRow(TaskItem item, DateTimeOffset now)
    {
        Item = item;
        Tag = SourceTag.For(item.Source);

        // A web app inside a browser shows its own badge ("C" for ClickUp), not the browser's icon.
        var isWebApp = SourceContext.GetBrowserKind(item.Source?.ProcessName) != SourceContext.BrowserKind.None
                       && Tag.Key != SourceTag.BrowserKey;
        Icon = item.Source is null || isWebApp ? null : AppIcons.For(item.Source);

        if (item.Due is { } due)
        {
            DueLabel = (due.Remind ? "🔔 " : string.Empty) + due.Describe(now);
            DueBrush = item.IsDone ? Brushes.Gray
                : due.IsOverdue(now) ? OverdueBrush
                : due.Date == now.ToLocalTime().Date ? TodayBrush
                : LaterBrush;
            DueToolTip = due.IsOverdue(now) && !item.IsDone ? "Overdue" : due.Remind ? $"Reminder: {due.ReminderAt!.Value.ToLocalTime():g}" : "Due";
        }
    }

    public TaskItem Item { get; }

    /// <summary>Where the task came from, e.g. slack / Slack.</summary>
    public SourceTag Tag { get; }

    public long Id => Item.Id;
    public string Text => Item.Text;
    public bool IsDone => Item.IsDone;
    public TextDecorationCollection? TextDecorations => Item.IsDone ? System.Windows.TextDecorations.Strikethrough : null;
    public double TextOpacity => Item.IsDone ? 0.6 : 1.0;

    public string? SourceLabel => Item.Source?.Label;
    public Visibility SourceVisibility => Item.Source is null ? Visibility.Collapsed : Visibility.Visible;

    public string? DueLabel { get; }
    public Brush? DueBrush { get; }
    public string? DueToolTip { get; }
    public Visibility DueVisibility => DueLabel is null ? Visibility.Collapsed : Visibility.Visible;

    public ImageSource? Icon { get; }
    public Visibility IconVisibility => Icon is null ? Visibility.Collapsed : Visibility.Visible;

    public string BadgeLetter => Tag.DisplayName.Length > 0 ? char.ToUpperInvariant(Tag.DisplayName[0]).ToString() : "?";
    public Brush BadgeBrush => AppIcons.BadgeBrush(Tag.Key);
    public Visibility BadgeVisibility => Icon is null && Item.Source is not null ? Visibility.Visible : Visibility.Collapsed;
    public string SourceToolTip => Tag.DisplayName;

    public Visibility OpenVisibility => SourceOpener.CanOpen(Item.Source) ? Visibility.Visible : Visibility.Collapsed;
    public string? OpenToolTip => Item.Source is null ? null : SourceOpener.Describe(Item.Source);

    public override string ToString() => Text;

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
