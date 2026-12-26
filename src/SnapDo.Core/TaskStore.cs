using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SnapDo.Core;

/// <summary>
/// SQLite-backed storage for tasks. The schema version is tracked with
/// PRAGMA user_version so later versions can migrate.
/// The remote_*, sync_error, text_dirty and is_deleted columns are left from the Todoist sync
/// (v3–v8, removed in v9). They are no longer read; SQLite columns are kept rather than rebuilding the table.
/// </summary>
public sealed class TaskStore
{
    public const int SchemaVersion = 6;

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

        if (version < 6)
        {
            // v6: Todoist sync removed. Tasks deleted here but still waiting for their Todoist copy
            // to be deleted are removed for good, and the sync settings go. (5 was used by an
            // unreleased two-way sync build; its create_key column is left unused, like the others.)
            using var tx = conn.BeginTransaction();
            Execute(conn, """
                DELETE FROM tasks WHERE is_deleted = 1;
                UPDATE tasks SET remote_id = NULL, remote_done = 0, sync_error = NULL, text_dirty = 0;
                DELETE FROM settings WHERE key LIKE 'todoist.%' OR key LIKE 'sync.%';
                PRAGMA user_version = 6;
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
                   source_app, source_process, source_exe, source_title, source_url
            FROM tasks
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
                source.IsEmpty ? null : source));
        }
        return items;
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

    /// <summary>Changes a task's text.</summary>
    /// <returns>True if the task exists.</returns>
    public bool UpdateText(long id, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE tasks SET text = $text WHERE id = $id;";
        cmd.Parameters.AddWithValue("$text", text.Trim());
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>Deletes a task for good.</summary>
    /// <returns>True if a task was deleted.</returns>
    public bool Delete(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM tasks WHERE id = $id;";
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
