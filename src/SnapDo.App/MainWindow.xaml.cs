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
    private string? _filterKey;
    private bool _updatingFilter;

    /// <summary>When false, closing the window just hides it back to the tray.</summary>
    public bool AllowClose { get; set; }

    public MainWindow(TaskStore store, string hotkey, SyncService sync, Action showSettings)
    {
        _store = store;
        _hotkey = hotkey;
        _sync = sync;
        _showSettings = showSettings;
        InitializeComponent();
        Title = $"SnapDo {AppInfo.Version}";

        SyncStatusText.Text = _sync.Status;
        _sync.StatusChanged += (_, _) => SyncStatusText.Text = _sync.Status;
    }

    private void OnSettingsClicked(object sender, RoutedEventArgs e) => _showSettings();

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
        if (e.Key == System.Windows.Input.Key.Delete && TaskList.SelectedItem is TaskRow row)
        {
            _store.Delete(row.Id);
            Refresh();
            e.Handled = true;
        }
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
