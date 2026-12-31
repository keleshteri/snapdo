namespace SnapDo.Core;

/// <summary>One entry of the "show tasks from" dropdown. A null key means all sources.</summary>
public sealed record SourceFilterOption(string? Key, string DisplayName, int Count)
{
    public string Label => $"{DisplayName} ({Count})";

    public override string ToString() => Label;
}

/// <summary>Builds the source dropdown from the task list and applies the chosen filter.</summary>
public static class SourceFilter
{
    /// <summary>"All sources" first, then each source with its task count, busiest first; typed-in tasks last.</summary>
    public static IReadOnlyList<SourceFilterOption> Options(IEnumerable<TaskItem> tasks)
    {
        var list = tasks.ToList();
        var groups = list
            .GroupBy(t => SourceTag.For(t.Source).Key)
            .Select(g =>
            {
                var tag = SourceTag.For(g.First().Source);
                return new SourceFilterOption(g.Key, tag.DisplayName, g.Count());
            })
            .OrderBy(o => o.Key == SourceTag.ManualKey)
            .ThenByDescending(o => o.Count)
            .ThenBy(o => o.DisplayName, StringComparer.CurrentCultureIgnoreCase);

        return [new SourceFilterOption(null, "All sources", list.Count), .. groups];
    }

    public static IEnumerable<TaskItem> Apply(IEnumerable<TaskItem> tasks, string? key) =>
        key is null ? tasks : tasks.Where(t => SourceTag.For(t.Source).Key == key);
}
