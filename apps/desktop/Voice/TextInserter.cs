using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using SnapDo.App.Capture;
using SnapDo.App.Interop;
using SnapDo.Core;
using SnapDo.Core.Voice;
using static SnapDo.App.Interop.NativeMethods;

namespace SnapDo.App.Voice;

/// <summary>What happened when SnapDo tried to put the words into the other app.</summary>
internal enum TypingOutcome
{
    Typed,

    /// <summary>That window isn't in front any more.</summary>
    WindowGone,

    /// <summary>The cursor is in a password box: SnapDo doesn't type there.</summary>
    PasswordBox,

    /// <summary>Windows dropped the keystrokes (usually: the app runs as administrator).</summary>
    Blocked,
}

/// <summary>
/// Voice typing: puts text where the cursor is in another app, by pasting (and then putting the clipboard
/// back) or by typing it letter by letter. Runs on the UI thread; the waits keep the message loop going.
/// </summary>
internal static class TextInserter
{
    /// <summary>How long the other app gets to read the clipboard after Ctrl+V before the old contents return.</summary>
    private static readonly TimeSpan PasteReadTime = TimeSpan.FromMilliseconds(500);
    private const int TypeBurst = 4;
    private static readonly TimeSpan TypePause = TimeSpan.FromMilliseconds(5);

    public static async Task<TypingOutcome> InsertAsync(IntPtr target, string text, TypingMethod method, ClipboardWatcher? clipboard)
    {
        // The hotkey's Ctrl/Shift may still be down: Ctrl+V would become Ctrl+Shift+V, letters would become shortcuts.
        await SelectionCapture.WaitForModifiersReleasedAsync(TimeSpan.FromMilliseconds(600));

        if (GetForegroundWindow() != target)
        {
            // The voice bar never takes the focus, so this happens only when you switched windows while speaking.
            SetForegroundWindow(target);
            await Task.Delay(60);
            if (GetForegroundWindow() != target)
            {
                return TypingOutcome.WindowGone;
            }
        }
        if (await IsPasswordBoxAsync())
        {
            return TypingOutcome.PasswordBox;
        }
        return method == TypingMethod.Type ? await TypeAsync(text) : await PasteAsync(text, clipboard);
    }

    private static async Task<TypingOutcome> PasteAsync(string text, ClipboardWatcher? clipboard)
    {
        clipboard?.Suppress(TimeSpan.FromSeconds(3)); // not a copy of yours: keep the clipboard fallback out of it
        var saved = await SelectionCapture.SnapshotClipboardAsync();
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        // Ask clipboard history, cloud clipboard and clipboard managers to skip it: it's only on the clipboard for a moment.
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", Zero());
        data.SetData("CanIncludeInClipboardHistory", Zero());
        data.SetData("CanUploadToCloudClipboard", Zero());
        await SelectionCapture.RetryAsync<object?>(() =>
        {
            Clipboard.SetDataObject(data, copy: true);
            return null;
        });
        var ours = GetClipboardSequenceNumber();

        var sent = Send([Key(VK_CONTROL, up: false), Key(VK_V, up: false), Key(VK_V, up: true), Key(VK_CONTROL, up: true)]);
        await Task.Delay(sent ? PasteReadTime : TimeSpan.Zero);

        // Put your clipboard back, unless something new was copied meanwhile.
        if (GetClipboardSequenceNumber() == ours)
        {
            clipboard?.Suppress(TimeSpan.FromSeconds(1));
            await SelectionCapture.RestoreClipboardAsync(saved);
        }
        return sent ? TypingOutcome.Typed : TypingOutcome.Blocked;
    }

    private static async Task<TypingOutcome> TypeAsync(string text)
    {
        // One key at a time with short pauses: apps such as the new Notepad mix up letters that arrive in one batch.
        var count = 0;
        foreach (var c in text)
        {
            INPUT[] keys = c switch
            {
                '\r' => [],
                // Shift+Enter: a new line in chat apps too, where Enter alone would send the message.
                '\n' => [Key(VK_SHIFT, false), Key(VK_RETURN, false), Key(VK_RETURN, true), Key(VK_SHIFT, true)],
                _ => [Unicode(c, up: false), Unicode(c, up: true)],
            };
            if (keys.Length == 0)
            {
                continue;
            }
            if (!Send(keys))
            {
                return TypingOutcome.Blocked;
            }
            if (++count % TypeBurst == 0)
            {
                await Task.Delay(TypePause);
            }
        }
        return TypingOutcome.Typed;
    }

    private static bool Send(INPUT[] inputs)
    {
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
        {
            Log.Error($"Voice typing: SendInput sent {sent}/{inputs.Length} events (error {Marshal.GetLastWin32Error()}). " +
                      "The window may be running as administrator.");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Asks UI Automation whether the focused box hides what you type. Some apps answer slowly or not at all:
    /// after a short wait the answer is "no", as it is when an app doesn't say.
    /// </summary>
    private static async Task<bool> IsPasswordBoxAsync()
    {
        var check = Task.Run(() =>
        {
            try
            {
                return AutomationElement.FocusedElement?.Current.IsPassword == true;
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
            {
                return false;
            }
        });
        var finished = await Task.WhenAny(check, Task.Delay(300));
        return finished == check && check.Result;
    }

    private static MemoryStream Zero() => new(new byte[4]);
}
