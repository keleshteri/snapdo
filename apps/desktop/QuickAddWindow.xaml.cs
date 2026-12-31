using System.Windows;
using System.Windows.Input;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>
/// Small always-on-top popup that opens on the hotkey, pre-filled with the captured text
/// and showing where it came from. Enter saves, Esc or clicking elsewhere cancels.
/// </summary>
public partial class QuickAddWindow : Window
{
    private readonly TaskStore _store;
    private TaskSource? _source;
    private bool _closing;

    /// <summary>Raised after a task has been saved.</summary>
    public event EventHandler<TaskItem>? TaskAdded;

    public QuickAddWindow(TaskStore store, string? capturedText, string? note, TaskSource? source)
    {
        _store = store;
        _source = source is { IsEmpty: false } ? source : null;
        InitializeComponent();

        TaskTextBox.Text = TaskText.Normalize(capturedText);
        if (!string.IsNullOrEmpty(note))
        {
            NoteText.Text = note;
            NoteText.Visibility = Visibility.Visible;
        }
        if (_source is not null)
        {
            SourceText.Text = $"from {_source.Label}";
            SourcePanel.ToolTip = _source.Url ?? _source.WindowTitle;
            SourcePanel.Visibility = Visibility.Visible;
        }

        Loaded += (_, _) =>
        {
            Activate();
            TaskTextBox.Focus();
            TaskTextBox.SelectAll();
        };
        Deactivated += (_, _) => CloseOnce();
    }

    /// <summary>Adds spoken words at the end of the task text (voice input while the popup is open).</summary>
    public void AppendText(string text)
    {
        var current = TaskTextBox.Text.TrimEnd();
        TaskTextBox.Text = current.Length == 0 ? text : current + " " + text;
        TaskTextBox.CaretIndex = TaskTextBox.Text.Length;
        Activate();
        TaskTextBox.Focus();
    }

    private void OnRemoveSourceClicked(object sender, RoutedEventArgs e)
    {
        _source = null;
        SourcePanel.Visibility = Visibility.Collapsed;
        TaskTextBox.Focus();
    }

    private void OnTaskTextPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseOnce();
        }
        else if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            Save();
        }
    }

    private void Save()
    {
        var text = TaskText.Normalize(TaskTextBox.Text);
        if (text.Length == 0)
        {
            return;
        }

        try
        {
            var item = _store.Add(text, _source);
            TaskAdded?.Invoke(this, item);
            CloseOnce();
        }
        catch (Exception ex)
        {
            Log.Error("Saving task failed", ex);
            NoteText.Text = "Couldn't save the task. See snapdo.log in %AppData%\\SnapDo.";
            NoteText.Visibility = Visibility.Visible;
        }
    }

    private void CloseOnce()
    {
        if (_closing)
        {
            return;
        }
        _closing = true;
        Close();
    }
}
