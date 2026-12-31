namespace SnapDo.Core.Voice;

/// <summary>A language voice input understands, and the model file (pack) that has it.</summary>
/// <param name="Code">The code tinyasr and tinylid use ("en", "fa", ...).</param>
/// <param name="Name">English name, for the settings window.</param>
/// <param name="NativeName">The language's own name.</param>
/// <param name="Pack">The recognizer model that knows it; one model may serve several languages.</param>
public sealed record VoiceLanguage(string Code, string Name, string NativeName, string Pack)
{
    public static readonly VoiceLanguage English = new("en", "English", "English", "en-fa");
    public static readonly VoiceLanguage Persian = new("fa", "Persian", "فارسی", "en-fa");
    public static readonly VoiceLanguage Arabic = new("ar", "Arabic", "العربية", "ar");
    public static readonly VoiceLanguage German = new("de", "German", "Deutsch", "fr-de");

    /// <summary>Every language SnapDo offers, in settings order.</summary>
    public static IReadOnlyList<VoiceLanguage> All { get; } = [English, Persian, Arabic, German];

    public static VoiceLanguage? Find(string? code) =>
        All.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>"English (English)" style label; just the name when both are the same.</summary>
    public string Label => Name == NativeName ? Name : $"{Name} ({NativeName})";

    /// <summary>True for languages written right to left.</summary>
    public bool IsRightToLeft => Code is "fa" or "ar";
}
