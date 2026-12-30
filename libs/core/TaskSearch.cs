namespace SnapDo.Core;

/// <summary>The task list's search box: every word must appear in the task text or where it came from.</summary>
public static class TaskSearch
{
    public static IEnumerable<TaskItem> Apply(IEnumerable<TaskItem> tasks, string? query)
    {
        var words = Words(query);
        return words.Length == 0 ? tasks : tasks.Where(t => Matches(t, words));
    }

    public static bool Matches(TaskItem task, string? query) => Matches(task, Words(query));

    private static bool Matches(TaskItem task, string[] words)
    {
        var haystack = string.Join('\n', task.Text, task.Source?.Label, task.Source?.AppName,
            task.Source?.WindowTitle, task.Source?.Url);
        return words.All(w => haystack.Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }

    private static string[] Words(string? query) =>
        string.IsNullOrWhiteSpace(query)
            ? []
            : query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
