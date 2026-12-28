using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SnapDo.Core;

/// <summary>
/// SQLite-backed storage for tasks. The schema version is tracked with
/// PRAGMA user_version so later versions can migrate.
/// The remote_*, sync_error, text_dirty and is_deleted columns are left from the Todoist sync
/// (v3–v8, removed in v9). They are no longer read; SQLite columns are kept rather than rebuilding the table.
/// </summary>
public sealed partial class TaskStore
{
    public const int SchemaVersion = 9;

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

        if (version < 7)
        {
            // v7: due dates and reminders. remind_at is UTC in round-trip format, so it compares as text.
            // Columns are added only if missing, so a database whose version number was set back still opens.
            using var tx = conn.BeginTransaction();
            AddColumnIfMissing(conn, tx, "due_at", "TEXT NULL");
            AddColumnIfMissing(conn, tx, "due_has_time", "INTEGER NOT NULL DEFAULT 0");
            AddColumnIfMissing(conn, tx, "due_remind", "INTEGER NOT NULL DEFAULT 0");
            AddColumnIfMissing(conn, tx, "remind_at", "TEXT NULL");
            AddColumnIfMissing(conn, tx, "reminded_at", "TEXT NULL");
            Execute(conn, """
                CREATE INDEX IF NOT EXISTS ix_tasks_remind ON tasks (remind_at) WHERE remind_at IS NOT NULL;
                PRAGMA user_version = 7;
                """, tx);
            tx.Commit();
        }

        if (version < 8)
        {
            // v8: tasks that mirror ClickUp tasks or Slack threads (external_key), deleted ones that a sync
            // must not bring back (external_ignore), and the notification Inbox.
            using var tx = conn.BeginTransaction();
            AddColumnIfMissing(conn, tx, "external_key", "TEXT NULL");
            Execute(conn, """
                CREATE UNIQUE INDEX IF NOT EXISTS ix_tasks_external ON tasks (external_key) WHERE external_key IS NOT NULL;
                CREATE TABLE IF NOT EXISTS external_ignore (
                    key        TEXT PRIMARY KEY,
                    ignored_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS inbox (
                    id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    source_key  TEXT    NOT NULL UNIQUE,
                    app_key     TEXT    NOT NULL,
                    app_name    TEXT    NOT NULL,
                    title       TEXT    NOT NULL,
                    body        TEXT    NOT NULL,
                    context     TEXT    NULL,
                    link        TEXT    NULL,
                    thread_key  TEXT    NOT NULL,
                    arrived_at  TEXT    NOT NULL,
                    status      INTEGER NOT NULL DEFAULT 0,
                    task_id     INTEGER NULL
                );
                CREATE INDEX IF NOT EXISTS ix_inbox_arrived ON inbox (arrived_at);
                PRAGMA user_version = 8;
                """, tx);
            tx.Commit();
        }

