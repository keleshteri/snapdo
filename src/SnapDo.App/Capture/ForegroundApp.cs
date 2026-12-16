using System.Diagnostics;
using SnapDo.App.Interop;

namespace SnapDo.App.Capture;

/// <summary>Who owned the foreground window when the hotkey was pressed.</summary>
internal sealed record ForegroundApp(IntPtr Handle, int ProcessId, string? ProcessName)
{
    public bool IsSnapDo => ProcessId == Environment.ProcessId;

    public static ForegroundApp Current()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);

        string? name = null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch (Exception)
        {
            // Process may have exited, or be protected; name stays unknown.
        }
        return new ForegroundApp(hwnd, (int)pid, name);
    }
}
