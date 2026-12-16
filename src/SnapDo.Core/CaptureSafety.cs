namespace SnapDo.Core;

/// <summary>
/// Decides whether it is safe to simulate Ctrl+C in the foreground app.
/// In terminals Ctrl+C with no selection interrupts the running program, so we skip it.
/// </summary>
public static class CaptureSafety
{
    private static readonly HashSet<string> TerminalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal", "OpenConsole", "conhost", "cmd", "powershell", "pwsh",
        "wsl", "wslhost", "bash", "mintty", "alacritty", "wezterm-gui", "Hyper",
        "Tabby", "ConEmu", "ConEmu64", "kitty", "putty", "MobaXterm",
    };

    /// <param name="processName">Process name without ".exe", e.g. "WindowsTerminal".</param>
    public static bool IsSafeToCopy(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return true;
        }
        var name = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;
        return !TerminalProcesses.Contains(name);
    }
}
