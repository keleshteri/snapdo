using System.Globalization;
using SnapDo.Core.Inbox;

namespace SnapDo.Core;

/// <summary>The notification Inbox (schema v8).</summary>
public sealed partial class TaskStore
{
    private const string InboxColumns = """
        SELECT id, source_key, app_key, app_name, title, body, context, link, thread_key, arrived_at, status, task_id
        FROM inbox
        """;

    /// <summary>Adds a notification unless one with the same source key is already there.</summary>
    /// <returns>The stored item, or null if it was already in the Inbox.</returns>
    public InboxItem? AddInboxItem(InboxItem item)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO inbox (source_key, app_key, app_name, title, body, context, link, thread_key, arrived_at, status, task_id)
            VALUES ($source, $appKey, $appName, $title, $body, $context, $link, $thread, $arrived, $status, $task);
            SELECT CASE WHEN changes() > 0 THEN last_insert_rowid() ELSE NULL END;
            """;
        cmd.Parameters.AddWithValue("$source", item.SourceKey);
        cmd.Parameters.AddWithValue("$appKey", item.AppKey);
        cmd.Parameters.AddWithValue("$appName", item.AppName);
        cmd.Parameters.AddWithValue("$title", item.Title);
        cmd.Parameters.AddWithValue("$body", item.Body);
        cmd.Parameters.AddWithValue("$context", (object?)item.Context ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$link", (object?)item.Link ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$thread", item.ThreadKey);
        cmd.Parameters.AddWithValue("$arrived", Utc(item.ArrivedAt));
        cmd.Parameters.AddWithValue("$status", (int)item.Status);
        cmd.Parameters.AddWithValue("$task", (object?)item.TaskId ?? DBNull.Value);
        return cmd.ExecuteScalar() is long id ? item with { Id = id } : null;
    }

    /// <summary>Inbox items, newest first. Dismissed ones only when asked for.</summary>
    public IReadOnlyList<InboxItem> GetInbox(bool includeDismissed = false) =>
        QueryInbox($"{InboxColumns} {(includeDismissed ? string.Empty : "WHERE status <> 1")} ORDER BY arrived_at DESC, id DESC;");

    public InboxItem? GetInboxItem(long id) => QueryInbox($"{InboxColumns} WHERE id = $id;", ("$id", id)).FirstOrDefault();

    public int CountNewInboxItems()
    {
        using var conn = Open();
        return Convert.ToInt32(Scalar(conn, "SELECT COUNT(*) FROM inbox WHERE status = 0;"), CultureInfo.InvariantCulture);
    }

    public void SetInboxStatus(long id, InboxStatus status, long? taskId = null)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE inbox SET status = $status, task_id = COALESCE($task, task_id) WHERE id = $id;";
        cmd.Parameters.AddWithValue("$status", (int)status);
        cmd.Parameters.AddWithValue("$task", (object?)taskId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Dismisses every new item ("Dismiss all").</summary>
    public int DismissAllInbox()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE inbox SET status = 1 WHERE status = 0;";
        return cmd.ExecuteNonQuery();
    }

    /// <summary>Removes Inbox items that arrived before <paramref name="before"/>.</summary>
    public int PurgeInbox(DateTimeOffset before)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM inbox WHERE arrived_at < $before;";
        cmd.Parameters.AddWithValue("$before", Utc(before));
        return cmd.ExecuteNonQuery();
    }

    /// <summary>Removes the whole Inbox (when it is turned off).</summary>
    public void ClearInbox()
    {
        using var conn = Open();
        Execute(conn, "DELETE FROM inbox;");
    }

    private IReadOnlyList<InboxItem> QueryInbox(string sql, params (string Name, object Value)[] parameters)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }
        var items = new List<InboxItem>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            items.Add(new InboxItem(
                r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                NullableString(r, 6), NullableString(r, 7), r.GetString(8), ParseDate(r.GetString(9)),
                (InboxStatus)r.GetInt64(10), r.IsDBNull(11) ? null : r.GetInt64(11)));
        }
        return items;
    }
}
