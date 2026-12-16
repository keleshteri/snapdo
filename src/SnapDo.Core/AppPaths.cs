namespace SnapDo.Core;

/// <summary>Where SnapDo keeps its data on disk.</summary>
public static class AppPaths
{
    /// <summary>Set this environment variable to use another data folder (tests, portable use).</summary>
    public const string DataDirOverrideVariable = "SNAPDO_DATA_DIR";

    /// <summary>%AppData%\SnapDo, or the folder in SNAPDO_DATA_DIR.</summary>
    public static string DataDirectory { get; } =
        Environment.GetEnvironmentVariable(DataDirOverrideVariable) is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnapDo");

    /// <summary>tasks.db inside <see cref="DataDirectory"/>.</summary>
    public static string DatabasePath { get; } = Path.Combine(DataDirectory, "tasks.db");
}
