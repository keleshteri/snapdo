namespace SnapDo.Core.ClickUp;

public sealed record ClickUpPushResult(int Sent, int Failed, int Dropped, string? LastError)
{
    public static readonly ClickUpPushResult None = new(0, 0, 0, null);
}

/// <summary>
/// SnapDo → ClickUp: sends the changes queued in the outbox (done/undone, name, due date) to the account each task
/// came from. Deleting a task in SnapDo is never sent. Failed sends are retried later with growing gaps.
/// </summary>
public sealed class ClickUpPusher(TaskStore store)
{
    private static readonly TimeSpan[] RetryAfter =
    [
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(6),
    ];

    /// <summary>After this many failures in a row a change is given up (and logged by the caller).</summary>
    public const int MaxAttempts = 20;

    /// <param name="accounts">The connected accounts.</param>
    /// <param name="clientFor">A client for an account, or null if its token can't be read.</param>
    public async Task<ClickUpPushResult> PushAsync(IReadOnlyList<ClickUpAccount> accounts,
        Func<ClickUpAccount, ClickUpClient?> clientFor, DateTimeOffset now, CancellationToken ct = default)
    {
        var entries = store.GetClickUpOutbox(now);
        if (entries.Count == 0)
        {
            return ClickUpPushResult.None;
        }
        var clients = new Dictionary<string, ClickUpClient?>();
        var statuses = new Dictionary<string, IReadOnlyList<ClickUpStatus>>();
        int sent = 0, failed = 0, dropped = 0;
        string? lastError = null;
        try
        {
            ClickUpClient? Client(ClickUpAccount a) =>
                clients.TryGetValue(a.Id, out var c) ? c : clients[a.Id] = clientFor(a);

            foreach (var entry in entries)
            {
                var task = store.FindByExternalKey(entry.Key);
                var taskId = entry.Key["clickup:".Length..];
                if (task is null || entry.Fields == ClickUpFields.None)
                {
                    store.DropClickUpPush(entry.Key); // Deleted in SnapDo: never sent.
                    dropped++;
                    continue;
                }
                try
                {
                    var (account, listId) = await FindAccountAsync(entry.Key, taskId, accounts, Client, ct);
                    if (account is null)
                    {
                        throw new ClickUpException("None of your ClickUp accounts can see this task any more.") { NotFound = true };
                    }
                    if (!account.WriteBack)
                    {
                        store.DropClickUpPush(entry.Key);
                        dropped++;
                        continue;
                    }
                    var client = Client(account) ?? throw new ClickUpException("The saved token can't be read on this PC.");
                    var update = await BuildUpdateAsync(entry.Fields, task, taskId, listId, client, statuses, ct);
                    if (!update.IsEmpty)
                    {
                        var result = await client.UpdateTaskAsync(taskId, update, ct);
                        store.SetClickUpLink(entry.Key, account.Id, result.ListId);
                    }
                    store.ClickUpPushSucceeded(entry);
                    sent++;
                }
                catch (ClickUpException ex) when (ex.NotFound || entry.Attempts + 1 >= MaxAttempts)
                {
                    store.DropClickUpPush(entry.Key);
                    dropped++;
                    lastError = ex.Message;
                }
                catch (ClickUpException ex)
                {
                    store.ClickUpPushFailed(entry, ex.Message, now + RetryAfter[Math.Min(entry.Attempts, RetryAfter.Length - 1)]);
                    failed++;
                    lastError = ex.Message;
                    if (ex.RateLimited)
                    {
                        break; // The rest waits for the next run.
                    }
                }
            }
        }
        finally
        {
            foreach (var client in clients.Values)
            {
                client?.Dispose();
            }
        }
        return new ClickUpPushResult(sent, failed, dropped, lastError);
    }

    /// <summary>The account a task belongs to: from its link, else the first account that can see it.</summary>
    private async Task<(ClickUpAccount? Account, string? ListId)> FindAccountAsync(string key, string taskId,
        IReadOnlyList<ClickUpAccount> accounts, Func<ClickUpAccount, ClickUpClient?> client, CancellationToken ct)
    {
        if (store.GetClickUpLink(key) is { } link && accounts.FirstOrDefault(a => a.Id == link.AccountId) is { } linked)
        {
            return (linked, link.ListId);
        }
        // Added before SnapDo remembered accounts (0.12): ask each account.
        foreach (var account in accounts)
        {
            if (client(account) is not { } c)
            {
                continue;
            }
            try
            {
                var remote = await c.GetTaskAsync(taskId, ct);
                store.SetClickUpLink(key, account.Id, remote.ListId);
                return (account, remote.ListId);
            }
            catch (ClickUpException ex) when (ex.NotFound || ex.Unauthorized)
            {
                // Not this account's.
            }
        }
        return (null, null);
    }

    private static async Task<ClickUpTaskUpdate> BuildUpdateAsync(ClickUpFields fields, TaskItem task, string taskId, string? listId,
        ClickUpClient client, Dictionary<string, IReadOnlyList<ClickUpStatus>> statusCache, CancellationToken ct)
    {
        var update = new ClickUpTaskUpdate();
        if (fields.HasFlag(ClickUpFields.Name))
        {
            update = update with { Name = task.Text };
        }
        if (fields.HasFlag(ClickUpFields.Due))
        {
            update = task.Due is { } due
                ? update with { Due = ToClickUpDue(due), DueHasTime = due.HasTime }
                : update with { ClearDue = true };
        }
        if (fields.HasFlag(ClickUpFields.Done))
        {
            listId ??= (await client.GetTaskAsync(taskId, ct)).ListId;
            if (listId is null)
            {
                throw new ClickUpException("ClickUp didn't say which list this task is in.");
            }
            if (!statusCache.TryGetValue(listId, out var statuses))
            {
                statuses = statusCache[listId] = await client.GetListStatusesAsync(listId, ct);
            }
            var status = PickStatus(statuses, task.IsDone)
                         ?? throw new ClickUpException(task.IsDone
                             ? "This task's list has no closed status to move it to."
                             : "This task's list has no open status to move it back to.");
            update = update with { Status = status.Name };
        }
        return update;
    }

    /// <summary>
    /// Done: the list's "closed" status (what ClickUp's own tick uses), else its last "done" one. Not done: the first
    /// "open" status (usually "to do"), else the first status that isn't closed.
    /// </summary>
    public static ClickUpStatus? PickStatus(IReadOnlyList<ClickUpStatus> statuses, bool done) =>
        done
            ? statuses.FirstOrDefault(s => s.Type == "closed") ?? statuses.LastOrDefault(s => s.Type == "done")
            : statuses.FirstOrDefault(s => s.Type == "open") ?? statuses.FirstOrDefault(s => !s.IsClosed);

    /// <summary>A date without a time goes to ClickUp as 04:00 local, as ClickUp itself does.</summary>
    public static DateTimeOffset ToClickUpDue(TaskDue due)
    {
        if (due.HasTime)
        {
            return due.At;
        }
        var local = due.Date.AddHours(4);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }
}
