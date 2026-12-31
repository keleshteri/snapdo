namespace SnapDo.Core.Voice;

/// <summary>What happens to the words once you stop speaking.</summary>
public enum VoiceAction
{
    /// <summary>Save them as a task straight away (with a notification).</summary>
    Save,

    /// <summary>Open them in the quick-add popup to check first.</summary>
    Edit,
}

/// <summary>How voice typing puts the words into the other app.</summary>
public enum TypingMethod
{
    /// <summary>Paste them with Ctrl+V, then put the clipboard back. Fast, works almost everywhere.</summary>
    Paste,

    /// <summary>Type them letter by letter. Slower; for the rare app that ignores pasting.</summary>
    Type,
}

/// <summary>A mouse button you can hold to talk, instead of a shortcut.</summary>
public enum VoiceMouseButton
{
    None,

    /// <summary>The side button nearer to you (XButton1; "back" in browsers).</summary>
    Back,

    /// <summary>The side button further forward (XButton2).</summary>
    Forward,

    /// <summary>The wheel button. Middle-click then no longer works elsewhere.</summary>
    Middle,
}

/// <summary>Voice input settings, kept in the settings table.</summary>
/// <param name="Typing">Voice typing: a second hotkey types what you say into the app you're using.</param>
/// <param name="PersianCleanup">Persian ی/ک and half-spaces in what you say in Persian.</param>
/// <param name="QuietMedia">Turn other apps' sound down while you speak.</param>
/// <param name="MouseButton">A mouse button to hold to talk, or None.</param>
/// <param name="MouseTypes">True: the mouse button does voice typing; false: it makes a voice task.</param>
public sealed record VoiceSettings(
    bool Enabled,
    IReadOnlyList<VoiceLanguage> Languages,
    VoiceAction Action,
    bool Typing = true,
    TypingMethod Method = TypingMethod.Paste,
    bool PersianCleanup = true,
    bool QuietMedia = false,
    VoiceMouseButton MouseButton = VoiceMouseButton.None,
    bool MouseTypes = true)
{
    public const string EnabledKey = "voice.enabled";
    public const string LanguagesKey = "voice.languages";
    public const string ActionKey = "voice.action";
    public const string HotkeyKey = "hotkey.voice";
    public const string TypingKey = "voice.typing";
    public const string MethodKey = "voice.typing.method";
    public const string TypingHotkeyKey = "hotkey.voicetyping";
    public const string PersianCleanupKey = "voice.persian";
    public const string QuietMediaKey = "voice.quietmedia";
    public const string MouseButtonKey = "voice.mouse";
    public const string MouseActionKey = "voice.mouse.action";

    /// <summary>Hold to talk, or tap once to start and again to stop.</summary>
    public static readonly HotkeyGesture DefaultHotkey = new(HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, (uint)'V');

    /// <summary>Voice typing: hold to talk (or tap to start and again to stop); the words go where the cursor is.</summary>
    public static readonly HotkeyGesture DefaultTypingHotkey = new(HotkeyModifiers.Ctrl | HotkeyModifiers.Shift, 0x20);

    public static readonly VoiceSettings Default = new(false, [VoiceLanguage.English], VoiceAction.Save);

    public static VoiceSettings Load(TaskStore store)
    {
        var languages = ParseLanguages(store.GetSetting(LanguagesKey));
        return new VoiceSettings(
            store.GetSetting(EnabledKey) == "1",
            languages.Count > 0 ? languages : Default.Languages,
            store.GetSetting(ActionKey) == "edit" ? VoiceAction.Edit : VoiceAction.Save,
            store.GetSetting(TypingKey) != "0",
            store.GetSetting(MethodKey) == "type" ? TypingMethod.Type : TypingMethod.Paste,
            store.GetSetting(PersianCleanupKey) != "0",
            store.GetSetting(QuietMediaKey) == "1",
            store.GetSetting(MouseButtonKey) switch
            {
                "back" => VoiceMouseButton.Back,
                "forward" => VoiceMouseButton.Forward,
                "middle" => VoiceMouseButton.Middle,
                _ => VoiceMouseButton.None,
            },
            store.GetSetting(MouseActionKey) != "task");
    }

    public void Save(TaskStore store)
    {
        store.SetSetting(EnabledKey, Enabled ? "1" : null);
        store.SetSetting(LanguagesKey, string.Join(",", Languages.Select(l => l.Code)));
        store.SetSetting(ActionKey, Action == VoiceAction.Edit ? "edit" : null);
        store.SetSetting(TypingKey, Typing ? null : "0");
        store.SetSetting(MethodKey, Method == TypingMethod.Type ? "type" : null);
        store.SetSetting(PersianCleanupKey, PersianCleanup ? null : "0");
        store.SetSetting(QuietMediaKey, QuietMedia ? "1" : null);
        store.SetSetting(MouseButtonKey, MouseButton == VoiceMouseButton.None ? null : MouseButton.ToString().ToLowerInvariant());
        store.SetSetting(MouseActionKey, MouseTypes ? null : "task");
    }

    /// <summary>"en,fa" → those languages in settings order; unknown codes and repeats are dropped.</summary>
    public static IReadOnlyList<VoiceLanguage> ParseLanguages(string? text)
    {
        var codes = (text ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return VoiceLanguage.All.Where(l => codes.Contains(l.Code, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    public static HotkeyGesture LoadHotkey(TaskStore store) => HotkeyGesture.Load(store, HotkeyKey, DefaultHotkey);

    /// <summary>What you said, tidied: Persian spelling (when on and spoken in Persian), then your word fixes.</summary>
    public string Tidy(string text, VoiceLanguage? language, VoiceReplacements fixes)
    {
        if (PersianCleanup && language == VoiceLanguage.Persian)
        {
            text = PersianText.Clean(text);
        }
        return fixes.Apply(text);
    }

    public static HotkeyGesture LoadTypingHotkey(TaskStore store) => HotkeyGesture.Load(store, TypingHotkeyKey, DefaultTypingHotkey);
}
