using System.Globalization;
using SnapDo.Core;

namespace SnapDo.Tests;

public sealed class DueAndRemindersTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"snapdo-due-{Guid.NewGuid():N}.db");
    private readonly TaskStore _store;

    public DueAndRemindersTests()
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

    private static DateTimeOffset Local(int year, int month, int day, int hour = 0, int minute = 0)
    {
        var dt = new DateTime(year, month, day, hour, minute, 0);
        return new DateTimeOffset(dt, TimeZoneInfo.Local.GetUtcOffset(dt));
    }

    [Fact]
    public void DateOnly_RemindsAtNineThatDay()
    {
        var due = TaskDue.OnDate(new DateTime(2027, 3, 4), remind: true);
        Assert.False(due.HasTime);
        Assert.Equal(Local(2027, 3, 4, 9), due.ReminderAt);
    }

    [Fact]
    public void Timed_RemindsAtThatTime()
    {
        var due = TaskDue.OnDateTime(new DateTime(2027, 3, 4, 15, 30, 0), remind: true);
        Assert.Equal(Local(2027, 3, 4, 15, 30), due.ReminderAt);
        Assert.Null((due with { Remind = false }).ReminderAt);
    }

    [Fact]
    public void Overdue_DateOnlyAfterItsDay_TimedAfterItsTime()
    {
        var dateOnly = TaskDue.OnDate(new DateTime(2027, 3, 4));
        Assert.False(dateOnly.IsOverdue(Local(2027, 3, 4, 23, 59)));
        Assert.True(dateOnly.IsOverdue(Local(2027, 3, 5, 0, 1)));

        var timed = TaskDue.OnDateTime(new DateTime(2027, 3, 4, 15, 0, 0));
        Assert.False(timed.IsOverdue(Local(2027, 3, 4, 14, 59)));
        Assert.True(timed.IsOverdue(Local(2027, 3, 4, 15, 0)));
    }

    [Theory]
    [InlineData(0, "Today")]
    [InlineData(1, "Tomorrow")]
    [InlineData(-1, "Yesterday")]
    [InlineData(3, "Sunday")]
    [InlineData(10, "Sun 11 Jul")]
    [InlineData(200, "17 Jan 2028")]
    public void Describe_UsesFriendlyDayNames(int days, string expected)
    {
        var now = Local(2027, 7, 1, 12); // a Thursday
        var due = TaskDue.OnDate(now.Date.AddDays(days));
        Assert.Equal(expected, due.Describe(now, CultureInfo.GetCultureInfo("en-GB")));
    }

    [Fact]
    public void Describe_AddsTheTime()
    {
        var now = Local(2027, 7, 1, 12);
        var due = TaskDue.OnDateTime(new DateTime(2027, 7, 2, 15, 0, 0));
        Assert.Equal("Tomorrow 15:00", due.Describe(now, CultureInfo.GetCultureInfo("en-GB")));
    }

    [Fact]
    public void SetDue_IsReadBack_AndCanBeCleared()
    {
        var t = _store.Add("pay rent");
        var due = TaskDue.OnDateTime(new DateTime(2027, 1, 31, 18, 0, 0), remind: true);

        Assert.True(_store.SetDue(t.Id, due));
        Assert.Equal(due, _store.Get(t.Id)!.Due);

        Assert.True(_store.SetDue(t.Id, null));
        Assert.Null(_store.Get(t.Id)!.Due);
        Assert.False(_store.SetDue(9999, due));
    }

    [Fact]
    public void Reminders_FireOnceWhenDue_AndNotForDoneTasks()
    {
        var soon = _store.Add("soon");
        var later = _store.Add("later");
        var done = _store.Add("done");
        var noReminder = _store.Add("no reminder");
        _store.SetDue(soon.Id, TaskDue.OnDateTime(new DateTime(2027, 1, 10, 9, 0, 0), remind: true));
        _store.SetDue(later.Id, TaskDue.OnDateTime(new DateTime(2027, 1, 10, 17, 0, 0), remind: true));
        _store.SetDue(done.Id, TaskDue.OnDateTime(new DateTime(2027, 1, 10, 8, 0, 0), remind: true));
        _store.SetDue(noReminder.Id, TaskDue.OnDateTime(new DateTime(2027, 1, 10, 8, 0, 0)));
        _store.SetDone(done.Id, true);

        Assert.Empty(_store.GetDueReminders(Local(2027, 1, 10, 8, 59)));
        var at10 = Local(2027, 1, 10, 10);
        Assert.Equal("soon", Assert.Single(_store.GetDueReminders(at10)).Text);

        _store.MarkReminded(soon.Id, at10);
        Assert.Empty(_store.GetDueReminders(at10));
        Assert.NotNull(_store.Get(soon.Id)!.RemindedAt);
        Assert.Equal("later", Assert.Single(_store.GetDueReminders(Local(2027, 1, 11))).Text);
    }

    [Fact]
    public void ChangingTheDueDate_RemindsAgain()
    {
        var t = _store.Add("call back");
        _store.SetDue(t.Id, TaskDue.OnDateTime(new DateTime(2027, 1, 10, 9, 0, 0), remind: true));
        _store.MarkReminded(t.Id, Local(2027, 1, 10, 9));

        _store.SetDue(t.Id, TaskDue.OnDateTime(new DateTime(2027, 1, 11, 9, 0, 0), remind: true));

        Assert.Null(_store.Get(t.Id)!.RemindedAt);
        Assert.Single(_store.GetDueReminders(Local(2027, 1, 11, 9)));
    }

    [Theory]
    [InlineData("15:00", 15, 0)]
    [InlineData("9", 9, 0)]
    [InlineData("09.30", 9, 30)]
    [InlineData("1530", 15, 30)]
    [InlineData("930", 9, 30)]
    [InlineData("3pm", 15, 0)]
    [InlineData("3:15 PM", 15, 15)]
    [InlineData("12am", 0, 0)]
    [InlineData("12 pm", 12, 0)]
    [InlineData("11 a.m.", 11, 0)]
    [InlineData(" 7:05 ", 7, 5)]
    public void TimeOfDay_Parses(string text, int hour, int minute)
    {
        Assert.True(TimeOfDayParser.TryParse(text, out var time));
        Assert.Equal(new TimeSpan(hour, minute, 0), time);
    }

    [Theory]
    [InlineData("")]
    [InlineData("noon")]
    [InlineData("25:00")]
    [InlineData("12:60")]
    [InlineData("13pm")]
    [InlineData("0am")]
    [InlineData("1:5")]
    public void TimeOfDay_RejectsNonsense(string text) => Assert.False(TimeOfDayParser.TryParse(text, out _));
}
