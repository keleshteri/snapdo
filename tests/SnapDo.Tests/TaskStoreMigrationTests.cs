using Microsoft.Data.Sqlite;
using SnapDo.Core;

namespace SnapDo.Tests;

public sealed class TaskStoreMigrationTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"snapdo-migrate-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    [Fact]
    public void V1Database_IsUpgradedToV2_KeepingTasks()
    {
        // Build a database exactly as v1 created it.
        using (var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE tasks (
                    id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    text         TEXT    NOT NULL,
                    created_at   TEXT    NOT NULL,
                    is_done      INTEGER NOT NULL DEFAULT 0,
                    completed_at TEXT    NULL
                );
                INSERT INTO tasks (text, created_at, is_done) VALUES ('old task', '2026-12-01T10:00:00.0000000+00:00', 1);
                PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
        }

        var store = new TaskStore(_dbPath);
        store.Initialize();

        Assert.Equal(TaskStore.SchemaVersion, store.GetSchemaVersion());
        var old = Assert.Single(store.GetAll());
        Assert.Equal("old task", old.Text);
        Assert.True(old.IsDone);
        Assert.Null(old.Source);

        // New tasks with a source work on the upgraded database.
        store.Add("new task", new TaskSource("Slack", "slack", null, "#design - Acme - Slack", null));
        Assert.Equal("Slack", store.GetAll().First(t => t.Text == "new task").Source?.AppName);

        // Editing and deleting (v4) work on old tasks too.
        Assert.True(store.UpdateText(old.Id, "old task, edited"));
        Assert.NotNull(store.Delete(old.Id));
        Assert.Equal("new task", Assert.Single(store.GetAll()).Text);
    }

    [Fact]
    public void V4DatabaseWithTodoistSync_IsCleanedUp_KeepingTasks()
    {
        // Build a v4 database with synced tasks, one deleted locally and waiting for Todoist.
        new TaskStore(_dbPath).Initialize();
        using (var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO tasks (text, created_at, remote_id, remote_done, sync_error, text_dirty)
                    VALUES ('synced', '2026-12-01T10:00:00.0000000+00:00', 'r1', 0, 'oops', 1);
                INSERT INTO tasks (text, created_at, remote_id, is_deleted)
                    VALUES ('deleted, waiting for Todoist', '2026-12-01T11:00:00.0000000+00:00', 'r2', 1);
                INSERT INTO settings (key, value) VALUES ('todoist.project_id', 'p1'), ('updates.auto_check', '0');
                PRAGMA user_version = 4;
                """;
            cmd.ExecuteNonQuery();
        }

        var store = new TaskStore(_dbPath);
        store.Initialize();

        Assert.Equal(TaskStore.SchemaVersion, store.GetSchemaVersion());
        Assert.Equal("synced", Assert.Single(store.GetAll()).Text);
        Assert.Null(store.GetSetting("todoist.project_id"));
        Assert.Equal("0", store.GetSetting("updates.auto_check"));
        using var check = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        check.Open();
        using var count = check.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM tasks WHERE remote_id IS NOT NULL OR sync_error IS NOT NULL OR is_deleted = 1;";
        Assert.Equal(0L, (long)count.ExecuteScalar()!);
    }
}
