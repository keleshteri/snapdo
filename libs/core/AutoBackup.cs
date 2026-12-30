using System.Globalization;

namespace SnapDo.Core;

/// <summary>
/// A copy of tasks.db once a day in the backups folder (backups\tasks-2026-12-28.db), keeping the newest few.
/// </summary>
public static class AutoBackup
{
    public const int Keep = 7;
    private const string Prefix = "tasks-";
    private const string Extension = ".db";

    public static string Directory => Path.Combine(AppPaths.DataDirectory, "backups");

    /// <summary>Makes today's backup unless there already is one, then removes all but the newest <see cref="Keep"/>.</summary>
    /// <returns>The new backup's path, or null if today's already existed.</returns>
    public static string? RunIfDue(TaskStore store, string directory, DateTime today, int keep = Keep)
    {
        var path = Path.Combine(directory, FileName(today));
        string? made = null;
        if (!File.Exists(path))
        {
            // Write to a temporary name first, so a half-written file never looks like a backup.
            var temp = path + ".tmp";
            store.BackupTo(temp);
            File.Move(temp, path, overwrite: true);
            made = path;
        }
        foreach (var old in List(directory).Skip(keep))
        {
            File.Delete(old);
        }
        return made;
    }

    /// <summary>Automatic backups in the folder, newest first.</summary>
    public static IReadOnlyList<string> List(string directory)
    {
        if (!System.IO.Directory.Exists(directory))
        {
            return [];
        }
        return System.IO.Directory.EnumerateFiles(directory, Prefix + "*" + Extension)
            .Where(f => DateOf(f) is not null)
            .OrderByDescending(f => DateOf(f))
            .ToList();
    }

    public static string FileName(DateTime day) =>
        Prefix + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + Extension;

    private static DateTime? DateOf(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.StartsWith(Prefix, StringComparison.Ordinal)
               && DateTime.TryParseExact(name[Prefix.Length..], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                   DateTimeStyles.None, out var day)
            ? day
            : null;
    }
}
