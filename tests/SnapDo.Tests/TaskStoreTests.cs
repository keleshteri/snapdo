using SnapDo.Core;

namespace SnapDo.Tests;

public sealed class TaskStoreTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"snapdo-test-{Guid.NewGuid():N}.db");
    private readonly TaskStore _store;

    public TaskStoreTests()
    {
        _store = new TaskStore(_dbPath);
        _store.Initialize();
    }

    public void Dispose()
    {
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    [Fact]
    public void Initialize_SetsSchemaVersion_AndIsIdempotent()
    {
        _store.Initialize();
        Assert.Equal(TaskStore.SchemaVersion, _store.GetSchemaVersion());
    }

    [Fact]
    public void Add_ThenGetAll_ReturnsTrimmedTask()
    {
        var added = _store.Add("  Reply to Sara in #design  ");

        var all = _store.GetAll();

        var item = Assert.Single(all);
        Assert.Equal(added.Id, item.Id);
        Assert.Equal("Reply to Sara in #design", item.Text);
        Assert.False(item.IsDone);
        Assert.Null(item.CompletedAt);
    }

    [Fact]
    public void SetDone_MarksTaskComplete_AndSortsItLast()
    {
        var first = _store.Add("first");
        _store.Add("second");

        _store.SetDone(first.Id, true);

        var all = _store.GetAll();
        Assert.Equal("second", all[0].Text);
        Assert.True(all[1].IsDone);
        Assert.NotNull(all[1].CompletedAt);
    }

    [Fact]
    public void Delete_RemovesOnlyThatTask()
    {
        var keep = _store.Add("keep");
        var drop = _store.Add("drop");

        Assert.NotNull(_store.Delete(drop.Id));
        Assert.Null(_store.Delete(drop.Id));

        var item = Assert.Single(_store.GetAll());
        Assert.Equal(keep.Id, item.Id);
    }

    [Fact]
    public void UpdateText_ChangesTrimmedText_KeepsEverythingElse()
    {
        var t = _store.Add("old", new TaskSource("Slack", "slack", null, "#design - Slack", null));

        Assert.True(_store.UpdateText(t.Id, "  new text  "));

        var item = Assert.Single(_store.GetAll());
        Assert.Equal("new text", item.Text);
        Assert.Equal(t.CreatedAt, item.CreatedAt);
        Assert.Equal("Slack", item.Source?.AppName);
    }

    [Fact]
    public void UpdateText_RejectsEmpty_AndMissingTask()
    {
        var t = _store.Add("a");
        Assert.Throws<ArgumentException>(() => _store.UpdateText(t.Id, "  "));
        Assert.False(_store.UpdateText(t.Id + 99, "b"));
    }

    [Fact]
    public void Delete_RemovesTheTask_ForGood()
    {
        var t = _store.Add("a");
        var keep = _store.Add("b");

        Assert.NotNull(_store.Delete(t.Id));
        Assert.Null(_store.Delete(t.Id));
        Assert.False(_store.UpdateText(t.Id, "x"));
        Assert.Equal(keep.Id, Assert.Single(_store.GetAll()).Id);
    }

    [Fact]
    public void Add_RejectsEmptyText()
    {
        Assert.Throws<ArgumentException>(() => _store.Add("   "));
    }
}

public sealed class TaskStoreSourceTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"snapdo-source-{Guid.NewGuid():N}.db");
    private readonly TaskStore _store;

    public TaskStoreSourceTests()
    {
        _store = new TaskStore(_dbPath);
        _store.Initialize();
    }

    public void Dispose()
    {
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    [Fact]
    public void Add_WithSource_RoundTrips()
    {
        var source = new TaskSource("Google Chrome", "chrome", @"C:\chrome.exe",
            "Pull request #1 - Google Chrome", "https://github.com/keleshteri/snapdo/pull/1");

        _store.Add("Review PR", source);

        Assert.Equal(source, Assert.Single(_store.GetAll()).Source);
    }

    [Fact]
    public void Add_WithEmptySource_StoresNoSource()
    {
        _store.Add("Typed task", new TaskSource(null, null, null, null, null));
        Assert.Null(Assert.Single(_store.GetAll()).Source);
    }
}
