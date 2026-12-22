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
        Assert.False(store.GetAll().First(t => t.Id == old.Id).TextDirty);
        Assert.True(store.Delete(old.Id));
        Assert.Equal("new task", Assert.Single(store.GetAll()).Text);
    }
}
