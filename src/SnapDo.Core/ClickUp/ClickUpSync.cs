namespace SnapDo.Core.ClickUp;

public sealed record ClickUpSyncResult(IReadOnlyList<TaskItem> Created, IReadOnlyList<TaskItem> Updated, int Seen);

/// <summary>
/// ClickUp → SnapDo: tasks assigned to you become SnapDo tasks, matched by ClickUp task id, and later changes
/// (name, due date, done, reopened) update them. Changes made in SnapDo that are still waiting to be sent
/// (<see cref="ClickUpPusher"/>) win over what ClickUp says. A ClickUp task deleted in SnapDo isn't brought back.
/// </summary>
public sealed class ClickUpSync(TaskStore store)
{
    /// <summary>Changes made just before the last sync are fetched again, in case clocks differ.</summary>
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(10);

    public static string KeyFor(string taskId) => $"clickup:{taskId}";

    /// <summary>Syncs every workspace of an account and returns the account with its new sync time.</summary>
    public async Task<(ClickUpAccount Account, ClickUpSyncResult Result)> SyncAsync(ClickUpAccount account, ClickUpClient client,
        DateTimeOffset now, CancellationToken ct = default)
    {
        // The workspace list can change (joined or left one), so read it each time.
        var workspaces = await client.GetWorkspacesAsync(ct);
        var firstSync = account.LastSyncAt is null;
        var created = new List<TaskItem>();
        var updated = new List<TaskItem>();
        var seen = 0;
        foreach (var workspace in workspaces)
        {
            // First sync: open tasks only. Later: everything changed since, including tasks just closed.
            var tasks = await client.GetAssignedTasksAsync(workspace.Id, account.UserId,
                firstSync ? null : account.LastSyncAt - Overlap, includeClosed: !firstSync, ct);
            seen += tasks.Count;
            var (c, u) = Apply(tasks, workspace, account);
            created.AddRange(c);
            updated.AddRange(u);
        }
        return (account with { Workspaces = workspaces, LastSyncAt = now, LastError = null },
            new ClickUpSyncResult(created, updated, seen));
    }

    /// <summary>Creates or updates SnapDo tasks for these ClickUp tasks.</summary>
    /// <param name="account">The account they came from: remembered so changes can be sent back to it.</param>
    public (List<TaskItem> Created, List<TaskItem> Updated) Apply(IEnumerable<ClickUpTask> tasks, ClickUpWorkspace workspace,
        ClickUpAccount? account = null)
    {
        var created = new List<TaskItem>();
        var updated = new List<TaskItem>();
        foreach (var task in tasks)
        {
            var key = KeyFor(task.Id);
            var text = TaskText.Normalize(task.Name);
            if (text.Length == 0 || store.IsExternalKeyIgnored(key))
            {
                continue;
            }
            var source = new TaskSource("ClickUp", "clickup", null,
                task.ListName is null ? workspace.Name : $"{task.ListName} ({workspace.Name})", SafeUrl(task.Url));
            if (account is not null)
            {
                store.SetClickUpLink(key, account.Id, task.ListId);
            }

            if (store.FindByExternalKey(key) is not { } existing)
            {
                if (task.IsClosed)
                {
                    continue; // Finished before SnapDo knew about it.
                }
                created.Add(store.Add(text, source, key, DueFor(task, remind: false)));
                continue;
            }

            // What you changed in SnapDo and hasn't reached ClickUp yet stays as you set it.
            var pending = store.PendingClickUpFields(key);
            var changed = false;
            if (existing.Text != text && !pending.HasFlag(ClickUpFields.Name))
            {
                store.UpdateText(existing.Id, text, ChangeOrigin.Sync);
                changed = true;
            }
            // Keep the user's "Remind me" choice when the date moves.
            var due = DueFor(task, remind: existing.Due?.Remind ?? false);
            if (due != existing.Due && !pending.HasFlag(ClickUpFields.Due))
            {
                store.SetDue(existing.Id, due, ChangeOrigin.Sync);
                changed = true;
            }
            if (!pending.HasFlag(ClickUpFields.Done))
            {
                if (task.IsClosed && !existing.IsDone)
                {
                    store.SetDone(existing.Id, true, ChangeOrigin.Sync);
                    changed = true;
                }
                else if (!task.IsClosed && existing.IsDone && ReopenedInClickUp(task, existing, account))
                {
                    store.SetDone(existing.Id, false, ChangeOrigin.Sync);
                    changed = true;
                }
            }
            if (existing.Source != source)
            {
                store.SetSource(existing.Id, source);
                changed = true;
            }
            if (changed)
            {
                updated.Add(store.Get(existing.Id)!);
            }
        }
        return (created, updated);
    }

    /// <summary>
    /// Open in ClickUp but done here: reopen only if the account is two-way (otherwise ticking off in SnapDo is
    /// SnapDo's own business) and the ClickUp task changed after you ticked it off.
    /// </summary>
    private static bool ReopenedInClickUp(ClickUpTask task, TaskItem existing, ClickUpAccount? account) =>
        account?.WriteBack == true && task.UpdatedAt is { } updated && existing.CompletedAt is { } completed && updated > completed;

    private static TaskDue? DueFor(ClickUpTask task, bool remind)
    {
        if (task.Due is not { } due)
        {
            return null;
        }
        var local = due.ToLocalTime();
        return task.DueHasTime ? TaskDue.OnDateTime(local.DateTime, remind) : TaskDue.OnDate(local.Date, remind);
    }

    private static string? SafeUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.AbsoluteUri : null;
}
