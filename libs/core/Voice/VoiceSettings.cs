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

/// <summary>Voice input settings, kept in the settings table.</summary>
/// <param name="Typing">Voice typing: a second hotkey types what you say into the app you're using.</param>
public sealed record VoiceSettings(
    bool Enabled,
    IReadOnlyList<VoiceLanguage> Languages,
    VoiceAction Action,
    bool Typing = true,
    TypingMethod Method = TypingMethod.Paste)
{
    public const string EnabledKey = "voice.enabled";
    public const string LanguagesKey = "voice.languages";
    public const string ActionKey = "voice.action";
    public const string HotkeyKey = "hotkey.voice";
    public const string TypingKey = "voice.typing";
    public const string MethodKey = "voice.typing.method";
    public const string TypingHotkeyKey = "hotkey.voicetyping";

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
            store.GetSetting(MethodKey) == "type" ? TypingMethod.Type : TypingMethod.Paste);
    }

    public void Save(TaskStore store)
    {
        store.SetSetting(EnabledKey, Enabled ? "1" : null);
        store.SetSetting(LanguagesKey, string.Join(",", Languages.Select(l => l.Code)));
        store.SetSetting(ActionKey, Action == VoiceAction.Edit ? "edit" : null);
        store.SetSetting(TypingKey, Typing ? null : "0");
        store.SetSetting(MethodKey, Method == TypingMethod.Type ? "type" : null);
    }

    /// <summary>"en,fa" → those languages in settings order; unknown codes and repeats are dropped.</summary>
    public static IReadOnlyList<VoiceLanguage> ParseLanguages(string? text)
    {
        var codes = (text ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return VoiceLanguage.All.Where(l => codes.Contains(l.Code, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    public static HotkeyGesture LoadHotkey(TaskStore store) => HotkeyGesture.Load(store, HotkeyKey, DefaultHotkey);

    public static HotkeyGesture LoadTypingHotkey(TaskStore store) => HotkeyGesture.Load(store, TypingHotkeyKey, DefaultTypingHotkey);
}
