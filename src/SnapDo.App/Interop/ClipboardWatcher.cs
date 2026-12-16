using System.Runtime.InteropServices;
using System.Windows.Interop;
using static SnapDo.App.Interop.NativeMethods;

namespace SnapDo.App.Interop;

/// <summary>
/// Remembers when the user last copied something, using AddClipboardFormatListener.
/// SnapDo's own Ctrl+C and clipboard restore are ignored by calling <see cref="Suppress"/>.
/// </summary>
internal sealed class ClipboardWatcher : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;

    private readonly HwndSource _source;
    private DateTimeOffset _suppressUntil = DateTimeOffset.MinValue;

    public ClipboardWatcher()
    {
        _source = new HwndSource(new HwndSourceParameters("SnapDo.ClipboardWatcher")
        {
            ParentWindow = HWND_MESSAGE,
            WindowStyle = 0,
        });
        _source.AddHook(WndProc);
        if (!AddClipboardFormatListener(_source.Handle))
        {
            SnapDo.Core.Log.Error($"AddClipboardFormatListener failed ({Marshal.GetLastWin32Error()}); clipboard fallback disabled.");
        }
    }

    /// <summary>When the user last changed the clipboard, or null if not since SnapDo started.</summary>
    public DateTimeOffset? LastUserCopyAt { get; private set; }

    /// <summary>Ignore clipboard changes for a while (SnapDo is about to change the clipboard itself).</summary>
    public void Suppress(TimeSpan duration) => _suppressUntil = DateTimeOffset.UtcNow + duration;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            if (DateTimeOffset.UtcNow > _suppressUntil)
            {
                LastUserCopyAt = DateTimeOffset.UtcNow;
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        RemoveClipboardFormatListener(_source.Handle);
        _source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
