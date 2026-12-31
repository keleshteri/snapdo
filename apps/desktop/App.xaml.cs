using System.IO;
using System.Windows;
using System.Windows.Threading;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using SnapDo.App.Browser;
using SnapDo.App.Capture;
using SnapDo.App.Inbox;
using SnapDo.App.Interop;
using SnapDo.App.Voice;
using SnapDo.Core;
using SnapDo.Core.Browser;
using SnapDo.Core.Voice;

namespace SnapDo.App;

/// <summary>
/// Tray-first app: no main window at startup beyond a first-run hint, only a tray icon.
/// The add hotkey (Ctrl+Alt+T unless changed in Settings) captures the selected text in any app
/// and opens the quick-add popup.
/// </summary>
public partial class App : Application
{
    private const string SingleInstanceMutexName = "SnapDo.SingleInstance";

    private Mutex? _singleInstance;
    private TaskbarIcon? _trayIcon;
    private GlobalHotkey? _hotkey;
    private GlobalHotkey? _quickSaveHotkey;
    private GlobalHotkey? _voiceHotkey;
    private GlobalHotkey? _typingHotkey;
    private MouseButtonHook? _mouseHook;
    private readonly DictationSpacing _spacing = new();
    private ClipboardWatcher? _clipboard;
    private MainWindow? _mainWindow;
    private QuickAddWindow? _quickAdd;
    private SettingsWindow? _settings;
    private UpdateWindow? _updateWindow;
    private bool _capturing;
    private NotificationKind _notificationKind;
    private CaptureServer? _captureServer;
    private DispatcherTimer? _reminderTimer;
    private DispatcherTimer? _backupTimer;

    /// <summary>What clicking the last tray notification does.</summary>
    private enum NotificationKind { None, Update, OpenList, OpenInbox }

    /// <summary>Passed to the new version when SnapDo restarts after updating itself.</summary>
    private const string AfterUpdateArgument = "--after-update";

    public TaskStore Store { get; private set; } = null!;
    public InboxService Inbox { get; private set; } = null!;
    public ClickUpService ClickUp { get; private set; } = null!;
    public UpdateService Updates { get; private set; } = null!;
    internal VoiceService Voice { get; private set; } = null!;

    /// <summary>Start with Windows; null when the exe path is unknown.</summary>
    public StartupRegistration? StartWithWindows { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        if (NativeHostRegistration.IsHostLaunch(e.Args))
        {
            // Started by Chrome or Edge for the extension: pass the capture on, no window.
            Shutdown(BrowserHost.Run(e.Args));
            return;
        }

        var afterUpdate = e.Args.Contains(AfterUpdateArgument);
        var atSignIn = e.Args.Contains(StartupRegistration.StartupArgument);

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
            if (atSignIn)
            {
                Shutdown(); // Started quietly (sign-in or the browser extension) while already running.
                return;
            }
            MessageBox.Show("SnapDo is already running. Look for its icon in the system tray.", "SnapDo");
            Shutdown();
            return;
        }

        Store = new TaskStore(AppPaths.DatabasePath);
        Store.Initialize();
        AppTheme.Apply(AppTheme.Load(Store));

        _trayIcon = (TaskbarIcon)FindResource("TrayIcon");
        _trayIcon.TrayMouseDoubleClick += (_, _) => ShowMainWindow();
        _trayIcon.ForceCreate();
        _trayIcon.ContextMenu!.Opened += (_, _) => ShowRecentDictations();

        _clipboard = new ClipboardWatcher();
        Voice = new VoiceService(Store);
        RegisterHotkeys();

        RemoveOldTodoistToken();
        StartWithWindows = StartupService.ForThisExe();
        if (StartWithWindows?.Repair() == true)
        {
            Log.Info("Start with Windows now points at this copy of SnapDo");
        }
        try
        {
            BrowserSetup.Repair();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Error("Couldn't refresh the browser extension connection", ex);
        }
        _captureServer = new CaptureServer(Dispatcher, OnBrowserCapture);
        Log.Info($"SnapDo {AppInfo.Version} started"
                 + (afterUpdate ? " (just updated)" : string.Empty) + (atSignIn ? " (at sign-in)" : string.Empty));

