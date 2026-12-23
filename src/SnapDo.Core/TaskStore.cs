using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SnapDo.Core;

/// <summary>
/// SQLite-backed storage for tasks. The schema version is tracked with
/// PRAGMA user_version so later versions (source app / URL, sync) can migrate.
/// </summary>
public sealed class TaskStore
{
    public const int SchemaVersion = 5;

    private readonly string _connectionString;

    public TaskStore(string databasePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();
    }

    /// <summary>Creates or migrates the database schema.</summary>
    public void Initialize()
    {
        using var conn = Open();
        var version = Convert.ToInt32(Scalar(conn, "PRAGMA user_version;"), CultureInfo.InvariantCulture);

        if (version < 1)
        {
            Execute(conn, """
                CREATE TABLE IF NOT EXISTS tasks (
                    id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    text         TEXT    NOT NULL,
                    created_at   TEXT    NOT NULL,
                    is_done      INTEGER NOT NULL DEFAULT 0,
                    completed_at TEXT    NULL
                );
                PRAGMA user_version = 1;
                """);
        }

        if (version < 2)
        {
            // v2: where the task was captured. Existing tasks keep NULL (no source).
            using var tx = conn.BeginTransaction();
            Execute(conn, """
                ALTER TABLE tasks ADD COLUMN source_app     TEXT NULL;
                ALTER TABLE tasks ADD COLUMN source_process TEXT NULL;
                ALTER TABLE tasks ADD COLUMN source_exe     TEXT NULL;
                ALTER TABLE tasks ADD COLUMN source_title   TEXT NULL;
                ALTER TABLE tasks ADD COLUMN source_url     TEXT NULL;
                PRAGMA user_version = 2;
                """, tx);
            tx.Commit();
        }

        if (version < 3)
        {
            // v3: sync to an online service, plus key/value settings.
            using var tx = conn.BeginTransaction();
            Execute(conn, """
                ALTER TABLE tasks ADD COLUMN remote_id   TEXT    NULL;
                ALTER TABLE tasks ADD COLUMN remote_done INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE tasks ADD COLUMN sync_error  TEXT    NULL;
                CREATE TABLE IF NOT EXISTS settings (
                    key   TEXT PRIMARY KEY,
                    value TEXT NULL
                );
                PRAGMA user_version = 3;
                """, tx);
            tx.Commit();
        }

        if (version < 4)
        {
            // v4: editing and deleting. A deleted task that is linked to the online service stays
            // (hidden) until sync deletes the online copy; text_dirty marks an edit not yet pushed.
            using var tx = conn.BeginTransaction();
            Execute(conn, """
                ALTER TABLE tasks ADD COLUMN is_deleted INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE tasks ADD COLUMN text_dirty INTEGER NOT NULL DEFAULT 0;
                PRAGMA user_version = 4;
                """, tx);
            tx.Commit();
        }

        if (version < 5)
        {
            // v5: two-way sync. create_key makes a retried create safe: the service ignores a repeat.
            using var tx = conn.BeginTransaction();
            Execute(conn, """
                ALTER TABLE tasks ADD COLUMN create_key TEXT NULL;
                PRAGMA user_version = 5;
                """, tx);
            tx.Commit();
        }
    }

