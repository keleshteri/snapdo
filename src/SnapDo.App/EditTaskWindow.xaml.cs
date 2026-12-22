using System.Windows;
using System.Windows.Input;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>Dialog to change a task's text. Returns true from ShowDialog when the text was saved.</summary>
public partial class EditTaskWindow : Window
{
    private readonly TaskStore _store;
    private readonly TaskItem _task;

    public EditTaskWindow(TaskStore store, TaskItem task, bool syncsOnline)
    {
        _store = store;
        _task = task;
        InitializeComponent();

        TaskTextBox.Text = task.Text;
        SyncNote.Visibility = syncsOnline && task.RemoteId is not null ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            TaskTextBox.Focus();
            TaskTextBox.CaretIndex = TaskTextBox.Text.Length;
        };
    }

    private void OnTaskTextPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            Save();
        }
    }

    private void OnSaveClicked(object sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        var text = TaskText.Normalize(TaskTextBox.Text);
        if (text.Length == 0)
        {
            return; // An empty task would be a delete; that has its own button.
        }
        if (text != _task.Text)
        {
            _store.UpdateText(_task.Id, text);
        }
        DialogResult = true;
    }
}
