using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>
/// v0 task window: proves the full stack works end to end (WPF -> Core -> SQLite).
/// The hotkey, text capture and quick-add popup arrive in v1.
/// </summary>
public partial class MainWindow : Window
{
    private readonly TaskStore _store;

    /// <summary>When false, closing the window just hides it back to the tray.</summary>
    public bool AllowClose { get; set; }

    public MainWindow(TaskStore store)
    {
        _store = store;
        InitializeComponent();
    }

    public void Refresh()
    {
        var tasks = _store.GetAll();
        TaskList.ItemsSource = tasks;
        var open = tasks.Count(t => !t.IsDone);
        StatusText.Text = $"v0 · {open} open / {tasks.Count} total · {AppPaths.DatabasePath}";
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
    }

    private void OnTaskToggled(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: long id } box)
        {
            _store.SetDone(id, box.IsChecked == true);
            Refresh();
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
