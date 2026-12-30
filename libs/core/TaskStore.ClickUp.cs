using Microsoft.Data.Sqlite;

namespace SnapDo.Core;

/// <summary>Who made a change to a task.</summary>
public enum ChangeOrigin
{
    /// <summary>The user, in SnapDo. Sent back to ClickUp if the task mirrors one.</summary>
    User,

    /// <summary>A sync applying what another service says. Never sent back.</summary>
    Sync,
}

/// <summary>What changed in SnapDo and still has to be sent to ClickUp.</summary>
[Flags]
public enum ClickUpFields
{
    None = 0,
    Done = 1,
    Name = 2,
    Due = 4,
}

/// <summary>A ClickUp task with changes to send.</summary>
/// <param name="Version">Bumped by every new change, so a push only clears what it actually sent.</param>
public sealed record ClickUpOutboxEntry(string Key, ClickUpFields Fields, long Version, int Attempts, string? LastError);

/// <summary>Which account (and list) a ClickUp task came from.</summary>
public sealed record ClickUpLink(string Key, string AccountId, string? ListId);

/// <summary>Two-way ClickUp: links and the outbox of changes to send (schema v9).</summary>
public sealed partial class TaskStore
{
    /// <summary>Raised after a change was queued for ClickUp (on the thread that made it).</summary>
    public event EventHandler? ClickUpChangeQueued;

    private void QueueForClickUp(SqliteConnection conn, TaskItem task, ClickUpFields fields)
    {
        if (task.ExternalKey is not { } key || !key.StartsWith("clickup:", StringComparison.Ordinal))
        {
            return;
        }
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO clickup_outbox (key, fields, queued_at) VALUES ($key, $fields, $now)
            ON CONFLICT(key) DO UPDATE SET fields = fields | excluded.fields, version = version + 1,
                                           attempts = 0, next_try_at = NULL, last_error = NULL;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$fields", (int)fields);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
        ClickUpChangeQueued?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Changes ready to send now (not waiting to retry), oldest first.</summary>
    public IReadOnlyList<ClickUpOutboxEntry> GetClickUpOutbox(DateTimeOffset now) =>
        ReadOutbox("WHERE next_try_at IS NULL OR next_try_at <= $now ORDER BY queued_at", now);

    /// <summary>Every change not yet sent, including those waiting to retry.</summary>
    public IReadOnlyList<ClickUpOutboxEntry> GetAllClickUpOutbox() => ReadOutbox("ORDER BY queued_at", null);

    /// <summary>The fields of a task still waiting to be sent, so a sync doesn't overwrite them.</summary>
    public ClickUpFields PendingClickUpFields(string key)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT fields FROM clickup_outbox WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() is long fields ? (ClickUpFields)fields : ClickUpFields.None;
    }

    /// <summary>The change was sent. Removed unless something changed again meanwhile.</summary>
    public void ClickUpPushSucceeded(ClickUpOutboxEntry entry) =>
        ExecuteOutbox("DELETE FROM clickup_outbox WHERE key = $key AND version = $version;", entry.Key, entry.Version);

    /// <summary>The change couldn't be sent; tried again at <paramref name="retryAt"/>.</summary>
    public void ClickUpPushFailed(ClickUpOutboxEntry entry, string error, DateTimeOffset retryAt)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE clickup_outbox SET attempts = attempts + 1, next_try_at = $retry, last_error = $error
            WHERE key = $key AND version = $version;
            """;
        cmd.Parameters.AddWithValue("$key", entry.Key);
        cmd.Parameters.AddWithValue("$version", entry.Version);
        cmd.Parameters.AddWithValue("$retry", retryAt.ToUniversalTime().ToString("O"));
        cmd.Parameters.AddWithValue("$error", error);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Gives up on a change (the task is gone, or sending is off for its account).</summary>
    public void DropClickUpPush(string key) =>
        ExecuteOutbox("DELETE FROM clickup_outbox WHERE key = $key;", key, null);

    public void SetClickUpLink(string key, string accountId, string? listId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO clickup_link (key, account_id, list_id) VALUES ($key, $account, $list)
            ON CONFLICT(key) DO UPDATE SET account_id = excluded.account_id,
                                           list_id = COALESCE(excluded.list_id, list_id);
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$account", accountId);
        cmd.Parameters.AddWithValue("$list", (object?)listId ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public ClickUpLink? GetClickUpLink(string key)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT account_id, list_id FROM clickup_link WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? new ClickUpLink(key, reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)) : null;
    }

    /// <summary>Drops the unsent changes of an account's tasks (sending was turned off).</summary>
    public void DropClickUpPushesFor(string accountId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM clickup_outbox WHERE key IN (SELECT key FROM clickup_link WHERE account_id = $account);";
        cmd.Parameters.AddWithValue("$account", accountId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Forgets an account's links and unsent changes (the account was removed).</summary>
    public void ForgetClickUpAccount(string accountId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM clickup_outbox WHERE key IN (SELECT key FROM clickup_link WHERE account_id = $account);
            DELETE FROM clickup_link WHERE account_id = $account;
            """;
        cmd.Parameters.AddWithValue("$account", accountId);
        cmd.ExecuteNonQuery();
    }

    private IReadOnlyList<ClickUpOutboxEntry> ReadOutbox(string where, DateTimeOffset? now)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT key, fields, version, attempts, last_error FROM clickup_outbox {where};";
        if (now is { } n)
        {
            cmd.Parameters.AddWithValue("$now", n.ToUniversalTime().ToString("O"));
        }
        using var reader = cmd.ExecuteReader();
        var list = new List<ClickUpOutboxEntry>();
        while (reader.Read())
        {
            list.Add(new ClickUpOutboxEntry(reader.GetString(0), (ClickUpFields)reader.GetInt64(1), reader.GetInt64(2),
                reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
        }
        return list;
    }

    private void ExecuteOutbox(string sql, string key, long? version)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$key", key);
        if (version is { } v)
        {
            cmd.Parameters.AddWithValue("$version", v);
        }
        cmd.ExecuteNonQuery();
    }
}
