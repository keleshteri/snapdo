namespace SnapDo.Core.Updates;

/// <summary>
/// A SnapDo installed with the installer (installer/SnapDo.iss) has an entry in Settings > Apps. The built-in
/// updater swaps the exe in place, so it also updates the version that entry shows.
/// </summary>
public static class InstalledCopy
{
    /// <summary>The installer's AppId. Never change it (it is in installer/SnapDo.iss too).</summary>
    public const string AppId = "{26FE4A2D-C727-4222-B459-19276361BB7B}";

    /// <summary>Under HKCU: the installer installs for the current user only.</summary>
    public const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppId + "_is1";

    /// <summary>True if the installer's InstallLocation is the folder of <paramref name="exePath"/>.</summary>
    public static bool IsThisCopy(string? installLocation, string exePath)
    {
        if (string.IsNullOrWhiteSpace(installLocation) || Path.GetDirectoryName(exePath) is not { } exeDir)
        {
            return false;
        }
        try
        {
            return string.Equals(Normalize(installLocation), Normalize(exeDir), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim().Trim('"')));
}
