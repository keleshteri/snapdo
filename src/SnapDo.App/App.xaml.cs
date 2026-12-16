using System.Windows;
using H.NotifyIcon;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>
/// Tray-first app: there is no main window at startup, only a tray icon.
/// Closing the window hides it; "Exit" in the tray menu quits.
/// </summary>
public partial class App : Application
{
    private const string SingleInstanceMutexName = "SnapDo.SingleInstance";

    private Mutex? _singleInstance;
    private TaskbarIcon? _trayIcon;
    private MainWindow? _mainWindow;

    public TaskStore Store { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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

        // Show the window once on first launch so it's obvious the app started.
        ShowMainWindow();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _trayIcon?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private void ShowMainWindow()
    {
        _mainWindow ??= new MainWindow(Store);
        _mainWindow.Refresh();
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }
        _mainWindow.Activate();
    }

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
}
