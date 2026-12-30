using System.Windows;
using SnapDo.Core;

namespace SnapDo.App;

public enum ThemeChoice
{
    /// <summary>Light or dark, as in Windows Settings → Personalization → Colors.</summary>
    System,
    Light,
    Dark,
}

/// <summary>Light and dark mode, using WPF's Fluent theme.</summary>
internal static class AppTheme
{
    public const string SettingKey = "appearance.theme";

    public static ThemeChoice Load(TaskStore store) =>
        Enum.TryParse<ThemeChoice>(store.GetSetting(SettingKey), out var choice) ? choice : ThemeChoice.System;

    public static void Save(TaskStore store, ThemeChoice choice)
    {
        store.SetSetting(SettingKey, choice == ThemeChoice.System ? null : choice.ToString());
        Apply(choice);
    }

    public static void Apply(ThemeChoice choice) =>
        Application.Current.ThemeMode = choice switch
        {
            ThemeChoice.Light => ThemeMode.Light,
            ThemeChoice.Dark => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
}
