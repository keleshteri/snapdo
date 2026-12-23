using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using SnapDo.Core;
using SnapDo.Core.Sync;
using SnapDo.Core.Sync.Todoist;

namespace SnapDo.App;

public partial class SettingsWindow : Window
{
    private readonly TaskStore _store;
    private readonly TokenStore _tokens;
    private readonly SyncService _sync;
    private readonly UpdateService _updates;
    private readonly Func<Task> _checkForUpdates;
    private bool _loadingProjects;

    public SettingsWindow(TaskStore store, TokenStore tokens, SyncService sync, UpdateService updates, Func<Task> checkForUpdates)
    {
        _store = store;
        _tokens = tokens;
        _sync = sync;
        _updates = updates;
        _checkForUpdates = checkForUpdates;
        InitializeComponent();

        VersionText.Text = $"You have SnapDo {AppInfo.Version}.";
        AutoUpdateBox.IsChecked = _updates.AutoCheckEnabled;

        _sync.StatusChanged += OnSyncStatusChanged;
        Closed += (_, _) => _sync.StatusChanged -= OnSyncStatusChanged;
        Loaded += async (_, _) => await ShowStateAsync();
    }

    private void OnSyncStatusChanged(object? sender, EventArgs e) => SyncStatusText.Text = _sync.Status;

    private void OnAutoUpdateClicked(object sender, RoutedEventArgs e) => _updates.AutoCheckEnabled = AutoUpdateBox.IsChecked == true;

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

    private async Task ShowStateAsync()
    {
        var connected = _tokens.HasToken;
        ConnectPanel.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        ConnectedPanel.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        SyncStatusText.Text = _sync.Status;
        if (!connected)
        {
            TokenBox.Focus();
            return;
        }

        var name = _store.GetSetting(SyncService.UserNameKey);
        AccountText.Text = string.IsNullOrEmpty(name) ? "Connected to Todoist ✓" : $"Connected as {name} ✓";
        SourceLabelsBox.IsChecked = SyncService.SourceLabelsEnabled(_store);
        ImportBox.IsChecked = SyncService.ImportEnabled(_store);
        await LoadProjectsAsync();
    }

    private async Task LoadProjectsAsync()
    {
        var token = _tokens.Load();
        if (token is null)
        {
            return;
        }
        try
        {
            _loadingProjects = true;
            using var client = new TodoistClient(token);
            var projects = await client.GetProjectsAsync();
            ProjectBox.ItemsSource = projects;
            var selectedId = _store.GetSetting(SyncService.ProjectIdKey);
            ProjectBox.SelectedItem = projects.FirstOrDefault(p => p.Id == selectedId)
                                      ?? projects.FirstOrDefault(p => p.IsInbox);
            HideError();
        }
        catch (SyncException ex)
        {
            ShowError($"Couldn't load your projects: {ex.Message}");
        }
        finally
        {
            _loadingProjects = false;
        }
    }

    private async void OnConnectClicked(object sender, RoutedEventArgs e)
    {
        var token = TokenBox.Password.Trim();
        if (token.Length == 0)
        {
            ShowError("Paste your Todoist API token first.");
            return;
        }

        ConnectButton.IsEnabled = false;
        try
        {
            using var probe = new TodoistClient(token);
            var user = await probe.GetUserAsync();

            // Links to another account's tasks would be wrong: start fresh for a new account.
            if (_store.GetSetting(SyncService.UserIdKey) is { } previous && previous != user.Id)
            {
                _store.UnlinkAll();
                _store.SetSetting(SyncService.ProjectIdKey, null);
                _store.SetSetting(SyncService.ProjectNameKey, null);
            }

            _tokens.Save(token);
            _store.SetSetting(SyncService.UserIdKey, user.Id);
            _store.SetSetting(SyncService.UserNameKey, user.FullName);
            TokenBox.Clear();
            Log.Info("Connected to Todoist");

            _sync.Reconfigure();
            await ShowStateAsync();
        }
        catch (SyncException ex)
        {
            ShowError(ex.Failure == SyncFailure.Unauthorized ? "Todoist didn't accept that token. Check it and try again." : ex.Message);
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    private async void OnDisconnectClicked(object sender, RoutedEventArgs e)
    {
        // Links are kept so reconnecting the same account doesn't create duplicates.
        _tokens.Delete();
        _sync.Reconfigure();
        Log.Info("Disconnected from Todoist");
        await ShowStateAsync();
    }

    private void OnProjectChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingProjects || ProjectBox.SelectedItem is not TodoistProject project)
        {
            return;
        }
        var previousId = _store.GetSetting(SyncService.ProjectIdKey);
        var newId = project.IsInbox ? null : project.Id;
        if (previousId == newId)
        {
            return;
        }
        _store.SetSetting(SyncService.ProjectIdKey, newId);
        _store.SetSetting(SyncService.ProjectNameKey, project.IsInbox ? null : project.Name);

        var open = _store.GetAll().Count(t => t is { IsDone: false, RemoteId: not null });
        if (open > 0)
        {
            var answer = MessageBox.Show(this,
                $"Also move your {open} open SnapDo task(s) in Todoist to \"{project.Name}\"?\n\nNo: only new tasks go there.",
                "Move tasks?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
            _store.SetSetting(SyncEngine.MovePendingKey, answer == MessageBoxResult.Yes ? "1" : null);
        }
        _sync.Reconfigure();
    }

    private void OnImportClicked(object sender, RoutedEventArgs e)
    {
        // Stored as "0" when off; on is the default, so the key is removed.
        _store.SetSetting(SyncService.ImportKey, ImportBox.IsChecked == true ? null : "0");
        _sync.Reconfigure();
    }

    private void OnSourceLabelsClicked(object sender, RoutedEventArgs e)
    {
        // Stored as "0" when off; on is the default, so the key is removed.
        _store.SetSetting(SyncService.SourceLabelsKey, SourceLabelsBox.IsChecked == true ? null : "0");
        _sync.Reconfigure();
    }

    private async void OnSyncNowClicked(object sender, RoutedEventArgs e) => await _sync.SyncNowAsync(userAsked: true);

    private void OnHyperlinkNavigate(object sender, RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void HideError() => ErrorText.Visibility = Visibility.Collapsed;
}
