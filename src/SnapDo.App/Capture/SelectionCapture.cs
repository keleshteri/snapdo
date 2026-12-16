using System.Runtime.InteropServices;
using System.Windows;
using SnapDo.App.Interop;
using SnapDo.Core;
using static SnapDo.App.Interop.NativeMethods;

namespace SnapDo.App.Capture;

/// <summary>
/// Reads the currently selected text in the foreground app by simulating Ctrl+C,
/// then puts the user's previous clipboard contents back.
/// Runs on the UI (STA) thread; waits are async so the message loop keeps pumping.
/// </summary>
internal static class SelectionCapture
{
    private static readonly ushort[] Modifiers = [VK_CONTROL, VK_MENU, VK_SHIFT, VK_LWIN, VK_RWIN];

    /// <returns>The selected text, or null if nothing was selected / the app didn't copy.</returns>
    public static async Task<string?> CaptureAsync()
    {
        // 1. The user is still holding Ctrl+Alt from the hotkey; Ctrl+C would become Ctrl+Alt+C.
        await WaitForModifiersReleasedAsync(TimeSpan.FromMilliseconds(600));

        // 2. Save what's on the clipboard now.
        var saved = await SnapshotClipboardAsync();

        try
        {
            // 3. Copy the selection and wait for the clipboard to change.
            var before = GetClipboardSequenceNumber();
            SendCtrlC();

            var deadline = DateTime.UtcNow.AddMilliseconds(500);
            while (GetClipboardSequenceNumber() == before && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }
            if (GetClipboardSequenceNumber() == before)
            {
                return null; // Nothing selected, or the app ignored Ctrl+C.
            }

            // The source app may still be writing; give it a moment and read with retries.
            await Task.Delay(30);
            return await RetryAsync(() => Clipboard.ContainsText() ? Clipboard.GetText() : null);
        }
        finally
        {
            // 4. Put the user's clipboard back.
            await RestoreClipboardAsync(saved);
        }
    }

    private static async Task WaitForModifiersReleasedAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (Modifiers.Any(IsKeyDown) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(15);
        }

        // Still held (user is slow to let go): release them for the target app.
        var stillDown = Modifiers.Where(IsKeyDown).Select(vk => Key(vk, up: true)).ToArray();
        if (stillDown.Length > 0)
        {
            SendInput((uint)stillDown.Length, stillDown, Marshal.SizeOf<INPUT>());
        }
    }

    private static void SendCtrlC()
    {
        INPUT[] inputs =
        [
            Key(VK_CONTROL, up: false),
            Key(VK_C, up: false),
            Key(VK_C, up: true),
            Key(VK_CONTROL, up: true),
        ];
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
        {
            Log.Error($"SendInput sent {sent}/{inputs.Length} events (error {Marshal.GetLastWin32Error()}). " +
                      "The target window may be running as administrator.");
        }
    }

    private static async Task<DataObject?> SnapshotClipboardAsync()
    {
        var source = await RetryAsync(Clipboard.GetDataObject);
        if (source is null)
        {
            return null;
        }

        var copy = new DataObject();
        foreach (var format in source.GetFormats(autoConvert: false))
        {
            try
            {
                var data = source.GetData(format, autoConvert: false);
                if (data is not null)
                {
                    copy.SetData(format, data, autoConvert: false);
                }
            }
            catch (Exception)
            {
                // Some formats (delay-rendered, private) can't be read; skip them.
            }
        }
        return copy;
    }

    private static async Task RestoreClipboardAsync(DataObject? saved)
    {
        await RetryAsync<object?>(() =>
        {
            if (saved is null || saved.GetFormats(autoConvert: false).Length == 0)
            {
                Clipboard.Clear();
            }
            else
            {
                Clipboard.SetDataObject(saved, copy: true);
            }
            return null;
        });
    }

    /// <summary>The clipboard is a shared lock; another app may hold it briefly.</summary>
    private static async Task<T?> RetryAsync<T>(Func<T?> action, int attempts = 10)
    {
        for (var i = 1; ; i++)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (ex is ExternalException && i < attempts)
            {
                await Task.Delay(25);
            }
            catch (Exception ex)
            {
                Log.Error("Clipboard access failed", ex);
                return default;
            }
        }
    }
}
