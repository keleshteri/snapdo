namespace SnapDo.Core.Inbox;

public enum InboxStatus
{
    New = 0,
    Dismissed = 1,

    /// <summary>Turned into a task, or used to update one (see <see cref="InboxItem.TaskId"/>).</summary>
    Tasked = 2,
}

/// <summary>A notification kept in the Inbox.</summary>
/// <param name="SourceKey">Identifies the Windows notification, so it's only added once.</param>
/// <param name="Context">Extra place info, e.g. the Slack workspace or channel.</param>
/// <param name="Link">Where Open goes: a slack:// link or a web page.</param>
/// <param name="ThreadKey">Notifications with the same key belong to the same task (e.g. one Slack thread).</param>
public sealed record InboxItem(
    long Id,
    string SourceKey,
    string AppKey,
    string AppName,
    string Title,
    string Body,
    string? Context,
    string? Link,
    string ThreadKey,
    DateTimeOffset ArrivedAt,
    InboxStatus Status = InboxStatus.New,
    long? TaskId = null)
{
    /// <summary>The task text for this notification: "Sam Lee: can you review the PR?".</summary>
    public string TaskText
    {
        get
        {
            var body = Body.Trim();
            var title = Title.Trim();
            if (body.Length == 0)
            {
                return title;
            }
            return title.Length == 0 || body.StartsWith(title, StringComparison.CurrentCultureIgnoreCase)
                ? body
                : $"{title}: {body}";
        }
    }
}
