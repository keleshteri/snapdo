namespace SnapDo.Core.Updates;

/// <summary>
/// Swaps the running SnapDo.exe for a new one. Windows won't overwrite a running exe but does
/// let it be renamed, so the current file becomes SnapDo.exe.old and the new one takes its place.
/// The .old file is deleted the next time SnapDo starts.
/// </summary>
public static class UpdateInstaller
{
    public static string OldPath(string exePath) => exePath + ".old";

    /// <summary>True if files can be created in the exe's folder (not, say, under Program Files without admin rights).</summary>
    public static bool CanReplace(string currentExe)
    {
        try
        {
            var probe = Path.Combine(Path.GetDirectoryName(currentExe)!, $".snapdo-write-test-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <exception cref="UpdateException">The exe's folder can't be written to; nothing is changed.</exception>
    public static void Replace(string currentExe, string newExe)
    {
        var old = OldPath(currentExe);
        try
        {
            if (File.Exists(old))
            {
                File.Delete(old);
            }
            File.Move(currentExe, old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(
                $"SnapDo can't replace itself in {Path.GetDirectoryName(currentExe)}. Download the new version from the release page instead.", ex);
        }

        try
        {
            File.Move(newExe, currentExe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            File.Move(old, currentExe); // put the working version back
            throw new UpdateException("Couldn't put the new version in place, so nothing was changed.", ex);
        }
    }

    /// <summary>Deletes the previous version left by <see cref="Replace"/>. Quietly does nothing if it's still in use.</summary>
    public static void CleanUp(string currentExe)
    {
        try
        {
            var old = OldPath(currentExe);
            if (File.Exists(old))
            {
                File.Delete(old);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still locked by the exiting old process; try again next start.
        }
    }
}
