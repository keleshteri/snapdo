using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using SnapDo.Core.Voice;

namespace SnapDo.App.Interop;

/// <summary>
/// Watches one mouse button system-wide (a low-level mouse hook) and keeps it for SnapDo: its presses don't
/// reach other apps, so the back button doesn't also go back in the browser. Create on the UI thread.
/// Clicks other programs simulate are let through.
/// </summary>
internal sealed class MouseButtonHook : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_MBUTTONUP = 0x0208;
    private const int WM_XBUTTONDOWN = 0x020B;
    private const int WM_XBUTTONUP = 0x020C;
    private const int WM_XBUTTONDBLCLK = 0x020D;
    private const uint LLMHF_INJECTED = 0x01;

    private readonly VoiceMouseButton _button;
    private readonly LowLevelMouseProc _proc; // kept alive: Windows holds only a pointer to it
    private readonly Dispatcher _dispatcher;
    private IntPtr _hook;

    public MouseButtonHook(VoiceMouseButton button)
    {
        _button = button;
        _proc = HookProc;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Could not watch the mouse button. ({new Win32Exception().Message})");
        }
    }

    /// <summary>Raised on the UI thread when the button goes down.</summary>
    public event EventHandler? Pressed;

    /// <summary>Whether the button is held right now (from the hook: Windows' own key state never sees a kept press).</summary>
    public bool IsDown { get; private set; }

    /// <summary>"the back mouse button" and so on, for messages.</summary>
    public static string Describe(VoiceMouseButton button) => button switch
    {
        VoiceMouseButton.Back => "the back mouse button",
        VoiceMouseButton.Forward => "the forward mouse button",
        VoiceMouseButton.Middle => "the middle mouse button",
        _ => "the mouse button",
    };

    private IntPtr HookProc(int code, IntPtr message, IntPtr data)
    {
        // Keep this quick: Windows drops a hook that is slow to answer.
        if (code >= 0)
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(data);
            if ((info.flags & LLMHF_INJECTED) == 0 && Matches((int)message, info.mouseData) is { } down)
            {
                if (down && !IsDown)
                {
                    IsDown = true;
                    _dispatcher.BeginInvoke(() => Pressed?.Invoke(this, EventArgs.Empty));
                }
                else if (!down)
                {
                    IsDown = false;
                }
                return 1; // kept: the app under the mouse never sees it
            }
        }
        return CallNextHookEx(_hook, code, message, data);
    }

    /// <summary>True for our button going down, false for it coming up, null for anything else.</summary>
    private bool? Matches(int message, uint mouseData)
    {
        if (_button == VoiceMouseButton.Middle)
        {
            return message switch { WM_MBUTTONDOWN => true, WM_MBUTTONUP => false, _ => null };
        }
        var which = (mouseData >> 16) & 0xFFFF; // 1: XBUTTON1 (back), 2: XBUTTON2 (forward)
        if (which != (_button == VoiceMouseButton.Back ? 1u : 2u))
        {
            return null;
        }
        return message switch { WM_XBUTTONDOWN or WM_XBUTTONDBLCLK => true, WM_XBUTTONUP => false, _ => null };
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private delegate IntPtr LowLevelMouseProc(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public int x;
        public int y;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
}
