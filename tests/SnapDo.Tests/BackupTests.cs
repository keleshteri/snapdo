using Microsoft.Data.Sqlite;
using SnapDo.Core;

namespace SnapDo.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"snapdo-backup-{Guid.NewGuid():N}");
    private readonly TaskStore _store;

    public BackupTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new TaskStore(Path.Combine(_dir, "tasks.db"));
        _store.Initialize();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void BackupThenRestore_PutsBackTasksAndSettings()
    {
        var t = _store.Add("keep me");
        _store.SetDue(t.Id, TaskDue.OnDate(new DateTime(2027, 4, 1), remind: true));
        _store.SetSetting("list.sort", "DueDate");
        var backup = Path.Combine(_dir, "my backup.db");
        _store.BackupTo(backup);

        _store.Delete(t.Id);
        _store.Add("added after the backup");
        _store.SetSetting("list.sort", null);

        Assert.Null(TaskStore.CheckBackup(backup));
        _store.RestoreFrom(backup);

        var restored = Assert.Single(_store.GetAll());
        Assert.Equal("keep me", restored.Text);
        Assert.NotNull(restored.Due);
        Assert.Equal("DueDate", _store.GetSetting("list.sort"));
    }

    [Fact]
    public void BackupTo_OverwritesAnExistingFile()
    {
        var backup = Path.Combine(_dir, "b.db");
        _store.Add("one");
        _store.BackupTo(backup);
        _store.Add("two");
        _store.BackupTo(backup);

        Assert.Equal(2, new TaskStore(backup).GetAll().Count);
    }

    [Fact]
    public void RestoringAnOlderVersionsBackup_UpgradesIt()
    {
        var old = Path.Combine(_dir, "v1.db");
        using (var conn = new SqliteConnection($"Data Source={old};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE tasks (id INTEGER PRIMARY KEY AUTOINCREMENT, text TEXT NOT NULL, created_at TEXT NOT NULL,
                                    is_done INTEGER NOT NULL DEFAULT 0, completed_at TEXT NULL);
                INSERT INTO tasks (text, created_at) VALUES ('from v1', '2026-12-01T10:00:00.0000000+00:00');
                PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
        }

        _store.RestoreFrom(old);

        Assert.Equal(TaskStore.SchemaVersion, _store.GetSchemaVersion());
        Assert.Equal("from v1", Assert.Single(_store.GetAll()).Text);
    }

    [Fact]
    public void CheckBackup_RejectsMissingForeignAndNewerFiles()
    {
        Assert.NotNull(TaskStore.CheckBackup(Path.Combine(_dir, "nope.db")));

        var text = Path.Combine(_dir, "notes.db");
        File.WriteAllText(text, "this is not a database, just some text that is long enough to have a header");
        Assert.NotNull(TaskStore.CheckBackup(text));

        var other = Path.Combine(_dir, "other.db");
        using (var conn = new SqliteConnection($"Data Source={other};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE things (x INTEGER);";
            cmd.ExecuteNonQuery();
        }
        Assert.Contains("no tasks table", TaskStore.CheckBackup(other));

        var newer = Path.Combine(_dir, "newer.db");
        _store.BackupTo(newer);
        using (var conn = new SqliteConnection($"Data Source={newer};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA user_version = {TaskStore.SchemaVersion + 1};";
            cmd.ExecuteNonQuery();
        }
        Assert.Contains("newer SnapDo", TaskStore.CheckBackup(newer));
        Assert.Throws<InvalidDataException>(() => _store.RestoreFrom(newer));
    }

    [Fact]
    public void AutoBackup_OncePerDay_KeepsTheNewest()
    {
        var dir = Path.Combine(_dir, "backups");
        _store.Add("task");

        Assert.NotNull(AutoBackup.RunIfDue(_store, dir, new DateTime(2027, 1, 1), keep: 3));
        Assert.Null(AutoBackup.RunIfDue(_store, dir, new DateTime(2027, 1, 1), keep: 3));
        for (var day = 2; day <= 5; day++)
        {
            AutoBackup.RunIfDue(_store, dir, new DateTime(2027, 1, day), keep: 3);
        }
        File.WriteAllText(Path.Combine(dir, "before-restore-2026-01-01-120000.db"), "kept: not an automatic backup");

        var left = AutoBackup.List(dir).Select(Path.GetFileName);
        Assert.Equal(["tasks-2027-01-05.db", "tasks-2027-01-04.db", "tasks-2027-01-03.db"], left);
        Assert.True(File.Exists(Path.Combine(dir, "before-restore-2026-01-01-120000.db")));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        Assert.Null(TaskStore.CheckBackup(Path.Combine(dir, "tasks-2027-01-05.db")));
    }
}
