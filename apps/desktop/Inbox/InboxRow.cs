using System.Windows;
using System.Windows.Media;
using SnapDo.Core.Inbox;

namespace SnapDo.App.Inbox;

/// <summary>What an Inbox list row binds to.</summary>
public sealed class InboxRow(InboxItem item, DateTimeOffset now)
{
    public InboxItem Item { get; } = item;

    public string Title => Item.Title;
    public string Body => Item.Body;
    public Visibility BodyVisibility => Item.Body.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public string Meta
    {
        get
        {
            var parts = new List<string> { Item.AppName };
            if (!string.IsNullOrWhiteSpace(Item.Context))
            {
                parts.Add(Item.Context!);
            }
            parts.Add(Ago(now - Item.ArrivedAt));
            if (Item.Status == InboxStatus.Tasked)
            {
                parts.Add("✓ in your tasks");
            }
            return string.Join("  ·  ", parts);
        }
    }

    public string BadgeLetter => Item.AppName.Length > 0 ? char.ToUpperInvariant(Item.AppName[0]).ToString() : "?";
    public Brush BadgeBrush => AppIcons.BadgeBrush(Item.AppKey);
    public double RowOpacity => Item.Status == InboxStatus.Tasked ? 0.6 : 1.0;

    public Visibility MakeTaskVisibility => Item.Status == InboxStatus.New ? Visibility.Visible : Visibility.Collapsed;
    public Visibility OpenVisibility => Item.Link is null ? Visibility.Collapsed : Visibility.Visible;
    public string OpenToolTip => Item.Link?.StartsWith("slack:", StringComparison.Ordinal) == true ? "Open the message in Slack" : $"Open {Item.Link}";

    private static string Ago(TimeSpan age) => age.TotalMinutes switch
    {
        < 1 => "just now",
        < 60 => $"{(int)age.TotalMinutes} min ago",
        < 60 * 24 => $"{(int)age.TotalHours} h ago",
        _ => $"{(int)age.TotalDays} d ago",
    };
}
