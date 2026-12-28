using System.Globalization;
using System.Text;

namespace SnapDo.Core;

/// <summary>Writes tasks as CSV (UTF-8 with BOM, so Excel reads accents and emoji correctly).</summary>
public static class TaskExport
{
    private static readonly string[] Header =
        ["Id", "Task", "Done", "Created", "Completed", "Due", "Due time", "Reminder", "App", "Window title", "URL"];

    public static string ToCsv(IEnumerable<TaskItem> tasks)
    {
        var sb = new StringBuilder();
        AppendRow(sb, Header);
        foreach (var t in tasks)
        {
            AppendRow(sb,
            [
                t.Id.ToString(CultureInfo.InvariantCulture),
                t.Text,
                t.IsDone ? "yes" : "no",
                Local(t.CreatedAt),
                t.CompletedAt is { } done ? Local(done) : string.Empty,
                t.Due?.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
                t.Due is { HasTime: true } due ? due.At.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) : string.Empty,
                t.Due?.ReminderAt is { } remind ? Local(remind) : string.Empty,
                t.Source?.AppName ?? string.Empty,
                t.Source?.WindowTitle ?? string.Empty,
                t.Source?.Url ?? string.Empty,
            ]);
        }
        return sb.ToString();
    }

    public static void WriteCsv(string path, IEnumerable<TaskItem> tasks) =>
        File.WriteAllText(path, ToCsv(tasks), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

    private static string Local(DateTimeOffset value) =>
        value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static void AppendRow(StringBuilder sb, IEnumerable<string> fields)
    {
        sb.AppendJoin(',', fields.Select(Escape));
        sb.Append("\r\n");
    }

    /// <summary>Quotes a field if needed. A leading =, +, - or @ gets an apostrophe so spreadsheets don't run it as a formula.</summary>
    internal static string Escape(string field)
    {
        if (field.Length > 0 && field[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            field = "'" + field;
        }
        return field.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + field.Replace("\"", "\"\"") + "\""
            : field;
    }
}