        Updates = new UpdateService(Store);
        Updates.UpdateFound += OnUpdateFound;
        Updates.AvailableChanged += (_, _) => UpdateTrayMenu();
        _trayIcon.TrayBalloonTipClicked += (_, _) =>
        {
            if (_notificationKind == NotificationKind.Update && Updates.Available is { } update)
            {
                ShowUpdateWindow(update);
            }
            else if (_notificationKind == NotificationKind.OpenList)
            {
                ShowMainWindow();
            }
            else if (_notificationKind == NotificationKind.OpenInbox)
            {
                ShowMainWindow();
                _mainWindow?.ShowInbox();
            }
        };
        Updates.Start();
        StartReminders();
        StartAutoBackup();
        StartIntegrations();

        if (!atSignIn)
        {
            ShowMainWindow(); // At sign-in SnapDo waits quietly in the tray.
        }
        if (afterUpdate)
        {
            ShowNotification($"SnapDo updated to {AppInfo.Version} ✓", "Your tasks and settings are kept.", NotificationIcon.Info);
        }
    }

    private void ShowNotification(string title, string message, NotificationIcon icon, NotificationKind kind = NotificationKind.None)
    {
        _notificationKind = kind;
        _trayIcon?.ShowNotification(title, message, icon);
    }

    private void OnUpdateFound(object? sender, Core.Updates.UpdateInfo update) =>
        ShowNotification($"SnapDo {update.Version} is available", "Click here to see what's new and update.",
            NotificationIcon.Info, NotificationKind.Update);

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
        Inbox?.Dispose();
        ClickUp?.Dispose();
        _captureServer?.Dispose();
        _reminderTimer?.Stop();
        _backupTimer?.Stop();
        _hotkey?.Dispose();
        _quickSaveHotkey?.Dispose();
        _voiceHotkey?.Dispose();
        _typingHotkey?.Dispose();
        _mouseHook?.Dispose();
        Voice?.Dispose();
        _clipboard?.Dispose();
        _trayIcon?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    public HotkeyGesture AddHotkey => HotkeyGesture.Load(Store, HotkeyGesture.AddSettingKey, HotkeyGesture.DefaultAdd);

    public HotkeyGesture SaveHotkey => HotkeyGesture.Load(Store, HotkeyGesture.SaveSettingKey, HotkeyGesture.DefaultSave);

    public HotkeyGesture VoiceHotkey => VoiceSettings.LoadHotkey(Store);

    public HotkeyGesture TypingHotkey => VoiceSettings.LoadTypingHotkey(Store);

    /// <summary>Registers the saved hotkeys; a notification says if one is taken by another app.</summary>
    private void RegisterHotkeys()
    {
        var errors = new List<string>();
        _hotkey = TryRegisterHotkey(AddHotkey, OnHotkeyPressed, errors);
        _quickSaveHotkey = TryRegisterHotkey(SaveHotkey, OnQuickSaveHotkeyPressed, errors);
        var voice = Voice.Settings;
        _voiceHotkey = voice.Enabled ? TryRegisterHotkey(VoiceHotkey, OnVoiceHotkeyPressed, errors) : null;
        _typingHotkey = voice is { Enabled: true, Typing: true } ? TryRegisterHotkey(TypingHotkey, OnTypingHotkeyPressed, errors) : null;
        _mouseHook = voice.Enabled && voice.MouseButton != VoiceMouseButton.None ? TryWatchMouseButton(voice.MouseButton, errors) : null;
        if (errors.Count > 0)
        {
            ShowNotification("SnapDo", string.Join("\n", errors) + "\nChoose another in Settings.", NotificationIcon.Warning);
        }
        HotkeysChanged();
    }

    private void UnregisterHotkeys()
    {
        _hotkey?.Dispose();
        _quickSaveHotkey?.Dispose();
        _voiceHotkey?.Dispose();
        _typingHotkey?.Dispose();
        _mouseHook?.Dispose();
        _mouseHook = null;
        _hotkey = null;
        _quickSaveHotkey = null;
        _voiceHotkey = null;
        _typingHotkey = null;
    }

    /// <summary>Lets Settings record a shortcut that is in use as a hotkey right now.</summary>
    public void SuspendHotkeys() => UnregisterHotkeys();

    public void ResumeHotkeys()
    {
        if (_hotkey is null && _quickSaveHotkey is null && _voiceHotkey is null && _typingHotkey is null && _mouseHook is null)
        {
            RegisterHotkeys();
        }
    }

    /// <summary>Switches to new hotkeys and saves them. If either can't be registered, the old ones stay.</summary>
    /// <returns>Null on success, or what went wrong.</returns>
    public string? ChangeHotkeys(HotkeyGesture add, HotkeyGesture save, HotkeyGesture voice, HotkeyGesture typing)
    {
        if ((add.Problem ?? save.Problem ?? voice.Problem ?? typing.Problem) is { } problem)
        {
            return problem;
        }
        if (new[] { add, save, voice, typing }.Distinct().Count() < 4)
        {
            return "Each shortcut must be different.";
        }

        UnregisterHotkeys();
        var errors = new List<string>();
        var newAdd = TryRegisterHotkey(add, OnHotkeyPressed, errors);
        var newSave = TryRegisterHotkey(save, OnQuickSaveHotkeyPressed, errors);
        var settings = Voice.Settings;
        var newVoice = settings.Enabled ? TryRegisterHotkey(voice, OnVoiceHotkeyPressed, errors) : null;
        var newTyping = settings is { Enabled: true, Typing: true } ? TryRegisterHotkey(typing, OnTypingHotkeyPressed, errors) : null;
        if (errors.Count > 0)
        {
            newAdd?.Dispose();
            newSave?.Dispose();
            newVoice?.Dispose();
            newTyping?.Dispose();
            RegisterHotkeys(); // back to the saved ones
            return string.Join("\n", errors);
        }

        _hotkey = newAdd;
        _quickSaveHotkey = newSave;
        _voiceHotkey = newVoice;
        _typingHotkey = newTyping;
        _mouseHook = settings.Enabled && settings.MouseButton != VoiceMouseButton.None ? TryWatchMouseButton(settings.MouseButton, errors) : null;
        Store.SetSetting(HotkeyGesture.AddSettingKey, add == HotkeyGesture.DefaultAdd ? null : add.ToString());
        Store.SetSetting(HotkeyGesture.SaveSettingKey, save == HotkeyGesture.DefaultSave ? null : save.ToString());
        Store.SetSetting(VoiceSettings.HotkeyKey, voice == VoiceSettings.DefaultHotkey ? null : voice.ToString());
        Store.SetSetting(VoiceSettings.TypingHotkeyKey, typing == VoiceSettings.DefaultTypingHotkey ? null : typing.ToString());
        Log.Info($"Hotkeys changed to {add}, {save}, {voice} (voice) and {typing} (voice typing)");
        HotkeysChanged();
        return null;
    }

    private void HotkeysChanged()
    {
        _trayIcon!.ToolTipText = (_hotkey, _quickSaveHotkey) switch
        {
            ({ } add, { } save) => $"SnapDo – {add.DisplayName}: add · {save.DisplayName}: save instantly",
            ({ } add, null) => $"SnapDo – select text, press {add.DisplayName}",
            (null, { } save) => $"SnapDo – select text, press {save.DisplayName} to save it",
            _ => "SnapDo – no hotkey (choose one in Settings)",
        };
        if (_trayIcon.ContextMenu?.Items[0] is System.Windows.Controls.MenuItem quickAdd)
        {
            quickAdd.InputGestureText = _hotkey?.DisplayName ?? string.Empty;
        }
        _mainWindow?.Refresh();
    }

    private MouseButtonHook? TryWatchMouseButton(VoiceMouseButton button, List<string> errors)
    {
        try
        {
            var hook = new MouseButtonHook(button);
            var trigger = new VoiceTrigger(MouseButtonHook.Describe(button), () => hook.IsDown);
            hook.Pressed += (_, _) =>
            {
                if (Voice.Settings.MouseTypes)
                {
                    StartVoiceTyping(trigger);
                }
                else
                {
                    StartVoiceTask(trigger);
                }
            };
            return hook;
        }
        catch (InvalidOperationException ex)
        {
            Log.Error("Mouse button hook failed", ex);
            errors.Add(ex.Message);
            return null;
        }
    }

    private static GlobalHotkey? TryRegisterHotkey(HotkeyGesture gesture, EventHandler onPressed, List<string> errors)
    {
        try
        {
            var hotkey = new GlobalHotkey((uint)gesture.Modifiers, gesture.Key, gesture.ToString());
            hotkey.Pressed += onPressed;
            return hotkey;
        }
        catch (InvalidOperationException ex)
        {
            Log.Error("Hotkey registration failed", ex);
            errors.Add(ex.Message);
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

    /// <summary>The add hotkey: capture, then open the quick-add popup.</summary>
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

    /// <summary>The save hotkey: capture and save immediately, with a notification. Falls back to the popup if there's no text.</summary>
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
            ShowNotification(title, message, NotificationIcon.Info, NotificationKind.OpenList);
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

    /// <summary>Voice input was turned on or off, or its languages changed: (un)register its hotkey.</summary>
    public void VoiceSettingsChanged()
    {
        UnregisterHotkeys();
        RegisterHotkeys();
    }

    private void OnVoiceHotkeyPressed(object? sender, EventArgs e) => StartVoiceTask(VoiceTrigger.Key(VoiceHotkey));

    /// <summary>The voice task hotkey (or mouse button): listen, then save what was said as a task (or open it in the popup).</summary>
    private async void StartVoiceTask(VoiceTrigger trigger)
    {
        if (Voice.IsListening)
        {
            _ = Voice.TriggerPressedAsync(trigger); // tap mode: this press finishes the recording
            return;
        }
        if (Voice.SetupProblem() is { } problem)
        {
            ShowNotification("Voice input isn't ready", problem + " Finish setting it up in Settings → Voice.", NotificationIcon.Warning);
            ShowSettings();
            return;
        }

        // Where you were when you started speaking, as for the other hotkeys (never the page of a private window).
        TaskSource? source = null;
        Task<string?> urlTask = Task.FromResult<string?>(null);
        ForegroundApp? app = null;
        try
        {
            app = ForegroundApp.Current();
            if (!app.IsSnapDo && !app.IsPrivateWindow)
            {
                urlTask = BrowserUrlReader.TryReadAsync(app.Handle, app.BrowserKind, UrlReadTimeout);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Voice: couldn't read the foreground app", ex);
        }

        try
        {
            var result = await Voice.TriggerPressedAsync(trigger);
            if (result is null)
            {
                return;
            }
            if (app is { IsSnapDo: false })
            {
                source = app.IsPrivateWindow
                    ? new TaskSource(app.AppName, app.ProcessName, app.ExePath, null, null)
                    : new TaskSource(app.AppName, app.ProcessName, app.ExePath, app.WindowTitle, await urlTask);
            }

            if (_quickAdd is not null)
            {
                _quickAdd.AppendText(result.Text); // speaking while the popup is open types into it
                return;
            }
            if (Voice.Settings.Action == VoiceAction.Edit)
            {
                ShowQuickAdd(result.Text, null, source);
                return;
            }
            var text = TaskText.Normalize(result.Text);
            var item = Store.Add(text, source);
            RefreshMainWindowIfVisible();
            ShowNotification("Saved to SnapDo ✓ (spoken)",
                TaskText.Preview(text) + (item.Source is { } s ? $"{Environment.NewLine}from {s.Label}" : string.Empty),
                NotificationIcon.Info, NotificationKind.OpenList);
        }
        catch (Exception ex)
        {
            Log.Error("Voice input failed", ex);
            ShowNotification("SnapDo", "Voice input failed. See snapdo.log in %AppData%\\SnapDo.", NotificationIcon.Warning);
        }
    }

    private TranscribeWindow? _transcribe;

    private void OnTranscribeMenuClicked(object sender, RoutedEventArgs e) => ShowTranscribe();

    /// <summary>Opens the voice message window: for this file, or asking for one.</summary>
    internal void ShowTranscribe(string? path = null)
    {
        if (Voice.SetupProblem() is { } problem)
        {
            ShowNotification("Voice input isn't ready", problem + " Finish setting it up in Settings → Voice.", NotificationIcon.Warning);
            ShowSettings();
            return;
        }
        var window = _transcribe;
        if (window is null)
        {
            window = _transcribe = new TranscribeWindow(this);
            window.Closed += (_, _) => _transcribe = null;
            if (path is null && !window.ChooseFile())
            {
                window.Close();
                return;
            }
            window.Show();
        }
        else
        {
            window.Show();
            window.Activate();
            if (path is null)
            {
                window.ChooseFile();
            }
        }
        if (path is not null)
        {
            _ = window.TranscribeAsync(path);
        }
    }

    /// <summary>Saves a transcribed voice message as a task, with the file as its source.</summary>
    internal void SaveVoiceMessageTask(string text, string? fileName)
    {
        var item = Store.Add(text, new TaskSource("Voice message", null, null, fileName, null));
        RefreshMainWindowIfVisible();
        ShowNotification("Saved to SnapDo ✓", TaskText.Preview(text) + $"{Environment.NewLine}from {item.Source?.Label}",
            NotificationIcon.Info, NotificationKind.OpenList);
    }

    /// <summary>The tray menu's recent dictations (memory only): click one to put it on the clipboard.</summary>
    private void ShowRecentDictations()
    {
        _trayIcon!.ContextMenu!.Items.OfType<System.Windows.Controls.MenuItem>().First(i => i.Name == "TranscribeMenuItem").Visibility =
            Voice.Settings.Enabled ? Visibility.Visible : Visibility.Collapsed;
        var menu = _trayIcon!.ContextMenu!.Items.OfType<System.Windows.Controls.MenuItem>().First(i => i.Name == "RecentDictationsMenuItem");
        var recent = Voice.Recent.Items;
        menu.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        menu.Items.Clear();
        foreach (var text in recent)
        {
            var item = new System.Windows.Controls.MenuItem { Header = new System.Windows.Controls.TextBlock { Text = RecentDictations.Preview(text) }, ToolTip = text };
            item.Click += async (_, _) =>
            {
                _clipboard?.Suppress(TimeSpan.FromSeconds(1));
                await SelectionCapture.RetryAsync<object?>(() => { Clipboard.SetText(text); return null; });
                ShowNotification("Copied", "Press Ctrl+V to paste it.", NotificationIcon.Info);
            };
            menu.Items.Add(item);
        }
    }

    /// <summary>
    /// The voice typing hotkey: listen, then type what was said where the cursor is, in whatever app you're using
    /// (Telegram, Slack, a browser…). Nothing is saved in SnapDo.
    /// </summary>
    private void OnTypingHotkeyPressed(object? sender, EventArgs e) => StartVoiceTyping(VoiceTrigger.Key(TypingHotkey));

    private async void StartVoiceTyping(VoiceTrigger trigger)
    {
        if (Voice.IsListening)
        {
            _ = Voice.TriggerPressedAsync(trigger); // tap mode: this press finishes the recording
            return;
        }
        if (Voice.SetupProblem() is { } problem)
        {
            ShowNotification("Voice typing isn't ready", problem + " Finish setting it up in Settings → Voice.", NotificationIcon.Warning);
            ShowSettings();
            return;
        }

        var target = NativeMethods.GetForegroundWindow();
        string appName = "this app";
        try
        {
            var app = ForegroundApp.Current();
            appName = app.AppName ?? app.ProcessName ?? appName;
        }
        catch (Exception ex)
        {
            Log.Error("Voice typing: couldn't read the foreground app", ex);
        }

        try
        {
            var result = await Voice.TriggerPressedAsync(trigger, $"Listening for {appName}");
            if (result is null)
            {
                return;
            }
            var now = DateTimeOffset.UtcNow;
            var text = _spacing.Prepare(target, result.Text, now);
            var outcome = await TextInserter.InsertAsync(target, text, Voice.Settings.Method, _clipboard);
            Log.Info($"Voice typing: {outcome}, {text.Length} characters");
            switch (outcome)
            {
                case TypingOutcome.Typed:
                    _spacing.Typed(target, text, DateTimeOffset.UtcNow);
                    break;
                case TypingOutcome.PasswordBox:
                    ShowNotification("SnapDo didn't type that", "The cursor is in a password box. SnapDo never types into those.",
                        NotificationIcon.Warning);
                    break;
                default:
                    // Don't lose what you said: leave it on the clipboard to paste yourself.
                    _clipboard?.Suppress(TimeSpan.FromSeconds(1));
                    await SelectionCapture.RetryAsync<object?>(() => { System.Windows.Clipboard.SetText(result.Text); return null; });
                    ShowNotification("Couldn't type into " + appName,
                        (outcome == TypingOutcome.Blocked
                            ? "Windows didn't let SnapDo type there (apps running as administrator block it). "
                            : "That window isn't in front any more. ") +
                        "What you said is on the clipboard: press Ctrl+V to paste it.",
                        NotificationIcon.Warning);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Voice typing failed", ex);
            ShowNotification("SnapDo", "Voice typing failed. See snapdo.log in %AppData%\\SnapDo.", NotificationIcon.Warning);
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
            _settings = new SettingsWindow(this, CheckForUpdatesInteractiveAsync);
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
            _mainWindow = new MainWindow(Store, () => HotkeyDescription, ShowSettings, () =>
            {
                if (Updates.Available is { } update)
                {
                    ShowUpdateWindow(update);
                }
            }, CheckReminders, Inbox);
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

    // ---- Browser extension --------------------------------------------------

    /// <summary>A capture from the browser extension: save it, or open the popup to edit it first.</summary>
    private BrowserReply OnBrowserCapture(BrowserCapture capture)
    {
        try
        {
            var text = TaskText.Normalize(capture.Text);
            var source = capture.Source();
            if (capture.OpenEditor || text.Length == 0)
            {
                if (_quickAdd is not null)
                {
                    _quickAdd.Activate();
                    return new BrowserReply(false, "Finish the open SnapDo popup first.");
                }
                ShowQuickAdd(text, null, source);
                return new BrowserReply(true, "Opened in SnapDo");
            }

            var item = Store.Add(text, source);
            RefreshMainWindowIfVisible();
            ShowNotification("Saved to SnapDo ✓",
                TaskText.Preview(text) + (item.Source is { } s ? $"{Environment.NewLine}from {s.Label}" : string.Empty),
                NotificationIcon.Info, NotificationKind.OpenList);
            return new BrowserReply(true, "Saved");
        }
        catch (Exception ex)
        {
            Log.Error("Saving a browser capture failed", ex);
            return new BrowserReply(false, "Couldn't save the task. See snapdo.log.");
        }
    }

    // ---- Inbox and ClickUp ----------------------------------------------------

    private void StartIntegrations()
    {
        Inbox = new InboxService(Store);
        Inbox.TasksMade += (_, result) => AnnounceNewTasks(result.Created, result.Updated, "notifications");
        Inbox.Changed += (_, _) => UpdateInboxMenu();
        _ = Inbox.StartAsync();

        ClickUp = new ClickUpService(Store);
        ClickUp.TasksChanged += (_, result) => AnnounceNewTasks(result.Created, result.Updated, "ClickUp");
        ClickUp.Start();
    }

    private void UpdateInboxMenu()
    {
        if (_trayIcon?.ContextMenu?.Items.OfType<System.Windows.Controls.MenuItem>().FirstOrDefault(i => i.Name == "InboxMenuItem") is { } item)
        {
            var count = Inbox.NewCount;
            item.Header = count > 0 ? $"Inbox ({count})" : "Inbox";
        }
    }

    private void OnInboxMenuClicked(object sender, RoutedEventArgs e)
    {
        ShowMainWindow();
        _mainWindow?.ShowInbox();
    }

    /// <summary>Refreshes the list and says what changed: "2 new tasks from ClickUp".</summary>
    private void AnnounceNewTasks(IReadOnlyList<TaskItem> created, IReadOnlyList<TaskItem> updated, string from)
    {
        RefreshMainWindowIfVisible();
        CheckReminders();
        if (created.Count == 0)
        {
            return; // Updates happen quietly; they show in the list.
        }
        var title = created.Count == 1 ? $"New task from {from}" : $"{created.Count} new tasks from {from}";
        var message = string.Join(Environment.NewLine, created.Take(3).Select(t => "• " + TaskText.Preview(t.Text, 60)))
                      + (created.Count > 3 ? $"{Environment.NewLine}and {created.Count - 3} more" : string.Empty);
        ShowNotification(title, message, NotificationIcon.Info, NotificationKind.OpenList);
    }

    // ---- Reminders ----------------------------------------------------------

    private void StartReminders()
    {
        _reminderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _reminderTimer.Tick += (_, _) => CheckReminders();
        _reminderTimer.Start();
        CheckReminders();
    }

    /// <summary>Shows a notification for every task whose reminder time has come.</summary>
    public void CheckReminders()
    {
        try
        {
            var now = DateTimeOffset.Now;
            var due = Store.GetDueReminders(now);
            if (due.Count == 0)
            {
                return;
            }
            foreach (var task in due)
            {
                Store.MarkReminded(task.Id, now);
            }
            var title = due.Count == 1 ? "⏰ SnapDo reminder" : $"⏰ {due.Count} SnapDo reminders";
            var message = due.Count == 1
                ? TaskText.Preview(due[0].Text, 100) + $"{Environment.NewLine}Due {due[0].Due!.Describe(now)}"
                : string.Join(Environment.NewLine, due.Take(4).Select(t => "• " + TaskText.Preview(t.Text, 50)))
                  + (due.Count > 4 ? $"{Environment.NewLine}and {due.Count - 4} more" : string.Empty);
            ShowNotification(title, message, NotificationIcon.Info, NotificationKind.OpenList);
            Log.Info($"Reminded of {due.Count} task(s)");
            RefreshMainWindowIfVisible();
        }
        catch (Exception ex)
        {
            Log.Error("Checking reminders failed", ex);
        }
    }

    // ---- Automatic backups --------------------------------------------------

    private void StartAutoBackup()
    {
        _backupTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _backupTimer.Tick += async (_, _) =>
        {
            _backupTimer.Interval = TimeSpan.FromHours(1); // after the first run, check hourly for a new day
            var today = DateTime.Today;
            try
            {
                if (await Task.Run(() => AutoBackup.RunIfDue(Store, AutoBackup.Directory, today)) is { } path)
                {
                    Log.Info($"Daily backup saved: {Path.GetFileName(path)}");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Daily backup failed", ex);
            }
        };
        _backupTimer.Start();
    }

    /// <summary>After restoring a backup: its settings (theme, hotkeys) and tasks take effect.</summary>
    public void AfterRestore()
    {
        AppTheme.Apply(AppTheme.Load(Store));
        _ = Inbox.StartAsync();
        _ = ClickUp.SyncAllAsync();
        UnregisterHotkeys();
        RegisterHotkeys();
        if (_mainWindow is not null)
        {
            // Rebuilt with the restored sort and "show completed" settings.
            var wasVisible = _mainWindow.IsVisible;
            _mainWindow.AllowClose = true;
            _mainWindow.Close();
            _mainWindow = null;
            if (wasVisible)
            {
                ShowMainWindow();
            }
        }
        CheckReminders();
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
