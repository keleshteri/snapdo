namespace SnapDo.Core.Voice;

/// <summary>What happens to the words once you stop speaking.</summary>
public enum VoiceAction
{
    /// <summary>Save them as a task straight away (with a notification).</summary>
    Save,

    /// <summary>Open them in the quick-add popup to check first.</summary>
    Edit,
}

/// <summary>Voice input settings, kept in the settings table.</summary>
public sealed record VoiceSettings(bool Enabled, IReadOnlyList<VoiceLanguage> Languages, VoiceAction Action)
{
    public const string EnabledKey = "voice.enabled";
    public const string LanguagesKey = "voice.languages";
    public const string ActionKey = "voice.action";
    public const string HotkeyKey = "hotkey.voice";

    /// <summary>Hold to talk, or tap once to start and again to stop.</summary>
    public static readonly HotkeyGesture DefaultHotkey = new(HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, (uint)'V');

    public static readonly VoiceSettings Default = new(false, [VoiceLanguage.English], VoiceAction.Save);

    public static VoiceSettings Load(TaskStore store)
    {
        var languages = ParseLanguages(store.GetSetting(LanguagesKey));
        return new VoiceSettings(
            store.GetSetting(EnabledKey) == "1",
            languages.Count > 0 ? languages : Default.Languages,
            store.GetSetting(ActionKey) == "edit" ? VoiceAction.Edit : VoiceAction.Save);
    }

    public void Save(TaskStore store)
    {
        store.SetSetting(EnabledKey, Enabled ? "1" : null);
        store.SetSetting(LanguagesKey, string.Join(",", Languages.Select(l => l.Code)));
        store.SetSetting(ActionKey, Action == VoiceAction.Edit ? "edit" : null);
    }

    /// <summary>"en,fa" → those languages in settings order; unknown codes and repeats are dropped.</summary>
    public static IReadOnlyList<VoiceLanguage> ParseLanguages(string? text)
    {
        var codes = (text ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return VoiceLanguage.All.Where(l => codes.Contains(l.Code, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    public static HotkeyGesture LoadHotkey(TaskStore store) => HotkeyGesture.Load(store, HotkeyKey, DefaultHotkey);
}
