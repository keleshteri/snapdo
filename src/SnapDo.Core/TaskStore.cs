using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SnapDo.Core;

/// <summary>
/// SQLite-backed storage for tasks. The schema version is tracked with
/// PRAGMA user_version so later versions (source app / URL, sync) can migrate.
/// </summary>
public sealed class TaskStore
{
    public const int SchemaVersion = 1;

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
    }

    public int GetSchemaVersion()
    {
        using var conn = Open();
        return Convert.ToInt32(Scalar(conn, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
    }

    public TaskItem Add(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var created = DateTimeOffset.UtcNow;

        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tasks (text, created_at) VALUES ($text, $created);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$text", text.Trim());
        cmd.Parameters.AddWithValue("$created", created.ToString("O"));
        var id = (long)cmd.ExecuteScalar()!;

        return new TaskItem(id, text.Trim(), created, false, null);
    }

    public IReadOnlyList<TaskItem> GetAll()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, text, created_at, is_done, completed_at
            FROM tasks
            ORDER BY is_done ASC, created_at DESC;
            """;

        var items = new List<TaskItem>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new TaskItem(
                reader.GetInt64(0),
                reader.GetString(1),
                DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
                reader.GetInt64(3) != 0,
                reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture)));
        }
        return items;
    }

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

    private static void Execute(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
