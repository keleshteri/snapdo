using SnapDo.Core;

namespace SnapDo.Tests;

/// <summary>Search, sort, clear completed, undo, CSV export.</summary>
public sealed class ListToolsTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"snapdo-list-{Guid.NewGuid():N}.db");
    private readonly TaskStore _store;

    public ListToolsTests()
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

    private static TaskItem Task(long id, string text, bool done = false, TaskSource? source = null, TaskDue? due = null, int minutesAgo = 0) =>
        new(id, text, DateTimeOffset.UtcNow.AddMinutes(-minutesAgo), done, done ? DateTimeOffset.UtcNow : null, source, due);

    [Fact]
    public void Search_MatchesEveryWord_InTextOrSource_IgnoringCase()
    {
        var slack = new TaskSource("Slack", "slack", null, "#design - Acme - Slack", null);
        var github = new TaskSource("Google Chrome", "chrome", null, "Fix login · Issue #12", "https://github.com/acme/app/issues/12");
        TaskItem[] tasks = [Task(1, "Reply to Sara", source: slack), Task(2, "Review the PR", source: github), Task(3, "Buy milk")];

        Assert.Equal([1L], TaskSearch.Apply(tasks, "sara").Select(t => t.Id));
        Assert.Equal([1L], TaskSearch.Apply(tasks, "reply DESIGN").Select(t => t.Id));
        Assert.Equal([2L], TaskSearch.Apply(tasks, "github.com").Select(t => t.Id));
        Assert.Empty(TaskSearch.Apply(tasks, "sara milk"));
        Assert.Equal(3, TaskSearch.Apply(tasks, "   ").Count());
    }

    [Fact]
    public void SortByDueDate_SoonestFirst_NoDateLast_DoneAtTheEnd()
    {
        TaskItem[] tasks =
        [
            Task(1, "no date, newest", minutesAgo: 1),
            Task(2, "no date, older", minutesAgo: 50),
            Task(3, "Friday", due: TaskDue.OnDate(new DateTime(2027, 1, 8)), minutesAgo: 10),
            Task(4, "Friday 10:00", due: TaskDue.OnDateTime(new DateTime(2027, 1, 8, 10, 0, 0)), minutesAgo: 20),
            Task(5, "Monday", due: TaskDue.OnDate(new DateTime(2027, 1, 4)), minutesAgo: 30),
            Task(6, "done, due earliest", done: true, due: TaskDue.OnDate(new DateTime(2026, 1, 1)), minutesAgo: 0),
        ];

        Assert.Equal([5L, 4L, 3L, 1L, 2L, 6L], TaskSort.Apply(tasks, TaskSortOrder.DueDate).Select(t => t.Id));
        Assert.Equal([1L, 3L, 4L, 5L, 2L, 6L], TaskSort.Apply(tasks, TaskSortOrder.Newest).Select(t => t.Id));
    }
    [Fact]
    public void SortOrder_IsSavedAsASetting()
    {
        Assert.Equal(TaskSortOrder.Newest, TaskSort.Load(_store));
        TaskSort.Save(_store, TaskSortOrder.DueDate);
        Assert.Equal(TaskSortOrder.DueDate, TaskSort.Load(_store));
        TaskSort.Save(_store, TaskSortOrder.Newest);
        Assert.Null(_store.GetSetting(TaskSort.SettingKey));
    }

    [Fact]
    public void DeleteThenRestore_BringsBackEverything()
    {
        var source = new TaskSource("Slack", "slack", @"C:\Slack\slack.exe", "#design", null);
        var t = _store.Add("with all the trimmings", source);
        _store.SetDue(t.Id, TaskDue.OnDateTime(new DateTime(2027, 2, 1, 9, 0, 0), remind: true));
        _store.MarkReminded(t.Id, DateTimeOffset.UtcNow);
        _store.SetDone(t.Id, true);
        var before = _store.Get(t.Id)!;

        var deleted = _store.Delete(t.Id);
        Assert.Empty(_store.GetAll());

        _store.Restore([deleted!]);
        var after = Assert.Single(_store.GetAll());
        Assert.Equal(before, after);

        // New tasks don't reuse the id.
        Assert.NotEqual(t.Id, _store.Add("next").Id);
    }

    [Fact]
    public void DeleteDone_RemovesOnlyCompleted_AndCanBeUndone()
    {
        var keep = _store.Add("open");
        var a = _store.Add("done a");
        var b = _store.Add("done b");
        _store.SetDone(a.Id, true);
        _store.SetDone(b.Id, true);

        var cleared = _store.DeleteDone();

        Assert.Equal(2, cleared.Count);
        Assert.Equal(keep.Id, Assert.Single(_store.GetAll()).Id);
        Assert.Empty(_store.DeleteDone());

        _store.Restore(cleared);
        Assert.Equal(3, _store.GetAll().Count);
    }

    [Fact]
    public void Csv_HasHeader_QuotesSpecialCharacters_AndDefusesFormulas()
    {
        TaskItem[] tasks =
        [
            Task(1, "Plain"),
            Task(2, "Line one\r\nline \"two\", with comma", done: true),
            Task(3, "=HYPERLINK(\"http://x\")"),
        ];

        var csv = TaskExport.ToCsv(tasks);
        var lines = csv.Split("\r\n");

        Assert.StartsWith("Id,Task,Done,Created,Completed,Due,Due time,Reminder,App,Window title,URL", lines[0]);
        Assert.StartsWith("1,Plain,no,", lines[1]);
        Assert.Contains("2,\"Line one\r\nline \"\"two\"\", with comma\",yes,", csv);
        Assert.Contains("3,\"'=HYPERLINK(\"\"http://x\"\")\",no,", csv);
    }

    [Fact]
    public void Csv_IncludesDueDateTimeAndSource()
    {
        var source = new TaskSource("Google Chrome", "chrome", null, "Docs", "https://example.com/a");
        var task = Task(7, "Read", source: source, due: TaskDue.OnDateTime(new DateTime(2027, 5, 6, 14, 5, 0), remind: true));

        var row = TaskExport.ToCsv([task]).Split("\r\n")[1];

        Assert.EndsWith(",2027-05-06,14:05,2027-05-06 14:05,Google Chrome,Docs,https://example.com/a", row);
    }

    [Fact]
    public void Csv_WritesUtf8WithBom()
    {
        var path = Path.Combine(Path.GetTempPath(), $"snapdo-export-{Guid.NewGuid():N}.csv");
        try
        {
            TaskExport.WriteCsv(path, [Task(1, "café ☕")]);
            var bytes = File.ReadAllBytes(path);
            Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
            Assert.Contains("café ☕", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
