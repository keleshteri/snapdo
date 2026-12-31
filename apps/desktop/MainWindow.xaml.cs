using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SnapDo.App.Capture;
using SnapDo.App.Inbox;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>
/// Task list window: add, search, sort and filter tasks, tick them off, edit and delete them (with undo).
/// Captured tasks arrive through the hotkey, the browser extension and QuickAddWindow.
/// </summary>
public partial class MainWindow : Window
{
    // ---- Voice messages dropped on the list ------------------------------

    private void OnFileDragOver(object sender, DragEventArgs e)
    {
        if (Voice.TranscribeWindow.DroppedAudio(e.Data) is not null)
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnFileDrop(object sender, DragEventArgs e)
    {
        if (Voice.TranscribeWindow.DroppedAudio(e.Data) is { } path)
        {
            e.Handled = true;
            ((App)Application.Current).ShowTranscribe(path);
        }
    }

    public const string ShowDoneSettingKey = "list.showDone";

    private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(15);

    private readonly TaskStore _store;
    private readonly Func<string> _hotkey;
    private readonly Action _showSettings;
    private readonly Action _showUpdate;
    private readonly Action _tasksChanged;
    private readonly InboxService _inbox;
    private readonly DispatcherTimer _undoTimer;
    private readonly DispatcherTimer _searchTimer;
    private string? _filterKey;
    private TaskSortOrder _sort;
    private bool _showDone;
    private bool _loading = true;
    private IReadOnlyList<TaskItem> _undo = [];

    /// <summary>When false, closing the window just hides it back to the tray.</summary>
    public bool AllowClose { get; set; }

    /// <param name="tasksChanged">Called after a change made here, so reminders are rescheduled.</param>
    public MainWindow(TaskStore store, Func<string> hotkey, Action showSettings, Action showUpdate, Action tasksChanged,
        InboxService inbox)
    {
        _store = store;
        _inbox = inbox;
        _hotkey = hotkey;
        _showSettings = showSettings;
        _showUpdate = showUpdate;
        _tasksChanged = tasksChanged;
        InitializeComponent();
        Title = $"SnapDo {AppInfo.Version}";

        _sort = TaskSort.Load(store);
        SortBox.SelectedIndex = _sort == TaskSortOrder.DueDate ? 1 : 0;
        _showDone = store.GetSetting(ShowDoneSettingKey) != "0";
        ShowDoneBox.IsChecked = _showDone;
        _loading = false;

        _undoTimer = new DispatcherTimer { Interval = UndoTime };
        _undoTimer.Tick += (_, _) => HideUndo();
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            Refresh();
        };
        _inbox.Changed += OnInboxChanged;
        Closed += (_, _) => _inbox.Changed -= OnInboxChanged;
        RefreshInbox();
    }

    // ---- Inbox ------------------------------------------------------------------

    private void OnInboxChanged(object? sender, EventArgs e) => RefreshInbox();

