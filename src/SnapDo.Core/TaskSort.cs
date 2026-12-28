namespace SnapDo.Core;

public enum TaskSortOrder
{
    /// <summary>Open tasks newest first, then done tasks.</summary>
    Newest,

    /// <summary>Open tasks by due date (soonest first, no date last), then done tasks.</summary>
    DueDate,
}

public static class TaskSort
{
    public const string SettingKey = "list.sort";

    public static IEnumerable<TaskItem> Apply(IEnumerable<TaskItem> tasks, TaskSortOrder order)
    {
        var byDone = tasks.OrderBy(t => t.IsDone);
        return order switch
        {
            TaskSortOrder.DueDate => byDone
                .ThenBy(t => t.IsDone || t.Due is null)
                .ThenBy(t => t.IsDone ? DateTimeOffset.MaxValue : DueSortKey(t.Due))
                .ThenByDescending(t => t.IsDone ? t.CompletedAt ?? t.CreatedAt : t.CreatedAt),
            _ => byDone.ThenByDescending(t => t.CreatedAt),
        };
    }

    /// <summary>A date-only task sorts at the end of its day, after that day's timed tasks.</summary>
    private static DateTimeOffset DueSortKey(TaskDue? due) =>
        due is null ? DateTimeOffset.MaxValue
        : due.HasTime ? due.At
        : due.At.AddDays(1).AddTicks(-1);

    public static TaskSortOrder Load(TaskStore store) =>
        Enum.TryParse<TaskSortOrder>(store.GetSetting(SettingKey), out var order) ? order : TaskSortOrder.Newest;

    public static void Save(TaskStore store, TaskSortOrder order) =>
        store.SetSetting(SettingKey, order == TaskSortOrder.Newest ? null : order.ToString());
}
