using System.IO;
using System.Windows;
using System.Windows.Threading;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using SnapDo.App.Capture;
using SnapDo.App.Interop;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>
/// Tray-first app: no main window at startup beyond a first-run hint, only a tray icon.
/// Ctrl+Alt+T captures the selected text in any app and opens the quick-add popup.
/// </summary>
public partial class App : Application
{
    private const string SingleInstanceMutexName = "SnapDo.SingleInstance";

    private Mutex? _singleInstance;
    private TaskbarIcon? _trayIcon;
    private GlobalHotkey? _hotkey;
    private GlobalHotkey? _quickSaveHotkey;
    private ClipboardWatcher? _clipboard;
    private MainWindow? _mainWindow;
    private QuickAddWindow? _quickAdd;
    private SettingsWindow? _settings;
    private UpdateWindow? _updateWindow;
    private bool _capturing;
    private bool _notificationIsUpdate;

    /// <summary>Passed to the new version when SnapDo restarts after updating itself.</summary>
    private const string AfterUpdateArgument = "--after-update";

    public TaskStore Store { get; private set; } = null!;
    public UpdateService Updates { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
        var afterUpdate = e.Args.Contains(AfterUpdateArgument);

        _singleInstance = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance && afterUpdate)
        {
            // The old version is still shutting down: wait for it to let go.
            try
            {
                isFirstInstance = _singleInstance.WaitOne(TimeSpan.FromSeconds(15));
            }
            catch (AbandonedMutexException)
            {
                isFirstInstance = true;
            }
        }
        if (!isFirstInstance)
        {
            MessageBox.Show("SnapDo is already running. Look for its icon in the system tray.", "SnapDo");
            Shutdown();
            return;
        }

        Store = new TaskStore(AppPaths.DatabasePath);
        Store.Initialize();

        _trayIcon = (TaskbarIcon)FindResource("TrayIcon");
        _trayIcon.TrayMouseDoubleClick += (_, _) => ShowMainWindow();
        _trayIcon.ForceCreate();

        _clipboard = new ClipboardWatcher();
        RegisterHotkeys();

        RemoveOldTodoistToken();
        Log.Info($"SnapDo {AppInfo.Version} started" + (afterUpdate ? " (just updated)" : string.Empty));

        Updates = new UpdateService(Store);
        Updates.UpdateFound += OnUpdateFound;
        Updates.AvailableChanged += (_, _) => UpdateTrayMenu();
        _trayIcon.TrayBalloonTipClicked += (_, _) =>
        {
            if (_notificationIsUpdate && Updates.Available is { } update)
            {
                ShowUpdateWindow(update);
            }
        };
        Updates.Start();

