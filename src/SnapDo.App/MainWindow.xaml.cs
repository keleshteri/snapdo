using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using SnapDo.App.Capture;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>
/// Task list window: add tasks manually and tick them off.
/// Captured tasks arrive through the hotkey and QuickAddWindow.
/// </summary>
public partial class MainWindow : Window
{
    private readonly TaskStore _store;
    private readonly string _hotkey;
    private readonly SyncService _sync;
    private readonly Action _showSettings;
    private readonly Action _showUpdate;
    private string? _filterKey;
    private bool _updatingFilter;

    /// <summary>When false, closing the window just hides it back to the tray.</summary>
    public bool AllowClose { get; set; }

    public MainWindow(TaskStore store, string hotkey, SyncService sync, Action showSettings, Action showUpdate)
    {
        _store = store;
        _hotkey = hotkey;
        _sync = sync;
        _showSettings = showSettings;
        _showUpdate = showUpdate;
        InitializeComponent();
        Title = $"SnapDo {AppInfo.Version}";

        SyncStatusText.Text = _sync.Status;
        _sync.StatusChanged += (_, _) => SyncStatusText.Text = _sync.Status;
    }

    private void OnSettingsClicked(object sender, RoutedEventArgs e) => _showSettings();

    /// <summary>Shows or hides the "new version available" banner.</summary>
    public void ShowUpdate(Core.Updates.UpdateInfo? update)
    {
        UpdateBanner.Visibility = update is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateBannerText.Text = update is null ? string.Empty : $"SnapDo {update.Version} is available (you have {AppInfo.Version}).";
    }

    private void OnUpdateBannerClicked(object sender, RoutedEventArgs e) => _showUpdate();

    public void Refresh()
    {
        var tasks = _store.GetAll();

        // Rebuild the source dropdown, keeping the current choice while that source still has tasks.
        var options = SourceFilter.Options(tasks);
        var chosen = options.FirstOrDefault(o => o.Key == _filterKey) ?? options[0];
        _filterKey = chosen.Key;
        _updatingFilter = true;
        SourceFilterBox.ItemsSource = options;
        SourceFilterBox.SelectedItem = chosen;
        _updatingFilter = false;

        TaskList.ItemsSource = SourceFilter.Apply(tasks, _filterKey).Select(t => new TaskRow(t)).ToList();
        var open = tasks.Count(t => !t.IsDone);
        StatusText.Text = $"Select text anywhere and press {_hotkey} to capture it.  ·  {open} open / {tasks.Count} total";
        ToolTip = AppPaths.DatabasePath;
    }

    private void OnSourceFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingFilter || SourceFilterBox.SelectedItem is not SourceFilterOption option)
        {
            return;
        }
        _filterKey = option.Key;
        Refresh();
    }

    private void OnAddClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NewTaskText.Text))
        {
            return;
        }
        _store.Add(NewTaskText.Text);
        NewTaskText.Clear();
        Refresh();
        _sync.RequestSync();
    }

    private void OnTaskToggled(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: long id } box)
        {
            _store.SetDone(id, box.IsChecked == true);
            Refresh();
            _sync.RequestSync();
        }
    }

    private void OnTaskListKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (TaskList.SelectedItem is not TaskRow row)
        {
            return;
        }
        if (e.Key == System.Windows.Input.Key.Delete)
        {
            DeleteTask(row);
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.F2)
        {
            EditTask(row);
            e.Handled = true;
        }
    }

    private void OnTaskDoubleClicked(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Only a double-click on a task, not on the scrollbar or empty space.
        if (e.OriginalSource is DependencyObject source
            && !IsInsideButton(source)
            && ItemsControl.ContainerFromElement(TaskList, source) is ListBoxItem { DataContext: TaskRow row })
        {
            EditTask(row);
            e.Handled = true;
        }
    }

    private static bool IsInsideButton(DependencyObject? element)
    {
        for (; element is not null and not ListBoxItem;
             element = element is System.Windows.Media.Visual
                 ? System.Windows.Media.VisualTreeHelper.GetParent(element)
                 : LogicalTreeHelper.GetParent(element))
        {
            if (element is Button)
            {
                return true;
            }
        }
        return false;
    }

    private void OnEditClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TaskRow row })
        {
            EditTask(row);
        }
    }

    private void OnDeleteClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TaskRow row })
        {
            DeleteTask(row);
        }
    }

    private void EditTask(TaskRow row)
    {
        var dialog = new EditTaskWindow(_store, row.Item, _sync.IsConnected) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            Refresh();
            _sync.RequestSync();
        }
    }

    private void DeleteTask(TaskRow row)
    {
        var alsoTodoist = _sync.IsConnected && row.Item.RemoteId is not null
            ? "\n\nIt is also deleted from Todoist."
            : string.Empty;
        var answer = MessageBox.Show(this, $"Delete this task?\n\n{TaskText.Preview(row.Text, 120)}{alsoTodoist}",
            "Delete task", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK)
        {
            return;
        }
        _store.Delete(row.Id);
        Refresh();
        _sync.RequestSync();
    }

    private void OnOpenSourceClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TaskRow { Item.Source: { } source } })
        {
            SourceOpener.Open(source);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }
}
