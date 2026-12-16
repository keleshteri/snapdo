using System.Diagnostics;
using System.IO;
using SnapDo.App.Interop;
using SnapDo.Core;

namespace SnapDo.App.Capture;

/// <summary>The foreground window at the moment the hotkey was pressed.</summary>
internal sealed record ForegroundApp(
    IntPtr Handle,
    int ProcessId,
    string? ProcessName,
    string? ExePath,
    string? AppName,
    string WindowTitle)
{
    public bool IsSnapDo => ProcessId == Environment.ProcessId;

    public SourceContext.BrowserKind BrowserKind => SourceContext.GetBrowserKind(ProcessName);

    public bool IsPrivateWindow => SourceContext.IsPrivateWindow(WindowTitle);

    public static ForegroundApp Current()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        var title = NativeMethods.GetWindowTitle(hwnd);
        var exePath = NativeMethods.GetProcessPath(pid);

        string? processName = exePath is null ? null : Path.GetFileNameWithoutExtension(exePath);
        if (processName is null)
        {
            try
            {
                using var process = Process.GetProcessById((int)pid);
                processName = process.ProcessName;
            }
            catch (Exception)
            {
                // Exited or protected; stays unknown.
            }
        }

        return new ForegroundApp(hwnd, (int)pid, processName, exePath, FriendlyName(exePath, processName), title);
    }

    /// <summary>The exe's own description ("Google Chrome", "Slack"), else its file name.</summary>
    private static string? FriendlyName(string? exePath, string? processName)
    {
        if (exePath is not null)
        {
            try
            {
                var description = FileVersionInfo.GetVersionInfo(exePath).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(description))
                {
                    return description;
                }
            }
            catch (Exception)
            {
                // No version info; fall back below.
            }
        }
        return processName;
    }
}
