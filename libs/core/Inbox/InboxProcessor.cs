using System.Security.Cryptography;
using System.Text;

namespace SnapDo.Core.Inbox;

/// <summary>What one round of new notifications did.</summary>
public sealed record InboxResult(int Collected, IReadOnlyList<TaskItem> Created, IReadOnlyList<TaskItem> Updated)
{
    public static readonly InboxResult None = new(0, [], []);
}

/// <summary>
/// Turns notifications into Inbox items and, for apps set to do so, into tasks. A notification for a thread that
/// already has a task (same Slack thread, same text from the same app) updates that task instead of adding one.
/// </summary>
public sealed class InboxProcessor(TaskStore store, InboxRules rules)
{
    /// <summary>Builds the Inbox item for a notification; null if it has no text or comes from SnapDo.</summary>
    /// <param name="displayName">Windows' name for the app, if known.</param>
    public static InboxItem? ToItem(RawNotification raw, string? displayName = null)
    {
        if (NotificationApp.IsSnapDo(raw.AppId) || ToastContent.Parse(raw.Xml) is not { } toast)
        {
            return null;
        }
        var app = NotificationApp.FromAppId(raw.AppId, displayName);
        string? link = null;
        string? context = toast.HeaderTitle ?? toast.Attribution;
        string threadKey;

        if (app.Key == "slack" && SlackLink.Parse(toast.Launch, toast.HeaderId) is { } slack)
        {
            link = slack.Uri;
            threadKey = slack.ThreadKey;
        }
        else
        {
            if (Uri.TryCreate(toast.Launch, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            {
                link = uri.AbsoluteUri;
            }
            // Same app, same words: the same thing notified twice.
            threadKey = $"{app.Key}:{Hash(toast.Title + "\n" + toast.Body)}";
        }

        return new InboxItem(0, raw.SourceKey, app.Key, app.DisplayName, Trim(toast.Title, 300), Trim(toast.Body, 2000),
            context is null ? null : Trim(context, 200), link, threadKey, raw.ArrivedAt);
    }

    /// <summary>Handles new notifications (oldest first).</summary>
    public InboxResult Process(IEnumerable<RawNotification> notifications, Func<string, string?>? displayNames = null)
    {
        var collected = 0;
        var created = new List<TaskItem>();
        var updated = new List<TaskItem>();
        foreach (var raw in notifications)
        {
            if (ToItem(raw, displayNames?.Invoke(raw.AppId)) is not { } item)
            {
                continue;
            }
            var mode = rules.ModeFor(NotificationApp.FromAppId(raw.AppId, displayNames?.Invoke(raw.AppId)));
            if (mode == InboxMode.Off || store.AddInboxItem(item) is not { } stored)
            {
                continue;
            }
            collected++;
            if (mode == InboxMode.AutoTask && MakeTask(stored) is { } outcome)
            {
                (outcome.Created ? created : updated).Add(outcome.Task);
            }
        }
        return new InboxResult(collected, created, updated);
    }

    /// <summary>The result of <see cref="MakeTask"/>.</summary>
    public sealed record TaskOutcome(TaskItem Task, bool Created);

    /// <summary>
    /// Turns an Inbox item into a task, or updates the task already made for its thread (newest text; a done task
    /// stays done). Returns null if the user deleted that thread's task, so it isn't brought back.
    /// </summary>
    public TaskOutcome? MakeTask(InboxItem item)
    {
        var key = item.ThreadKey;
        var text = TaskText.Normalize(item.TaskText);
        if (text.Length == 0)
        {
            return null;
        }
        var source = new TaskSource(item.AppName, ProcessFor(item.AppKey), null,
            item.Context ?? item.Title, item.Link);

        if (store.FindByExternalKey(key) is { } existing)
        {
            if (existing.Text != text)
            {
                store.UpdateText(existing.Id, text);
            }
            store.SetInboxStatus(item.Id, InboxStatus.Tasked, existing.Id);
            return new TaskOutcome(store.Get(existing.Id)!, Created: false);
        }
        if (store.IsExternalKeyIgnored(key))
        {
            store.SetInboxStatus(item.Id, InboxStatus.Dismissed);
            return null;
        }
        var task = store.Add(text, source, key, null);
        store.SetInboxStatus(item.Id, InboxStatus.Tasked, task.Id);
        return new TaskOutcome(task, Created: true);
    }

    /// <summary>The process name the task's source uses, so icons, filters and Open work as for captured tasks.</summary>
    private static string ProcessFor(string appKey) => appKey switch
    {
        "teams" => "ms-teams",
        "outlook" => "olk",
        "edge" => "msedge",
        _ => appKey,
    };

    private static string Hash(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16].ToLowerInvariant();

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
}
