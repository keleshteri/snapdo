using Microsoft.Win32;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>HKCU\Software\Microsoft\Windows\CurrentVersion\Run: programs started at sign-in, for this user only.</summary>
internal sealed class RegistryRunList : IRunList
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public string? Get(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(name) as string;
    }

    public void Set(string name, string commandLine)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        key.SetValue(name, commandLine, RegistryValueKind.String);
    }

    public void Remove(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}

internal static class StartupService
{
    /// <summary>Start with Windows for the running SnapDo.exe, or null if its path is unknown.</summary>
    public static StartupRegistration? ForThisExe() =>
        Environment.ProcessPath is { } exe ? new StartupRegistration(new RegistryRunList(), exe) : null;
}