    public int GetSchemaVersion()
    {
        using var conn = Open();
        return Convert.ToInt32(Scalar(conn, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
    }

    public TaskItem Add(string text, TaskSource? source = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var created = DateTimeOffset.UtcNow;
        if (source is { IsEmpty: true })
        {
            source = null;
        }

        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tasks (text, created_at, source_app, source_process, source_exe, source_title, source_url)
            VALUES ($text, $created, $app, $process, $exe, $title, $url);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$text", text.Trim());
        cmd.Parameters.AddWithValue("$created", created.ToString("O"));
        cmd.Parameters.AddWithValue("$app", (object?)source?.AppName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$process", (object?)source?.ProcessName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$exe", (object?)source?.ExePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$title", (object?)source?.WindowTitle ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$url", (object?)source?.Url ?? DBNull.Value);
        var id = (long)cmd.ExecuteScalar()!;

        return new TaskItem(id, text.Trim(), created, false, null, source);
    }

    public IReadOnlyList<TaskItem> GetAll()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, text, created_at, is_done, completed_at,
                   source_app, source_process, source_exe, source_title, source_url,
                   remote_id, remote_done, sync_error, text_dirty, create_key
            FROM tasks
            WHERE is_deleted = 0
            ORDER BY is_done ASC, created_at DESC;
            """;

        var items = new List<TaskItem>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var source = new TaskSource(
                NullableString(reader, 5), NullableString(reader, 6), NullableString(reader, 7),
                NullableString(reader, 8), NullableString(reader, 9));

            items.Add(new TaskItem(
                reader.GetInt64(0),
                reader.GetString(1),
                DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
                reader.GetInt64(3) != 0,
                reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
                source.IsEmpty ? null : source,
                NullableString(reader, 10),
                reader.GetInt64(11) != 0,
                NullableString(reader, 12),
                reader.GetInt64(13) != 0,
                NullableString(reader, 14)));
        }
        return items;
    }

    // ---- Sync bookkeeping -------------------------------------------------

    /// <summary>Links a task to its copy in the online service and records that copy's done state.</summary>
    public void SetRemote(long id, string? remoteId, bool remoteDone)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE tasks
            SET remote_id = $rid, remote_done = $rdone, sync_error = NULL,
                create_key = CASE WHEN $rid IS NULL THEN create_key ELSE NULL END
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$rid", (object?)remoteId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rdone", remoteDone ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void SetSyncError(long id, string? error)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE tasks SET sync_error = $err WHERE id = $id;";
        cmd.Parameters.AddWithValue("$err", (object?)error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Forgets every link to the online service (tasks stay there). Used when switching accounts.
    /// Tasks deleted here that were still waiting for their online copy to be deleted are dropped for good.
    /// </summary>
    public void UnlinkAll()
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        Execute(conn, """
            DELETE FROM tasks WHERE is_deleted = 1;
            UPDATE tasks SET remote_id = NULL, remote_done = 0, sync_error = NULL, text_dirty = 0, create_key = NULL;
            DELETE FROM settings WHERE key LIKE 'sync.%';
            """, tx);
        tx.Commit();
    }

    /// <summary>Tasks deleted here whose online copy still has to be deleted.</summary>
    public IReadOnlyList<(long Id, string RemoteId)> GetPendingDeletes()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, remote_id FROM tasks WHERE is_deleted = 1 AND remote_id IS NOT NULL;";
        var list = new List<(long, string)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add((reader.GetInt64(0), reader.GetString(1)));
        }
        return list;
    }

    /// <summary>
    /// The key for creating this task online. It is kept until the create is confirmed, so a retry
    /// after a lost reply sends the same key and the service doesn't make a second copy.
    /// </summary>
    public string EnsureCreateKey(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE tasks SET create_key = $key WHERE id = $id AND create_key IS NULL;
            SELECT create_key FROM tasks WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$key", Guid.NewGuid().ToString());
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() as string ?? throw new InvalidOperationException($"Task {id} doesn't exist.");
    }

    /// <summary>Adds a task that was created in the online service, already linked to it.</summary>
    public TaskItem AddFromRemote(string text, TaskSource? source, string remoteId)
    {
        var task = Add(text, source);
        SetRemote(task.Id, remoteId, remoteDone: false);
        return task with { RemoteId = remoteId };
    }

    /// <summary>
    /// Takes a text change made in the online service. Skipped if the task was edited here since
    /// the last sync: the local edit wins and is pushed instead.
    /// </summary>
    /// <returns>True if the text changed.</returns>
    public bool ApplyRemoteText(long id, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE tasks SET text = $text WHERE id = $id AND text_dirty = 0 AND is_deleted = 0 AND text <> $text;";
        cmd.Parameters.AddWithValue("$text", text.Trim());
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>Removes a task for good, because it was deleted in the online service.</summary>
    public void RemoveForGood(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM tasks WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Removes a deleted task for good, once its online copy is gone.</summary>
    public void Purge(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM tasks WHERE id = $id AND is_deleted = 1;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Records that the online copy now has <paramref name="pushedText"/>. If the text was
    /// edited again meanwhile, the task stays marked so the newer edit is pushed next time.
    /// </summary>
    public void MarkTextSynced(long id, string pushedText)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE tasks SET text_dirty = 0 WHERE id = $id AND text = $text;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$text", pushedText);
        cmd.ExecuteNonQuery();
    }

    // ---- Settings ---------------------------------------------------------

    public string? GetSetting(string key)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Stores a setting; null removes it.</summary>
    public void SetSetting(string key, string? value)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = value is null
            ? "DELETE FROM settings WHERE key = $key;"
            : "INSERT INTO settings (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
        cmd.Parameters.AddWithValue("$key", key);
        if (value is not null)
        {
            cmd.Parameters.AddWithValue("$value", value);
        }
        cmd.ExecuteNonQuery();
    }

    private static string? NullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public void SetDone(long id, bool isDone)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE tasks SET is_done = $done, completed_at = $completed WHERE id = $id;";
        cmd.Parameters.AddWithValue("$done", isDone ? 1 : 0);
        cmd.Parameters.AddWithValue("$completed", isDone ? DateTimeOffset.UtcNow.ToString("O") : DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Changes a task's text. A synced task is marked so the change is pushed online.</summary>
    /// <returns>True if the task exists.</returns>
    public bool UpdateText(long id, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE tasks
            SET text_dirty = CASE WHEN remote_id IS NULL THEN 0 WHEN text = $text THEN text_dirty ELSE 1 END,
                text = $text
            WHERE id = $id AND is_deleted = 0;
            """;
        cmd.Parameters.AddWithValue("$text", text.Trim());
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// Deletes a task. One linked to the online service is only hidden until sync deletes
    /// the online copy too; any other task is removed straight away.
    /// </summary>
    /// <returns>True if a task was deleted.</returns>
    public bool Delete(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE tasks SET is_deleted = 1 WHERE id = $id AND is_deleted = 0 AND remote_id IS NOT NULL;
            DELETE FROM tasks WHERE id = $id AND remote_id IS NULL;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private static object? Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static void Execute(SqliteConnection conn, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
