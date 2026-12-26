using System.Text;

namespace SnapDo.Core;

/// <summary>Modifier keys, with the values Windows' RegisterHotKey uses.</summary>
[Flags]
public enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 0x0001,
    Ctrl = 0x0002,
    Shift = 0x0004,
    Win = 0x0008,
}

/// <summary>
/// A global shortcut such as Ctrl+Alt+T: modifiers plus one key (a Windows virtual-key code).
/// Stored in settings as its display text, e.g. "Ctrl+Alt+Shift+T".
/// </summary>
public sealed record HotkeyGesture(HotkeyModifiers Modifiers, uint Key)
{
    public const string AddSettingKey = "hotkey.add";
    public const string SaveSettingKey = "hotkey.save";

    /// <summary>Capture, then open the quick-add popup.</summary>
    public static readonly HotkeyGesture DefaultAdd = new(HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, 'T');

    /// <summary>Capture and save straight away.</summary>
    public static readonly HotkeyGesture DefaultSave = new(HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 'T');

    private static readonly Dictionary<uint, string> NamedKeys = new()
    {
        [0x20] = "Space",
        [0x21] = "PageUp",
        [0x22] = "PageDown",
        [0x23] = "End",
        [0x24] = "Home",
        [0x2D] = "Insert",
        [0x2E] = "Delete",
        [0xBA] = ";",
        [0xBB] = "=",
        [0xBC] = ",",
        [0xBD] = "-",
        [0xBE] = ".",
        [0xBF] = "/",
        [0xC0] = "`",
        [0xDB] = "[",
        [0xDC] = "\\",
        [0xDD] = "]",
        [0xDE] = "'",
    };

    /// <summary>The key's name, or null if SnapDo doesn't allow it as a hotkey key.</summary>
    public static string? KeyName(uint key) => key switch
    {
        >= 'A' and <= 'Z' or >= '0' and <= '9' => ((char)key).ToString(),
        >= 0x70 and <= 0x87 => $"F{key - 0x6F}",
        >= 0x60 and <= 0x69 => $"Num{key - 0x60}",
        _ => NamedKeys.GetValueOrDefault(key),
    };

    /// <summary>
    /// Why this can't be a hotkey, or null if it can. A plain key or Shift+key would break
    /// normal typing, so Ctrl, Alt or Win is required (F-keys may stand alone with any modifier).
    /// </summary>
    public string? Problem
    {
        get
        {
            if (KeyName(Key) is null)
            {
                return "Use a letter, digit, F-key or one of Space, Home, End, PageUp, PageDown, Insert, Delete or punctuation.";
            }
            var isFunctionKey = Key is >= 0x70 and <= 0x87;
            if (!isFunctionKey && (Modifiers & (HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Win)) == 0)
            {
                return "Add Ctrl, Alt or Win, so the shortcut doesn't get in the way of typing.";
            }
            return null;
        }
    }

    public bool IsValid => Problem is null;

    public override string ToString()
    {
        var text = new StringBuilder();
        if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) text.Append("Ctrl+");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) text.Append("Alt+");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) text.Append("Shift+");
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) text.Append("Win+");
        return text.Append(KeyName(Key) ?? $"0x{Key:X2}").ToString();
    }

    /// <summary>Reads text such as "Ctrl+Alt+T" (any order, any case). Null if it isn't a valid hotkey.</summary>
    public static HotkeyGesture? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        // "Ctrl++" means Ctrl and the "=" / "+" key; not supported, keep it simple.
        if (parts.Any(p => p.Length == 0))
        {
            return null;
        }

        var modifiers = HotkeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            modifiers |= part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => HotkeyModifiers.Ctrl,
                "alt" => HotkeyModifiers.Alt,
                "shift" => HotkeyModifiers.Shift,
                "win" or "windows" => HotkeyModifiers.Win,
                _ => (HotkeyModifiers)0x8000_0000, // unknown: rejected below
            };
        }
        if (((uint)modifiers & 0x8000_0000) != 0)
        {
            return null;
        }

        var keyText = parts[^1];
        uint? key = null;
        for (uint vk = 0; vk <= 0xFF && key is null; vk++)
        {
            if (string.Equals(KeyName(vk), keyText, StringComparison.OrdinalIgnoreCase))
            {
                key = vk;
            }
        }
        if (key is null)
        {
            return null;
        }
        var gesture = new HotkeyGesture(modifiers, key.Value);
        return gesture.IsValid ? gesture : null;
    }

    /// <summary>The saved hotkey, or the default when none is saved or the saved text isn't valid.</summary>
    public static HotkeyGesture Load(TaskStore store, string settingKey, HotkeyGesture fallback) =>
        Parse(store.GetSetting(settingKey)) ?? fallback;
}
