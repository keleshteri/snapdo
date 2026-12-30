using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using SnapDo.App.Browser;
using SnapDo.App.Inbox;
using SnapDo.Core;
using SnapDo.Core.Browser;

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
        ThemeBox.SelectedIndex = (int)AppTheme.Load(_app.Store);
        InboxEnabledBox.IsChecked = _app.Inbox.Rules.Enabled;
        _settingBoxes = false;

        ShowHotkeys();
        ShowBackupInfo();
        ShowBrowserStatus();
        ShowInbox();
        ShowClickUp();
        _app.Inbox.Changed += OnInboxChanged;
        _app.ClickUp.Synced += OnClickUpSynced;
        Closed += (_, _) =>
        {
            _app.Inbox.Changed -= OnInboxChanged;
            _app.ClickUp.Synced -= OnClickUpSynced;
        };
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
        if (error)
        {
            HotkeyMessage.Foreground = ErrorBrush;
        }
        else
        {
            HotkeyMessage.ClearValue(TextBlock.ForegroundProperty);
        }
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


    // ---- Appearance -------------------------------------------------------

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_settingBoxes && ThemeBox.SelectedItem is ComboBoxItem { Tag: string tag })
        {
            AppTheme.Save(_app.Store, Enum.Parse<ThemeChoice>(tag));
        }
    }

    // ---- Your tasks -------------------------------------------------------

    private void ShowBackupInfo()
    {
        var latest = AutoBackup.List(AutoBackup.Directory).FirstOrDefault();
        BackupInfoText.Text = $"SnapDo keeps a copy of your tasks each day for the last {AutoBackup.Keep} days"
                              + (latest is null ? "." : $" (latest: {File.GetLastWriteTime(latest):g}).")
                              + " Make your own backup before moving to a new PC.";
    }

    private void ShowDataMessage(string text, bool error)
    {
        DataMessage.Text = text;
        if (error)
        {
            DataMessage.Foreground = ErrorBrush;
        }
        else
        {
            DataMessage.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    private void OnBackupClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Back up SnapDo",
            FileName = $"SnapDo backup {DateTime.Now:yyyy-MM-dd}.db",
            DefaultExt = ".db",
            Filter = "SnapDo backup (*.db)|*.db",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            _app.Store.BackupTo(dialog.FileName);
            Log.Info("Backup saved");
            ShowDataMessage($"Saved {Path.GetFileName(dialog.FileName)}.", error: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Error("Backup failed", ex);
            ShowDataMessage($"Couldn't save the backup: {ex.Message}", error: true);
        }
    }

    private void OnRestoreClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Restore SnapDo from a backup",
            Filter = "SnapDo backup (*.db)|*.db|All files (*.*)|*.*",
            InitialDirectory = Directory.Exists(AutoBackup.Directory) ? AutoBackup.Directory : null,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        if (TaskStore.CheckBackup(dialog.FileName) is { } problem)
        {
            ShowDataMessage($"Can't restore {Path.GetFileName(dialog.FileName)}: {problem}", error: true);
            return;
        }
        var answer = MessageBox.Show(this,
            $"Replace all your tasks and settings with the ones in {Path.GetFileName(dialog.FileName)}?\n\n" +
            "SnapDo saves a copy of what you have now in the backups folder first.",
            "Restore backup", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK)
        {
            return;
        }
        try
        {
            var safety = Path.Combine(AutoBackup.Directory, $"before-restore-{DateTime.Now:yyyy-MM-dd-HHmmss}.db");
            _app.Store.BackupTo(safety);
            _app.Store.RestoreFrom(dialog.FileName);
            Log.Info("Restored from a backup");
            _app.AfterRestore();
            ShowDataMessage($"Restored. Your previous tasks are in {Path.GetFileName(safety)} in the backups folder.", error: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Error("Restore failed", ex);
            ShowDataMessage($"Couldn't restore: {ex.Message}", error: true);
        }
    }

    private void OnExportClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export tasks",
            FileName = $"SnapDo tasks {DateTime.Now:yyyy-MM-dd}.csv",
            DefaultExt = ".csv",
            Filter = "CSV (*.csv)|*.csv",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            var tasks = _app.Store.GetAll();
            TaskExport.WriteCsv(dialog.FileName, tasks);
            ShowDataMessage($"Exported {tasks.Count} tasks to {Path.GetFileName(dialog.FileName)}.", error: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Export failed", ex);
            ShowDataMessage($"Couldn't export: {ex.Message}", error: true);
        }
    }

    private void OnOpenBackupsClicked(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AutoBackup.Directory);
        OpenFolder(AutoBackup.Directory);
    }

    private static void OpenFolder(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });

    // ---- Browser extension ------------------------------------------------

    private void ShowBrowserStatus(bool justConnected = false)
    {
        var connected = BrowserSetup.IsConnected;
        BrowserStatusText.Text = connected ? "✓ Chrome and Edge can reach SnapDo." : "Not connected.";
        ConnectBrowserButton.Content = connected ? "Reconnect" : "Connect browsers";
        DisconnectBrowserButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        ExtensionPathBox.Text = BrowserSetup.ExtensionDirectory;
        // Store buttons appear once the extension is listed (its store IDs are set in NativeHostRegistration).
        ChromeStoreButton.Visibility = NativeHostRegistration.ChromeWebStoreUrl is null ? Visibility.Collapsed : Visibility.Visible;
        EdgeStoreButton.Visibility = NativeHostRegistration.EdgeAddonsUrl is null ? Visibility.Collapsed : Visibility.Visible;
        StoreLinksPanel.Visibility = NativeHostRegistration.ChromeWebStoreUrl is null && NativeHostRegistration.EdgeAddonsUrl is null
            ? Visibility.Collapsed : Visibility.Visible;
        BrowserStepsPanel.Visibility = connected && (justConnected || BrowserStepsPanel.IsVisible) ? Visibility.Visible : Visibility.Collapsed;
        if (connected && !justConnected && BrowserStepsPanel.Visibility == Visibility.Collapsed)
        {
            BrowserStatusText.Text += " Click Reconnect to see how to add the extension again.";
        }
    }

    private void OnConnectBrowserClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            BrowserSetup.Connect();
            Log.Info("Browser extension connected");
            ShowBrowserStatus(justConnected: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            Log.Error("Couldn't connect the browsers", ex);
            BrowserStatusText.Text = $"Couldn't connect: {ex.Message}";
        }
    }

    private void OnDisconnectBrowserClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            BrowserSetup.Disconnect();
            Log.Info("Browser extension disconnected");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Error("Couldn't disconnect the browsers", ex);
        }
        BrowserStepsPanel.Visibility = Visibility.Collapsed;
        ShowBrowserStatus();
        BrowserStatusText.Text = "Disconnected. You can also remove the extension from the browser.";
    }

    private void OnOpenExtensionFolderClicked(object sender, RoutedEventArgs e) => OpenFolder(BrowserSetup.ExtensionDirectory);

    private void OnChromeStoreClicked(object sender, RoutedEventArgs e) => OpenStorePage(NativeHostRegistration.ChromeWebStoreUrl);

    private void OnEdgeStoreClicked(object sender, RoutedEventArgs e) => OpenStorePage(NativeHostRegistration.EdgeAddonsUrl);

    private static void OpenStorePage(Uri? url)
    {
        if (url is not null)
        {
            Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        }
    }

    private void OnCopyExtensionPathClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(BrowserSetup.ExtensionDirectory);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // The clipboard is busy; the path is still in the box to copy by hand.
        }
    }

    // ---- Inbox ------------------------------------------------------------

    private void OnInboxChanged(object? sender, EventArgs e) => ShowInboxState();

    private void ShowInbox()
    {
        InboxAppsList.ItemsSource = _app.Inbox.KnownApps().Select(a => new InboxAppRow(a, _app.Inbox.Rules)).ToList();
        InboxAppsList.IsEnabled = _app.Inbox.Rules.Enabled;
        ShowInboxState();
    }

    private void ShowInboxState()
    {
        InboxStateText.Text = _app.Inbox.State switch
        {
            InboxState.Running => "✓ Collecting. New notifications appear in the Inbox tab.",
            InboxState.Denied => "Windows hasn't allowed notification access: Windows Settings → Privacy & security → Notifications.",
            InboxState.Failing => "Can't read notifications right now; SnapDo keeps trying.",
            _ => "Off.",
        };
    }

    private async void OnInboxEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_settingBoxes)
        {
            return;
        }
        if (InboxEnabledBox.IsChecked == true)
        {
            await _app.Inbox.EnableAsync();
        }
        else
        {
            _app.Inbox.Disable();
        }
        ShowInbox();
    }

    // ---- ClickUp ----------------------------------------------------------

    private void OnClickUpSynced(object? sender, EventArgs e) => ShowClickUp();

    private void ShowClickUp()
    {
        var accounts = _app.ClickUp.Accounts;
        ClickUpAccountsList.ItemsSource = accounts.Select(a => new ClickUpAccountRow(a, _app.ClickUp.SetWriteBack)).ToList();
        SyncClickUpButton.Visibility = accounts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var (pending, error) = _app.ClickUp.Pending;
        ClickUpPendingText.Visibility = pending > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClickUpPendingText.Text = (pending == 1 ? "1 change is waiting to be sent to ClickUp." : $"{pending} changes are waiting to be sent to ClickUp.")
                                  + (error is null ? string.Empty : $" Last problem: {error}");
    }

    private void ShowClickUpMessage(string text, bool error)
    {
        ClickUpMessage.Text = text;
        if (error)
        {
            ClickUpMessage.Foreground = ErrorBrush;
        }
        else
        {
            ClickUpMessage.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    private async void OnAddClickUpClicked(object sender, RoutedEventArgs e)
    {
        var token = ClickUpTokenBox.Password;
        AddClickUpButton.IsEnabled = false;
        ShowClickUpMessage("Checking the token…", error: false);
        try
        {
            var (account, error) = await _app.ClickUp.AddAccountAsync(token);
            if (account is null)
            {
                ShowClickUpMessage(error ?? "Couldn't add the account.", error: true);
                return;
            }
            ClickUpTokenBox.Clear();
            ShowClickUpMessage($"Added {account.Label}. Tasks assigned to you will appear in your list.", error: false);
            ShowClickUp();
        }
        finally
        {
            AddClickUpButton.IsEnabled = true;
        }
    }

    private void OnRemoveClickUpClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id })
        {
            return;
        }
        var answer = MessageBox.Show(this,
            "Remove this ClickUp account from SnapDo?\n\nIts saved token is deleted. Tasks it already added stay in your list.",
            "Remove ClickUp account", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.OK)
        {
            _app.ClickUp.RemoveAccount(id);
            ShowClickUpMessage("Removed.", error: false);
        }
    }

    private async void OnSyncClickUpClicked(object sender, RoutedEventArgs e)
    {
        SyncClickUpButton.IsEnabled = false;
        ShowClickUpMessage("Syncing…", error: false);
        try
        {
            await _app.ClickUp.SyncAllAsync();
            var failed = _app.ClickUp.Accounts.Any(a => a.LastError is not null);
            ShowClickUpMessage(failed ? "Some accounts couldn't sync; see above." : "Up to date.", error: failed);
        }
        finally
        {
            SyncClickUpButton.IsEnabled = true;
        }
    }

    private void OnClickUpTokenHelpClicked(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://app.clickup.com/settings/apps") { UseShellExecute = true });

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