        ShowMainWindow();
        if (afterUpdate)
        {
            ShowNotification($"SnapDo updated to {AppInfo.Version} ✓", "Your tasks and settings are kept.", NotificationIcon.Info);
        }
    }

    private void ShowNotification(string title, string message, NotificationIcon icon, bool isUpdate = false)
    {
        _notificationIsUpdate = isUpdate;
        _trayIcon?.ShowNotification(title, message, icon);
    }

    private void OnUpdateFound(object? sender, Core.Updates.UpdateInfo update) =>
        ShowNotification($"SnapDo {update.Version} is available", "Click here to see what's new and update.",
            NotificationIcon.Info, isUpdate: true);

    private void UpdateTrayMenu()
    {
        UpdateMenuItem.Header = Updates.Available is { } update ? $"Update to {update.Version}…" : "Check for updates…";
        UpdateMenuItem.FontWeight = Updates.Available is null ? FontWeights.Normal : FontWeights.SemiBold;
        _mainWindow?.ShowUpdate(Updates.Available);
    }

    private System.Windows.Controls.MenuItem UpdateMenuItem =>
        (System.Windows.Controls.MenuItem)_trayIcon!.ContextMenu!.Items
            .OfType<System.Windows.Controls.MenuItem>().First(i => i.Name == "UpdateMenuItem");

    private async void OnUpdateMenuClicked(object sender, RoutedEventArgs e) => await CheckForUpdatesInteractiveAsync();

    /// <summary>"Check for updates": shows the update, or says this is the latest version.</summary>
    public async Task CheckForUpdatesInteractiveAsync()
    {
        if (Updates.Available is { } known)
        {
            ShowUpdateWindow(known);
            return;
        }
        try
        {
            if (await Updates.CheckAsync(userAsked: true) is { } update)
            {
                ShowUpdateWindow(update);
            }
            else
            {
                ShowNotification("SnapDo is up to date", $"You have the latest version, {AppInfo.Version}.", NotificationIcon.Info);
            }
        }
        catch (Core.Updates.UpdateException ex)
        {
            ShowNotification("Couldn't check for updates", ex.Message, NotificationIcon.Warning);
        }
    }

    public void ShowUpdateWindow(Core.Updates.UpdateInfo update)
    {
        if (_updateWindow is null)
        {
            _updateWindow = new UpdateWindow(Updates, update, RestartAfterUpdate);
            _updateWindow.Closed += (_, _) => _updateWindow = null;
            _updateWindow.Show();
        }
        _updateWindow.Activate();
    }

    /// <summary>Starts the freshly installed exe and exits this (old) one.</summary>
    private void RestartAfterUpdate(string exePath)
    {
        try
        {
            // Let go of the single-instance lock first; the new process also waits for it.
            _singleInstance?.ReleaseMutex();
            _singleInstance?.Dispose();
            _singleInstance = null;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exePath, AfterUpdateArgument)
            {
                UseShellExecute = false,
                WorkingDirectory = System.IO.Path.GetDirectoryName(exePath),
            });
        }
        catch (Exception ex)
        {
            Log.Error("Restart after update failed", ex);
            MessageBox.Show("SnapDo was updated. Start it again from the same place to use the new version.", "SnapDo");
        }
        OnExitClicked(this, new RoutedEventArgs());
    }

    /// <summary>Todoist sync was removed in v9: delete the encrypted API token an older version saved.</summary>
    private static void RemoveOldTodoistToken()
    {
        var path = Path.Combine(AppPaths.DataDirectory, "todoist.token");
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                Log.Info("Removed the Todoist token left by an older version");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Couldn't remove the old Todoist token", ex);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Updates?.Dispose();
        _hotkey?.Dispose();
        _quickSaveHotkey?.Dispose();
        _clipboard?.Dispose();
        _trayIcon?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private void RegisterHotkeys()
    {
        _hotkey = TryRegisterHotkey(NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, "Ctrl+Alt+T", OnHotkeyPressed);
        _quickSaveHotkey = TryRegisterHotkey(
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT, "Ctrl+Alt+Shift+T", OnQuickSaveHotkeyPressed);

        if (_hotkey is not null)
        {
            _trayIcon!.ToolTipText = _quickSaveHotkey is null
                ? $"SnapDo – select text, press {_hotkey.DisplayName}"
                : $"SnapDo – {_hotkey.DisplayName}: add · {_quickSaveHotkey.DisplayName}: save instantly";
            if (_trayIcon.ContextMenu?.Items[0] is System.Windows.Controls.MenuItem quickAdd)
            {
                quickAdd.InputGestureText = _hotkey.DisplayName;
            }
        }
    }

    private GlobalHotkey? TryRegisterHotkey(uint modifiers, string displayName, EventHandler onPressed)
    {
        try
        {
            var hotkey = new GlobalHotkey(modifiers, 'T', displayName);
            hotkey.Pressed += onPressed;
            return hotkey;
        }
        catch (InvalidOperationException ex)
        {
            Log.Error("Hotkey registration failed", ex);
            _trayIcon!.ShowNotification("SnapDo", ex.Message, NotificationIcon.Warning);
            return null;
        }
    }

    public string HotkeyDescription => (_hotkey, _quickSaveHotkey) switch
    {
        ({ } add, { } save) => $"{add.DisplayName} ({save.DisplayName} saves instantly)",
        ({ } add, null) => add.DisplayName,
        (null, { } save) => $"{save.DisplayName} (saves instantly)",
        _ => "(hotkey unavailable)",
    };

    /// <summary>What a hotkey press captured: the text to use, a note for the popup, and the source.</summary>
    private sealed record CaptureOutcome(CaptureChoice Choice, string? Note, TaskSource? Source);

    /// <summary>Ctrl+Alt+T: capture, then open the quick-add popup.</summary>
    private async void OnHotkeyPressed(object? sender, EventArgs e)
    {
        if (!BeginCapture())
        {
            return;
        }
        try
        {
            var outcome = await CaptureFromForegroundAsync();
            ShowQuickAdd(outcome.Choice.Text, outcome.Note, outcome.Source);
        }
        finally
        {
            _capturing = false;
        }
    }

    /// <summary>Ctrl+Alt+Shift+T: capture and save immediately, with a notification. Falls back to the popup if there's no text.</summary>
    private async void OnQuickSaveHotkeyPressed(object? sender, EventArgs e)
    {
        if (!BeginCapture())
        {
            return;
        }
        try
        {
            var outcome = await CaptureFromForegroundAsync();
            var text = TaskText.Normalize(outcome.Choice.Text);
            if (text.Length == 0)
            {
                ShowQuickAdd(null, outcome.Note, outcome.Source);
                return;
            }

            var item = Store.Add(text, outcome.Source);
            RefreshMainWindowIfVisible();

            var title = outcome.Choice.Origin == CaptureOrigin.RecentClipboard
                ? "Saved to SnapDo ✓ (from what you copied)"
                : "Saved to SnapDo ✓";
            var message = TaskText.Preview(text) + (item.Source is { } s ? $"{Environment.NewLine}from {s.Label}" : string.Empty);
            _trayIcon!.ShowNotification(title, message, NotificationIcon.Info);
        }
        catch (Exception ex)
        {
            Log.Error("Quick save failed", ex);
            _trayIcon?.ShowNotification("SnapDo", "Couldn't save the task. See snapdo.log in %AppData%\\SnapDo.", NotificationIcon.Warning);
        }
        finally
        {
            _capturing = false;
        }
    }

    /// <returns>False if a capture is already running or the popup is open (then it's brought forward).</returns>
    private bool BeginCapture()
    {
        if (_capturing)
        {
            return false;
        }
        if (_quickAdd is not null)
        {
            _quickAdd.Activate();
            return false;
        }
        _capturing = true;
        return true;
    }

    private async Task<CaptureOutcome> CaptureFromForegroundAsync()
    {
        // Read this before SnapDo touches the clipboard.
        var lastUserCopyAt = _clipboard?.LastUserCopyAt;
        string? selected = null;
        string? clipboardText = null;
        string? note = null;
        TaskSource? source = null;

        try
        {
            // Read the foreground window first: the popup will take focus later.
            var app = ForegroundApp.Current();
            if (app.IsSnapDo)
            {
                // Pressed inside SnapDo itself: just open an empty popup.
                return new CaptureOutcome(new CaptureChoice(null, CaptureOrigin.None), null, null);
            }

            // Read the browser URL in parallel with the text capture. Never for private windows.
            var urlTask = app.IsPrivateWindow
                ? Task.FromResult<string?>(null)
                : BrowserUrlReader.TryReadAsync(app.Handle, app.BrowserKind, UrlReadTimeout);

            if (!CaptureSafety.IsSafeToCopy(app.ProcessName))
            {
                // Terminals: never send Ctrl+C, but text the user just copied can still be used.
                clipboardText = await SelectionCapture.ReadClipboardTextAsync();
                note = $"Text capture is skipped in terminals ({app.ProcessName}) so Ctrl+C can't stop a running program. " +
                       "Copy the text first (in most terminals: select it, then Ctrl+Shift+C) and press the hotkey again.";
            }
            else
            {
                _clipboard?.Suppress(TimeSpan.FromSeconds(5));
                try
                {
                    var result = await SelectionCapture.CaptureAsync(app.ProcessId);
                    selected = result.SelectedText;
                    clipboardText = result.PreviousClipboardText;
                }
                finally
                {
                    // The restore's clipboard update may arrive a moment later; ignore it too.
                    _clipboard?.Suppress(TimeSpan.FromSeconds(1));
                }
            }

            // Private windows: keep only the app name, not the page title or URL.
            source = app.IsPrivateWindow
                ? new TaskSource(app.AppName, app.ProcessName, app.ExePath, null, null)
                : new TaskSource(app.AppName, app.ProcessName, app.ExePath, app.WindowTitle, await urlTask);
        }
        catch (Exception ex)
        {
            Log.Error("Capture failed", ex);
            note = "Couldn't read the selected text. Type your task.";
        }

        var choice = CaptureRules.Choose(selected, clipboardText, lastUserCopyAt, DateTimeOffset.UtcNow);
        note = choice.Origin switch
        {
            CaptureOrigin.RecentClipboard =>
                $"Nothing was selected, so SnapDo used the text you copied {CaptureRules.DescribeAge(choice.ClipboardAge!.Value)}.",
            CaptureOrigin.None => note ?? "No selected or recently copied text found. Type your task.",
            _ => null,
        };
        return new CaptureOutcome(choice, note, source);
    }

    private static readonly TimeSpan UrlReadTimeout = TimeSpan.FromSeconds(1);

    private void ShowQuickAdd(string? text, string? note, TaskSource? source = null)
    {
        if (_quickAdd is not null)
        {
            _quickAdd.Activate();
            return;
        }

        _quickAdd = new QuickAddWindow(Store, text, note, source);
        _quickAdd.TaskAdded += (_, _) =>
        {
            RefreshMainWindowIfVisible();
        };
        _quickAdd.Closed += (_, _) => _quickAdd = null;
        _quickAdd.Show();
    }

    private void RefreshMainWindowIfVisible()
    {
        if (_mainWindow?.IsVisible == true)
        {
            _mainWindow.Refresh();
        }
    }

    public void ShowSettings()
    {
        if (_settings is null)
        {
            _settings = new SettingsWindow(Updates, CheckForUpdatesInteractiveAsync);
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        _settings.Activate();
    }

    private void OnSettingsClicked(object sender, RoutedEventArgs e) => ShowSettings();

    private void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            _mainWindow = new MainWindow(Store, HotkeyDescription, ShowSettings, () =>
            {
                if (Updates.Available is { } update)
                {
                    ShowUpdateWindow(update);
                }
            });
            _mainWindow.ShowUpdate(Updates.Available);
        }
        _mainWindow.Refresh();
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }
        _mainWindow.Activate();
    }

    private void OnQuickAddClicked(object sender, RoutedEventArgs e) => ShowQuickAdd(null, null);

    private void OnOpenClicked(object sender, RoutedEventArgs e) => ShowMainWindow();

    private void OnExitClicked(object sender, RoutedEventArgs e)
    {
        if (_mainWindow is not null)
        {
            _mainWindow.AllowClose = true;
            _mainWindow.Close();
        }
        Shutdown();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled exception", e.Exception);
        e.Handled = true;
    }
}
