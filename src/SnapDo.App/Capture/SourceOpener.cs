using System.Diagnostics;
using System.IO;
using SnapDo.App.Interop;
using SnapDo.Core;

namespace SnapDo.App.Capture;

/// <summary>"Open" for a task: its URL in the default browser, else the app it came from.</summary>
internal static class SourceOpener
{
    public static bool CanOpen(TaskSource? source) =>
        source is not null && (SafeUrl(source.Url) is not null || !string.IsNullOrEmpty(source.ProcessName));

    public static string Describe(TaskSource source) =>
        SafeUrl(source.Url) is { } url
            ? url.StartsWith("slack:", StringComparison.Ordinal) ? "Open the message in Slack" : $"Open {url}"
            : $"Switch to {source.AppName ?? source.ProcessName}";

    public static void Open(TaskSource source)
    {
        try
        {
            if (SafeUrl(source.Url) is { } url)
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return;
            }
            if (TryActivateRunningWindow(source))
            {
                return;
            }
            if (source.ExePath is { } exe && File.Exists(exe))
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Opening source failed ({source.Label})", ex);
        }
    }

    private static bool TryActivateRunningWindow(TaskSource source)
    {
        if (string.IsNullOrEmpty(source.ProcessName))
        {
            return false;
        }

        var processes = Process.GetProcessesByName(source.ProcessName);
        try
        {
            var withWindow = processes.Where(p => p.MainWindowHandle != IntPtr.Zero).ToList();
            var best = withWindow.FirstOrDefault(p => p.MainWindowTitle == source.WindowTitle)
                       ?? withWindow.FirstOrDefault();
            if (best is null)
            {
                return false;
            }

            var hwnd = best.MainWindowHandle;
            if (NativeMethods.IsIconic(hwnd))
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
            }
            return NativeMethods.SetForegroundWindow(hwnd);
        }
        finally
        {
            foreach (var p in processes)
            {
                p.Dispose();
            }
        }
    }

    /// <summary>
    /// Only http(s) URLs and Slack message links (rebuilt from their ids) are ever opened, even if the
    /// database was edited by hand.
    /// </summary>
    private static string? SafeUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }
        if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        {
            return uri.AbsoluteUri;
        }
        return uri.Scheme == "slack" && Core.Inbox.SlackLink.Parse(url, null) is { } slack ? slack.Uri : null;
    }

    /// <summary>Opens an Inbox item's link (http(s) or a Slack message), if it is safe.</summary>
    public static bool OpenLink(string? link)
    {
        if (SafeUrl(link) is not { } url)
        {
            return false;
        }
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Opening a link failed", ex);
            return false;
        }
    }
}
