using System.Windows;
using System.Windows.Threading;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using SnapDo.App.Capture;
using SnapDo.App.Interop;
using SnapDo.Core;
using SnapDo.Core.Sync;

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
    private bool _capturing;

    public TaskStore Store { get; private set; } = null!;
    public TokenStore Tokens { get; } = TokenStore.ForTodoist();
    public SyncService Sync { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        _singleInstance = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirstInstance);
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

        Sync = new SyncService(Store, Tokens);
        Sync.TasksChanged += (_, _) => RefreshMainWindowIfVisible();
        Sync.Reconfigure();
        Log.Info($"SnapDo {AppInfo.Version} started");

        ShowMainWindow();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Sync?.Dispose();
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
            Sync.RequestSync();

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
            Sync.RequestSync();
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
            _settings = new SettingsWindow(Store, Tokens, Sync);
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        _settings.Activate();
    }

    private void OnSettingsClicked(object sender, RoutedEventArgs e) => ShowSettings();

    private async void OnSyncNowClicked(object sender, RoutedEventArgs e)
    {
        if (!Sync.IsConnected)
        {
            ShowSettings();
            return;
        }
        await Sync.SyncNowAsync();
    }

    private void ShowMainWindow()
    {
        _mainWindow ??= new MainWindow(Store, HotkeyDescription, Sync, ShowSettings);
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
