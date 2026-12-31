namespace SnapDo.Core;

/// <summary>A per-user list of programs Windows starts at sign-in (HKCU\...\Run), as name → command line.</summary>
public interface IRunList
{
    string? Get(string name);
    void Set(string name, string commandLine);
    void Remove(string name);
}

/// <summary>Start SnapDo when you sign in to Windows.</summary>
public sealed class StartupRegistration(IRunList runList, string exePath)
{
    public const string EntryName = "SnapDo";

    /// <summary>Passed when Windows starts SnapDo at sign-in: start quietly in the tray.</summary>
    public const string StartupArgument = "--startup";

    public string CommandLine => $"\"{exePath}\" {StartupArgument}";

    /// <summary>True if there is a SnapDo entry, even one pointing at an older location.</summary>
    public bool IsEnabled => runList.Get(EntryName) is not null;

    public void Enable() => runList.Set(EntryName, CommandLine);

    public void Disable() => runList.Remove(EntryName);

    /// <summary>
    /// If SnapDo starts with Windows but the entry points somewhere else (the exe was moved),
    /// points it at this exe. Never turns it on by itself.
    /// </summary>
    /// <returns>True if the entry was changed.</returns>
    public bool Repair()
    {
        var current = runList.Get(EntryName);
        if (current is null || current == CommandLine)
        {
            return false;
        }
        runList.Set(EntryName, CommandLine);
        return true;
    }
}
