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

        Assert.True(_store.Delete(drop.Id));
        Assert.False(_store.Delete(drop.Id));

        var item = Assert.Single(_store.GetAll());
        Assert.Equal(keep.Id, item.Id);
    }

    [Fact]
    public void Add_RejectsEmptyText()
    {
        Assert.Throws<ArgumentException>(() => _store.Add("   "));
    }
}
