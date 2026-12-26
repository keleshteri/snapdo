using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SnapDo.Core;

namespace SnapDo.App;

public partial class SettingsWindow : Window
{
    private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xCF, 0x22, 0x2E));

    /// <summary>A shortcut another app owns never reaches this window, so say so up front.</summary>
    private const string RecordingHint = "Esc to cancel. If nothing shows up, another app is using that shortcut.";

    private readonly App _app;
    private readonly Func<Task> _checkForUpdates;

    /// <summary>True while the code sets a checkbox, so its Checked/Unchecked handler does nothing.</summary>
    private bool _settingBoxes = true;

    public SettingsWindow(App app, Func<Task> checkForUpdates)
    {
        _app = app;
        _checkForUpdates = checkForUpdates;
        InitializeComponent();

        VersionText.Text = $"You have SnapDo {AppInfo.Version}.";
        AutoUpdateBox.IsChecked = _app.Updates.AutoCheckEnabled;

        StartWithWindowsBox.IsEnabled = _app.StartWithWindows is not null;
        StartWithWindowsBox.IsChecked = _app.StartWithWindows?.IsEnabled == true;
        _settingBoxes = false;

        ShowHotkeys();
        Closed += (_, _) => _app.ResumeHotkeys();
    }

    // ---- General ----------------------------------------------------------

    // Checked/Unchecked rather than Click, so keyboard, screen readers and UI Automation work too.
    private void OnStartWithWindowsClicked(object sender, RoutedEventArgs e)
    {
        if (_settingBoxes || _app.StartWithWindows is not { } startup)
        {
            return;
        }
        try
        {
            if (StartWithWindowsBox.IsChecked == true)
            {
                startup.Enable();
            }
            else
            {
                startup.Disable();
            }
            Log.Info($"Start with Windows: {(startup.IsEnabled ? "on" : "off")}");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            Log.Error("Couldn't change start with Windows", ex);
            MessageBox.Show(this, $"Windows didn't allow the change: {ex.Message}", "SnapDo", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        _settingBoxes = true;
        StartWithWindowsBox.IsChecked = startup.IsEnabled;
        _settingBoxes = false;
    }

    // ---- Hotkeys ----------------------------------------------------------

    private void ShowHotkeys()
    {
        AddHotkeyBox.Text = _app.AddHotkey.ToString();
        SaveHotkeyBox.Text = _app.SaveHotkey.ToString();
    }

    private void ShowHotkeyMessage(string text, bool error)
    {
        HotkeyMessage.Text = text;
        HotkeyMessage.Foreground = error ? ErrorBrush : Brushes.Gray;
    }

    private void OnHotkeyBoxFocused(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Free the shortcuts while recording, so pressing the current one reaches this box.
        _app.SuspendHotkeys();
        ((TextBox)sender).Text = "Press a shortcut…";
        ShowHotkeyMessage(RecordingHint, error: false);
    }

    private void OnHotkeyBoxUnfocused(object sender, KeyboardFocusChangedEventArgs e)
    {
        _app.ResumeHotkeys();
        ShowHotkeys();
        if (HotkeyMessage.Text == RecordingHint)
        {
            ShowHotkeyMessage(string.Empty, error: false);
        }
    }

    private void OnHotkeyBoxKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.ImeProcessed or Key.DeadCharProcessed)
        {
            return; // Wait for the main key.
        }
        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            ShowHotkeyMessage(string.Empty, error: false);
            Keyboard.ClearFocus();
            FocusManager.SetFocusedElement(this, this);
            return;
        }
        if (key == Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            e.Handled = false; // Let Tab move on.
            return;
        }

        var gesture = new HotkeyGesture(ToModifiers(Keyboard.Modifiers), (uint)KeyInterop.VirtualKeyFromKey(key));
        if (gesture.Problem is { } problem)
        {
            ShowHotkeyMessage($"{gesture}: {problem}", error: true);
            return;
        }

        var isAdd = ReferenceEquals(sender, AddHotkeyBox);
        var add = isAdd ? gesture : _app.AddHotkey;
        var save = isAdd ? _app.SaveHotkey : gesture;
        // ChangeHotkeys registers them, which also ends the recording pause.
        if (_app.ChangeHotkeys(add, save) is { } error)
        {
            _app.SuspendHotkeys(); // Still recording: keep them free.
            ShowHotkeyMessage(error, error: true);
            return;
        }
        ShowHotkeyMessage($"Saved: {gesture}", error: false);
        Keyboard.ClearFocus();
        FocusManager.SetFocusedElement(this, this);
        ShowHotkeys();
    }

    private void OnResetHotkeysClicked(object sender, RoutedEventArgs e)
    {
        if (_app.ChangeHotkeys(HotkeyGesture.DefaultAdd, HotkeyGesture.DefaultSave) is { } error)
        {
            ShowHotkeyMessage(error, error: true);
            return;
        }
        ShowHotkeys();
        ShowHotkeyMessage("Back to the defaults.", error: false);
    }

    private static HotkeyModifiers ToModifiers(ModifierKeys keys)
    {
        var modifiers = HotkeyModifiers.None;
        if (keys.HasFlag(ModifierKeys.Control)) modifiers |= HotkeyModifiers.Ctrl;
        if (keys.HasFlag(ModifierKeys.Alt)) modifiers |= HotkeyModifiers.Alt;
        if (keys.HasFlag(ModifierKeys.Shift)) modifiers |= HotkeyModifiers.Shift;
        if (keys.HasFlag(ModifierKeys.Windows)) modifiers |= HotkeyModifiers.Win;
        return modifiers;
    }

    // ---- Updates ----------------------------------------------------------

    private void OnAutoUpdateClicked(object sender, RoutedEventArgs e)
    {
        if (!_settingBoxes)
        {
            _app.Updates.AutoCheckEnabled = AutoUpdateBox.IsChecked == true;
        }
    }

    private async void OnCheckUpdatesClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button button)
        {
            button.IsEnabled = false;
            try
            {
                await _checkForUpdates();
            }
            finally
            {
                button.IsEnabled = true;
            }
        }
    }
}
