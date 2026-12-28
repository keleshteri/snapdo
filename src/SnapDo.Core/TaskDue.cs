using System.Globalization;

namespace SnapDo.Core;

/// <summary>
/// When a task is due. <see cref="At"/> is local time; without a time only its date counts.
/// A reminder fires at the due time, or at <see cref="DefaultReminderTime"/> on the due day.
/// </summary>
public sealed record TaskDue(DateTimeOffset At, bool HasTime, bool Remind)
{
    /// <summary>When a date-only task's reminder fires, on its due day.</summary>
    public static readonly TimeSpan DefaultReminderTime = TimeSpan.FromHours(9);

    /// <summary>A due date without a time (local midnight of that day).</summary>
    public static TaskDue OnDate(DateTime date, bool remind = false) =>
        new(new DateTimeOffset(date.Date, TimeZoneInfo.Local.GetUtcOffset(date.Date)), false, remind);

    /// <summary>A due date and time, read as local time.</summary>
    public static TaskDue OnDateTime(DateTime localDateTime, bool remind = false)
    {
        var local = DateTime.SpecifyKind(localDateTime, DateTimeKind.Unspecified);
        return new(new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)), true, remind);
    }

    /// <summary>The local due day.</summary>
    public DateTime Date => At.ToLocalTime().Date;

    /// <summary>When the reminder fires, or null without one.</summary>
    public DateTimeOffset? ReminderAt
    {
        get
        {
            if (!Remind)
            {
                return null;
            }
            if (HasTime)
            {
                return At;
            }
            var local = Date + DefaultReminderTime;
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        }
    }

    /// <summary>Past due: a date-only task once its day has ended, a timed one once its time has passed.</summary>
    public bool IsOverdue(DateTimeOffset now) =>
        HasTime ? At <= now : Date < now.ToLocalTime().Date;

    /// <summary>"Today", "Tomorrow 15:00", "Mon 3 Feb", "3 Feb 2027 09:30"…</summary>
    public string Describe(DateTimeOffset now, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var today = now.ToLocalTime().Date;
        var day = Date;
        var days = (day - today).Days;
        var dayText = days switch
        {
            0 => "Today",
            1 => "Tomorrow",
            -1 => "Yesterday",
            > 1 and < 7 => day.ToString("dddd", culture),
            _ when day.Year == today.Year => day.ToString("ddd d MMM", culture),
            _ => day.ToString("d MMM yyyy", culture),
        };
        return HasTime ? $"{dayText} {At.ToLocalTime().ToString("t", culture)}" : dayText;
    }
}