    /// <summary>Shows the Inbox tab.</summary>
    public void ShowInbox() => Tabs.SelectedItem = InboxTab;

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Tabs) && Tabs.SelectedItem == InboxTab)
        {
            RefreshInbox();
        }
    }

    public void RefreshInbox()
    {
        var count = _inbox.NewCount;
        InboxTab.Header = count > 0 ? $"Inbox ({count})" : "Inbox";

        var state = _inbox.State;
        InboxSetupPanel.Visibility = state is InboxState.Running ? Visibility.Collapsed : Visibility.Visible;
        switch (state)
        {
            case InboxState.Off:
                InboxSetupTitle.Text = "Turn notifications into tasks";
                InboxSetupText.Text = "SnapDo can collect the notifications Slack, Teams, Outlook and ClickUp show on this PC, so you can make "
                                      + "tasks from them in one click, or automatically. You choose which apps in Settings. "
                                      + "Everything stays on this PC, and collected notifications are deleted after 7 days.";
                InboxSetupButton.Content = "Turn on the Inbox";
                break;
            case InboxState.Denied:
                InboxSetupTitle.Text = "Windows hasn't allowed SnapDo to read notifications";
                InboxSetupText.Text = "Open Windows Settings → Privacy & security → Notifications, turn on notification access "
                                      + "(and SnapDo, if it's listed), then click Try again.";
                InboxSetupButton.Content = "Open Windows settings";
                break;
            case InboxState.Failing:
                InboxSetupTitle.Text = "SnapDo can't read notifications right now";
                InboxSetupText.Text = "It will keep trying. See snapdo.log in %AppData%\\SnapDo for details.";
                InboxSetupButton.Content = "Try again";
                break;
        }

        var now = DateTimeOffset.UtcNow;
        var rows = state == InboxState.Off ? [] : _inbox.Items().Select(i => new InboxRow(i, now)).ToList();
        InboxList.ItemsSource = rows;
        InboxToolbar.Visibility = state == InboxState.Off ? Visibility.Collapsed : Visibility.Visible;
        DismissAllButton.IsEnabled = count > 0;
        InboxStatusText.Text = state == InboxState.Running
            ? count == 0 ? "Nothing new." : count == 1 ? "1 new notification" : $"{count} new notifications"
            : string.Empty;
        InboxEmptyText.Text = "New notifications from the apps you chose appear here.";
        InboxEmptyText.Visibility = rows.Count == 0 && state == InboxState.Running ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnInboxSetupClicked(object sender, RoutedEventArgs e)
    {
        switch (_inbox.State)
        {
            case InboxState.Off:
                await _inbox.EnableAsync();
                break;
            case InboxState.Denied when InboxSetupButton.Content as string == "Open Windows settings":
                InboxService.OpenWindowsSettings();
                InboxSetupButton.Content = "Try again";
                return;
            default:
                await _inbox.StartAsync();
                break;
        }
        RefreshInbox();
    }

    private void OnInboxMakeTaskClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: InboxRow row })
        {
            var outcome = _inbox.MakeTask(row.Item);
            Refresh();
            _tasksChanged();
            InboxStatusText.Text = outcome is null
                ? "You deleted the task for this before, so it wasn't added again."
                : outcome.Created ? $"Added “{TaskText.Preview(outcome.Task.Text, 50)}” to your tasks."
                : $"Updated “{TaskText.Preview(outcome.Task.Text, 50)}”.";
        }
    }

    private void OnInboxOpenClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: InboxRow row })
        {
            SourceOpener.OpenLink(row.Item.Link);
        }
    }

    private void OnInboxDismissClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: InboxRow row })
        {
            _inbox.Dismiss(row.Item);
        }
    }

    private void OnDismissAllClicked(object sender, RoutedEventArgs e) => _inbox.DismissAll();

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
        if (_loading)
        {
            return;
        }
        var now = DateTimeOffset.Now;
        var tasks = _store.GetAll();
        var visible = _showDone ? tasks : tasks.Where(t => !t.IsDone).ToList();

        // Rebuild the source dropdown, keeping the current choice while that source still has tasks.
        var options = SourceFilter.Options(visible);
        var chosen = options.FirstOrDefault(o => o.Key == _filterKey) ?? options[0];
        _filterKey = chosen.Key;
        _loading = true;
        SourceFilterBox.ItemsSource = options;
        SourceFilterBox.SelectedItem = chosen;
        _loading = false;

        var shown = TaskSort.Apply(TaskSearch.Apply(SourceFilter.Apply(visible, _filterKey), SearchBox.Text), _sort)
            .Select(t => new TaskRow(t, now))
            .ToList();
        var selectedId = (TaskList.SelectedItem as TaskRow)?.Id;
        TaskList.ItemsSource = shown;
        TaskList.SelectedItem = shown.FirstOrDefault(r => r.Id == selectedId);

        var open = tasks.Count(t => !t.IsDone);
        var done = tasks.Count - open;
        var overdue = tasks.Count(t => !t.IsDone && t.Due?.IsOverdue(now) == true);
        StatusText.Text = $"Select text anywhere and press {_hotkey()} to capture it.  ·  {open} open"
                          + (overdue > 0 ? $" ({overdue} overdue)" : string.Empty)
                          + $" / {tasks.Count} total";
        ClearDoneButton.Content = done > 0 ? $"Clear completed ({done})" : "Clear completed";
        ClearDoneButton.IsEnabled = done > 0;

        EmptyText.Text = tasks.Count == 0
            ? $"No tasks yet.\nSelect text in any app and press {_hotkey()}, or type one above."
            : !string.IsNullOrWhiteSpace(SearchBox.Text)
                ? $"No tasks match “{SearchBox.Text.Trim()}”."
                : open == 0 && !_showDone
                    ? "All done! 🎉"
                    : "No tasks here.";
        EmptyText.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTip = AppPaths.DatabasePath;
    }

    // ---- Placeholders, search, filter, sort ----------------------------------

    private void OnPlaceholderLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBlock { Tag: TextBox box } placeholder)
        {
            void Update() => placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            box.TextChanged += (_, _) => Update();
            Update();
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.Text.Length > 0)
        {
            SearchBox.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && TaskList.Items.Count > 0)
        {
            TaskList.SelectedIndex = 0;
            (TaskList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
    }

    private void OnSourceFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SourceFilterBox.SelectedItem is not SourceFilterOption option)
        {
            return;
        }
        _filterKey = option.Key;
        Refresh();
    }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SortBox.SelectedItem is not ComboBoxItem { Tag: string tag })
        {
            return;
        }
        _sort = Enum.Parse<TaskSortOrder>(tag);
        TaskSort.Save(_store, _sort);
        Refresh();
    }

    private void OnShowDoneChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        _showDone = ShowDoneBox.IsChecked == true;
        _store.SetSetting(ShowDoneSettingKey, _showDone ? null : "0");
        Refresh();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control)
        {
            return;
        }
        if (e.Key == Key.F)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Z && e.OriginalSource is not TextBox && _undo.Count > 0)
        {
            Undo();
            e.Handled = true;
        }
    }

    // ---- Add, tick off -----------------------------------------------------

    private void OnNewTaskKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddTypedTask();
            e.Handled = true;
        }
    }

    private void OnAddClicked(object sender, RoutedEventArgs e) => AddTypedTask();

    private void AddTypedTask()
    {
        var text = TaskText.Normalize(NewTaskText.Text);
        if (text.Length == 0)
        {
            return;
        }
        _store.Add(text);
        NewTaskText.Clear();
        Refresh();
    }

    /// <summary>
    /// Checked/Unchecked rather than Click, so ticking by keyboard, Narrator or other UI Automation works too. The
    /// binding also sets IsChecked when rows are built; that matches the task, so it's ignored.
    /// </summary>
    private void OnTaskToggled(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: long id, DataContext: TaskRow row } box && row.IsDone != (box.IsChecked == true))
        {
            _store.SetDone(id, box.IsChecked == true);
            Refresh();
            _tasksChanged();
        }
    }

    // ---- Edit, delete, undo --------------------------------------------------

    private void OnTaskListKeyDown(object sender, KeyEventArgs e)
    {
        if (TaskList.SelectedItem is not TaskRow row)
        {
            return;
        }
        if (e.Key == Key.Delete)
        {
            DeleteTask(row);
            e.Handled = true;
        }
        else if (e.Key == Key.F2)
        {
            EditTask(row);
            e.Handled = true;
        }
    }

    private void OnTaskDoubleClicked(object sender, MouseButtonEventArgs e)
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
        var dialog = new EditTaskWindow(_store, row.Item) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            Refresh();
            _tasksChanged();
        }
    }

    private void DeleteTask(TaskRow row)
    {
        if (_store.Delete(row.Id) is { } deleted)
        {
            ShowUndo([deleted], $"Deleted “{TaskText.Preview(deleted.Text, 50)}”");
        }
        Refresh();
        _tasksChanged();
    }

    private void OnClearDoneClicked(object sender, RoutedEventArgs e)
    {
        var cleared = _store.DeleteDone();
        if (cleared.Count > 0)
        {
            ShowUndo(cleared, cleared.Count == 1 ? "Cleared 1 completed task" : $"Cleared {cleared.Count} completed tasks");
        }
        Refresh();
        _tasksChanged();
    }

    private void ShowUndo(IReadOnlyList<TaskItem> deleted, string message)
    {
        _undo = deleted;
        UndoText.Text = message;
        UndoBar.Visibility = Visibility.Visible;
        _undoTimer.Stop();
        _undoTimer.Start();
    }

    private void HideUndo()
    {
        _undoTimer.Stop();
        _undo = [];
        UndoBar.Visibility = Visibility.Collapsed;
    }

    private void OnUndoClicked(object sender, RoutedEventArgs e) => Undo();

    private void OnUndoDismissClicked(object sender, RoutedEventArgs e) => HideUndo();

    private void Undo()
    {
        if (_undo.Count == 0)
        {
            return;
        }
        _store.Restore(_undo);
        HideUndo();
        Refresh();
        _tasksChanged();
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
            HideUndo();
            Hide();
        }
        base.OnClosing(e);
    }
}
