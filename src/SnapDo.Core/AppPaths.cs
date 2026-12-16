namespace SnapDo.Core;

/// <summary>Where SnapDo keeps its data on disk.</summary>
public static class AppPaths
{
    /// <summary>%AppData%\SnapDo</summary>
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SnapDo");

    /// <summary>%AppData%\SnapDo\tasks.db</summary>
    public static string DatabasePath { get; } = Path.Combine(DataDirectory, "tasks.db");
}
