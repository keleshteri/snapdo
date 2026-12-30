using System.Windows.Automation;
using SnapDo.Core;

namespace SnapDo.App.Capture;

/// <summary>
/// Reads the address bar of a browser window with UI Automation. Read-only: it never
/// sends keys or clicks. Runs on a background thread with a timeout so a slow browser
/// can't delay the quick-add popup.
/// </summary>
internal static class BrowserUrlReader
{
    public static async Task<string?> TryReadAsync(IntPtr hwnd, SourceContext.BrowserKind kind, TimeSpan timeout)
    {
        if (kind == SourceContext.BrowserKind.None || hwnd == IntPtr.Zero)
        {
            return null;
        }

        var work = Task.Run(() => ReadAddressBar(hwnd, kind));
        if (await Task.WhenAny(work, Task.Delay(timeout)) != work)
        {
            Log.Info($"Browser URL read timed out after {timeout.TotalMilliseconds} ms");
            _ = work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return null;
        }
        return SourceContext.NormalizeUrl(await work);
    }

    private static string? ReadAddressBar(IntPtr hwnd, SourceContext.BrowserKind kind)
    {
        try
        {
            var window = AutomationElement.FromHandle(hwnd);
            Condition condition = kind == SourceContext.BrowserKind.Firefox
                ? new PropertyCondition(AutomationElement.AutomationIdProperty, "urlbar-input")
                // In Chromium browsers the toolbar comes before page content, so the first
                // edit box is the address bar. Matching by name would break in other languages.
                : new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);

            var edit = window.FindFirst(TreeScope.Descendants, condition);
            if (edit is not null && edit.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
            {
                return ((ValuePattern)pattern).Current.Value;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Reading browser URL failed", ex);
        }
        return null;
    }
}
