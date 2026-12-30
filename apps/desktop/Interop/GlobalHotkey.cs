using System.ComponentModel;
using System.Windows.Interop;
using static SnapDo.App.Interop.NativeMethods;

namespace SnapDo.App.Interop;

/// <summary>
/// A system-wide hotkey registered with RegisterHotKey on a hidden message-only window.
/// Must be created on the UI thread.
/// </summary>
internal sealed class GlobalHotkey : IDisposable
{
    private const int HotkeyId = 0x5D0;

    private readonly HwndSource _source;
    private bool _registered;

    public GlobalHotkey(uint modifiers, uint virtualKey, string displayName)
    {
        DisplayName = displayName;
        _source = new HwndSource(new HwndSourceParameters("SnapDo.Hotkey")
        {
            ParentWindow = HWND_MESSAGE,
            WindowStyle = 0,
        });
        _source.AddHook(WndProc);

        _registered = RegisterHotKey(_source.Handle, HotkeyId, modifiers | MOD_NOREPEAT, virtualKey);
        if (!_registered)
        {
            var error = new Win32Exception();
            _source.Dispose();
            throw new InvalidOperationException(
                $"Could not register {displayName}. Another app is probably using it. ({error.Message})", error);
        }
    }

    public string DisplayName { get; }

    public event EventHandler? Pressed;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            Pressed?.Invoke(this, EventArgs.Empty);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_registered)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _registered = false;
        }
        _source.Dispose();
    }
}