        if (version < 9)
        {
            // v9: two-way ClickUp. Which account and list each ClickUp task belongs to, and the changes made in
            // SnapDo still to be sent (one row per task; fields is a ClickUpFields bit mask).
            using var tx = conn.BeginTransaction();
            Execute(conn, """
                CREATE TABLE IF NOT EXISTS clickup_link (
                    key        TEXT PRIMARY KEY,
                    account_id TEXT NOT NULL,
                    list_id    TEXT NULL
                );
                CREATE TABLE IF NOT EXISTS clickup_outbox (
                    key         TEXT    PRIMARY KEY,
                    fields      INTEGER NOT NULL,
                    version     INTEGER NOT NULL DEFAULT 1,
                    queued_at   TEXT    NOT NULL,
                    attempts    INTEGER NOT NULL DEFAULT 0,
                    next_try_at TEXT    NULL,
                    last_error  TEXT    NULL
                );
                PRAGMA user_version = 9;
                """, tx);
            tx.Commit();
        }
    }

    public int GetSchemaVersion()
    {
        using var conn = Open();
        return Convert.ToInt32(Scalar(conn, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
    }

    public TaskItem Add(string text, TaskSource? source = null) => Add(text, source, null, null);

    /// <summary>Adds a task that mirrors something elsewhere (see <see cref="TaskItem.ExternalKey"/>).</summary>
    public TaskItem Add(string text, TaskSource? source, string? externalKey, TaskDue? due)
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
            INSERT INTO tasks (text, created_at, source_app, source_process, source_exe, source_title, source_url,
                               external_key, due_at, due_has_time, due_remind, remind_at)
            VALUES ($text, $created, $app, $process, $exe, $title, $url, $key, $due, $hasTime, $remind, $remindAt);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$text", text.Trim());
        cmd.Parameters.AddWithValue("$created", created.ToString("O"));
        cmd.Parameters.AddWithValue("$app", (object?)source?.AppName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$process", (object?)source?.ProcessName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$exe", (object?)source?.ExePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$title", (object?)source?.WindowTitle ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$url", (object?)source?.Url ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$key", (object?)externalKey ?? DBNull.Value);
        AddDueParameters(cmd, due);
        var id = (long)cmd.ExecuteScalar()!;

        return new TaskItem(id, text.Trim(), created, false, null, source, due, null, externalKey);
    }

    private const string SelectColumns = """
        SELECT id, text, created_at, is_done, completed_at,
               source_app, source_process, source_exe, source_title, source_url,
               due_at, due_has_time, due_remind, reminded_at, external_key
        FROM tasks
        """;

    /// <summary>All tasks: open ones newest first, then done ones.</summary>
    public IReadOnlyList<TaskItem> GetAll() => Query($"{SelectColumns} ORDER BY is_done ASC, created_at DESC;");

    public TaskItem? Get(long id) => Query($"{SelectColumns} WHERE id = $id;", ("$id", id)).FirstOrDefault();

    public TaskItem? FindByExternalKey(string key) =>
        Query($"{SelectColumns} WHERE external_key = $key;", ("$key", key)).FirstOrDefault();

    /// <summary>True if the user deleted the task for this key, so syncs and notifications must not add it again.</summary>
    public bool IsExternalKeyIgnored(string key)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM external_ignore WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() is not null;
    }

    /// <summary>Changes a task's source (where Open goes).</summary>
    public void SetSource(long id, TaskSource? source)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE tasks SET source_app = $app, source_process = $process, source_exe = $exe,
                             source_title = $title, source_url = $url
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$app", (object?)source?.AppName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$process", (object?)source?.ProcessName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$exe", (object?)source?.ExePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$title", (object?)source?.WindowTitle ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$url", (object?)source?.Url ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Open tasks whose reminder time has come and that haven't been reminded of yet.</summary>
    public IReadOnlyList<TaskItem> GetDueReminders(DateTimeOffset now) =>
        Query($"{SelectColumns} WHERE is_done = 0 AND reminded_at IS NULL AND remind_at IS NOT NULL AND remind_at <= $now ORDER BY remind_at;",
            ("$now", Utc(now)));

    private IReadOnlyList<TaskItem> Query(string sql, params (string Name, object Value)[] parameters)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        var items = new List<TaskItem>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var source = new TaskSource(
                NullableString(reader, 5), NullableString(reader, 6), NullableString(reader, 7),
                NullableString(reader, 8), NullableString(reader, 9));
            var due = reader.IsDBNull(10)
                ? null
                : new TaskDue(ParseDate(reader.GetString(10)), reader.GetInt64(11) != 0, reader.GetInt64(12) != 0);

            items.Add(new TaskItem(
                reader.GetInt64(0),
                reader.GetString(1),
                ParseDate(reader.GetString(2)),
                reader.GetInt64(3) != 0,
                reader.IsDBNull(4) ? null : ParseDate(reader.GetString(4)),
                source.IsEmpty ? null : source,
                due,
                reader.IsDBNull(13) ? null : ParseDate(reader.GetString(13)),
                NullableString(reader, 14)));
        }
        return items;
    }

    private static DateTimeOffset ParseDate(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    private static string Utc(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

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

    /// <param name="origin">
    /// <see cref="ChangeOrigin.User"/>: a change made in SnapDo, which is queued for ClickUp if the task mirrors one.
    /// </param>
    public void SetDone(long id, bool isDone, ChangeOrigin origin = ChangeOrigin.User)
    {
        var before = Get(id);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE tasks SET is_done = $done, completed_at = $completed WHERE id = $id;";
        cmd.Parameters.AddWithValue("$done", isDone ? 1 : 0);
        cmd.Parameters.AddWithValue("$completed", isDone ? DateTimeOffset.UtcNow.ToString("O") : DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        if (origin == ChangeOrigin.User && before is not null && before.IsDone != isDone)
        {
            QueueForClickUp(conn, before, ClickUpFields.Done);
        }
    }

    /// <summary>Changes a task's text.</summary>
    /// <returns>True if the task exists.</returns>
    public bool UpdateText(long id, string text, ChangeOrigin origin = ChangeOrigin.User)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var before = Get(id);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE tasks SET text = $text WHERE id = $id;";
        cmd.Parameters.AddWithValue("$text", text.Trim());
        cmd.Parameters.AddWithValue("$id", id);
        var found = cmd.ExecuteNonQuery() > 0;
        if (origin == ChangeOrigin.User && before is not null && before.Text != text.Trim())
        {
            QueueForClickUp(conn, before, ClickUpFields.Name);
        }
        return found;
    }

    /// <summary>Deletes a task. Keep the returned copy to undo with <see cref="Restore"/>.</summary>
    /// <returns>The deleted task, or null if there was none.</returns>
    public TaskItem? Delete(long id)
    {
        var item = Get(id);
        if (item is null)
        {
            return null;
        }
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM tasks WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        var deleted = cmd.ExecuteNonQuery() > 0;
        if (deleted && item.ExternalKey is { } key)
        {
            Ignore(conn, tx, key);
        }
        tx.Commit();
        return deleted ? item : null;
    }

    /// <summary>Deletes every completed task ("Clear completed").</summary>
    /// <returns>The deleted tasks, for undo.</returns>
    public IReadOnlyList<TaskItem> DeleteDone()
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        var done = Query($"{SelectColumns} WHERE is_done = 1;");
        Execute(conn, "DELETE FROM tasks WHERE is_done = 1;", tx);
        foreach (var key in done.Select(t => t.ExternalKey).OfType<string>())
        {
            Ignore(conn, tx, key);
        }
        tx.Commit();
        return done;
    }

    /// <summary>Puts deleted tasks back with their ids, dates, sources and due dates (undo).</summary>
    public void Restore(IEnumerable<TaskItem> items)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        foreach (var t in items)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR REPLACE INTO tasks
                    (id, text, created_at, is_done, completed_at,
                     source_app, source_process, source_exe, source_title, source_url,
                     due_at, due_has_time, due_remind, remind_at, reminded_at, external_key)
                VALUES ($id, $text, $created, $done, $completed, $app, $process, $exe, $title, $url,
                        $due, $hasTime, $remind, $remindAt, $remindedAt, $key);
                DELETE FROM external_ignore WHERE key = $key;
                """;
            cmd.Parameters.AddWithValue("$id", t.Id);
            cmd.Parameters.AddWithValue("$text", t.Text);
            cmd.Parameters.AddWithValue("$created", t.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$done", t.IsDone ? 1 : 0);
            cmd.Parameters.AddWithValue("$completed", (object?)t.CompletedAt?.ToString("O") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$app", (object?)t.Source?.AppName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$process", (object?)t.Source?.ProcessName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$exe", (object?)t.Source?.ExePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$title", (object?)t.Source?.WindowTitle ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$url", (object?)t.Source?.Url ?? DBNull.Value);
            AddDueParameters(cmd, t.Due);
            cmd.Parameters.AddWithValue("$remindedAt", (object?)t.RemindedAt?.ToString("O") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$key", (object?)t.ExternalKey ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Sets or clears (null) a task's due date. A changed due date can remind again.</summary>
    /// <returns>True if the task exists.</returns>
    public bool SetDue(long id, TaskDue? due, ChangeOrigin origin = ChangeOrigin.User)
    {
        var before = Get(id);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE tasks SET due_at = $due, due_has_time = $hasTime, due_remind = $remind,
                             remind_at = $remindAt, reminded_at = NULL
            WHERE id = $id;
            """;
        AddDueParameters(cmd, due);
        cmd.Parameters.AddWithValue("$id", id);
        var found = cmd.ExecuteNonQuery() > 0;
        // Only the date matters to ClickUp; "Remind me" is SnapDo's own.
        if (origin == ChangeOrigin.User && before is not null
            && (before.Due?.At != due?.At || before.Due?.HasTime != due?.HasTime))
        {
            QueueForClickUp(conn, before, ClickUpFields.Due);
        }
        return found;
    }

    /// <summary>Records that a task's reminder was shown, so it isn't shown again.</summary>
    public void MarkReminded(long id, DateTimeOffset when)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE tasks SET reminded_at = $when WHERE id = $id;";
        cmd.Parameters.AddWithValue("$when", when.ToString("O"));
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    private static void Ignore(SqliteConnection conn, SqliteTransaction tx, string key)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO external_ignore (key, ignored_at) VALUES ($key, $at);";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    private static void AddDueParameters(SqliteCommand cmd, TaskDue? due)
    {
        cmd.Parameters.AddWithValue("$due", (object?)due?.At.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hasTime", due?.HasTime == true ? 1 : 0);
        cmd.Parameters.AddWithValue("$remind", due?.Remind == true ? 1 : 0);
        cmd.Parameters.AddWithValue("$remindAt", due?.ReminderAt is { } at ? Utc(at) : DBNull.Value);
    }

    // ---- Backup and restore -------------------------------------------------

    /// <summary>Copies the whole database to <paramref name="path"/> (SQLite online backup; safe while in use).</summary>
    public void BackupTo(string path)
    {
        var full = Path.GetFullPath(path);
        if (Path.GetDirectoryName(full) is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
        }
        if (File.Exists(full))
        {
            File.Delete(full);
        }
        using var source = Open();
        using var target = new SqliteConnection(ConnectionString(full, SqliteOpenMode.ReadWriteCreate));
        target.Open();
        source.BackupDatabase(target);
    }

    /// <summary>Checks that <paramref name="path"/> is a SnapDo database this version can open.</summary>
    /// <returns>Null if it is, or why not.</returns>
    public static string? CheckBackup(string path)
    {
        if (!File.Exists(path))
        {
            return "The file doesn't exist.";
        }
        try
        {
            using var conn = new SqliteConnection(ConnectionString(path, SqliteOpenMode.ReadOnly));
            conn.Open();
            var tables = Convert.ToInt64(
                Scalar(conn, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'tasks';"),
                CultureInfo.InvariantCulture);
            if (tables == 0)
            {
                return "It isn't a SnapDo backup (it has no tasks table).";
            }
            var version = Convert.ToInt32(Scalar(conn, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
            return version > SchemaVersion ? "It was made by a newer SnapDo. Update SnapDo first." : null;
        }
        catch (SqliteException ex)
        {
            return $"It isn't a SnapDo backup ({ex.Message.TrimEnd('.')}).";
        }
    }

    /// <summary>Replaces every task and setting with those in a backup, then brings its schema up to date.</summary>
    /// <exception cref="InvalidDataException">The file isn't a usable backup.</exception>
    public void RestoreFrom(string path)
    {
        if (CheckBackup(path) is { } problem)
        {
            throw new InvalidDataException(problem);
        }
        using (var source = new SqliteConnection(ConnectionString(path, SqliteOpenMode.ReadOnly)))
        using (var target = Open())
        {
            source.Open();
            source.BackupDatabase(target);
        }
        Initialize();
    }

    private static string ConnectionString(string path, SqliteOpenMode mode) =>
        new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString();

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

    private static void AddColumnIfMissing(SqliteConnection conn, SqliteTransaction tx, string column, string definition)
    {
        using var check = conn.CreateCommand();
        check.Transaction = tx;
        check.CommandText = "SELECT COUNT(*) FROM pragma_table_info('tasks') WHERE name = $name;";
        check.Parameters.AddWithValue("$name", column);
        if ((long)check.ExecuteScalar()! == 0)
        {
            Execute(conn, $"ALTER TABLE tasks ADD COLUMN {column} {definition};", tx);
        }
    }

    private static void Execute(SqliteConnection conn, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
