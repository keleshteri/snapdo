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

        RegisterHotkey();

        Sync = new SyncService(Store, Tokens);
        Sync.TasksChanged += (_, _) => RefreshMainWindowIfVisible();
        Sync.Reconfigure();
        Log.Info("SnapDo started");

        ShowMainWindow();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Sync?.Dispose();
        _hotkey?.Dispose();
        _trayIcon?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private void RegisterHotkey()
    {
        try
        {
            _hotkey = new GlobalHotkey(
                NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, 'T', "Ctrl+Alt+T");
            _hotkey.Pressed += OnHotkeyPressed;
            _trayIcon!.ToolTipText = $"SnapDo – select text, press {_hotkey.DisplayName}";
            if (_trayIcon.ContextMenu?.Items[0] is System.Windows.Controls.MenuItem quickAdd)
            {
                quickAdd.InputGestureText = _hotkey.DisplayName;
            }
        }
        catch (InvalidOperationException ex)
        {
            Log.Error("Hotkey registration failed", ex);
            _trayIcon!.ShowNotification("SnapDo", ex.Message, NotificationIcon.Warning);
        }
    }

    public string HotkeyDescription => _hotkey?.DisplayName ?? "(hotkey unavailable)";

    private async void OnHotkeyPressed(object? sender, EventArgs e)
    {
        if (_capturing)
        {
            return;
        }
        if (_quickAdd is not null)
        {
            _quickAdd.Activate();
            return;
        }

        _capturing = true;
        string? text = null;
        string? note = null;
        TaskSource? source = null;
        try
        {
            // Read the foreground window first: the popup will take focus later.
            var app = ForegroundApp.Current();
            if (!app.IsSnapDo)
            {
                // Read the browser URL in parallel with the text capture. Never for private windows.
                var urlTask = app.IsPrivateWindow
                    ? Task.FromResult<string?>(null)
                    : BrowserUrlReader.TryReadAsync(app.Handle, app.BrowserKind, UrlReadTimeout);

                if (!CaptureSafety.IsSafeToCopy(app.ProcessName))
                {
                    note = $"Text capture is skipped in terminals ({app.ProcessName}) so Ctrl+C can't stop a running program. " +
                           "Copy the text yourself and paste it here.";
                }
                else
                {
                    text = await SelectionCapture.CaptureAsync();
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        note = "No selected text found. Type your task.";
                    }
                }

                // Private windows: keep only the app name, not the page title or URL.
                source = app.IsPrivateWindow
                    ? new TaskSource(app.AppName, app.ProcessName, app.ExePath, null, null)
                    : new TaskSource(app.AppName, app.ProcessName, app.ExePath, app.WindowTitle, await urlTask);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Capture failed", ex);
            note = "Couldn't read the selected text. Type your task.";
        }
        finally
        {
            _capturing = false;
        }

        ShowQuickAdd(text, note, source);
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
