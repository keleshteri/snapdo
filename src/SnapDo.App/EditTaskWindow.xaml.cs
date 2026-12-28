using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>Dialog to change a task's text, due date and reminder. Returns true from ShowDialog when something was saved.</summary>
public partial class EditTaskWindow : Window
{
    private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));

    private readonly TaskStore _store;
    private readonly TaskItem _task;
    private readonly Brush _hintBrush;

    public EditTaskWindow(TaskStore store, TaskItem task)
    {
        _store = store;
        _task = task;
        InitializeComponent();
        _hintBrush = DueHint.Foreground;

        TaskTextBox.Text = task.Text;
        if (task.Due is { } due)
        {
            DueDatePicker.SelectedDate = due.Date;
            DueTimeBox.Text = due.HasTime ? due.At.ToLocalTime().ToString("t") : string.Empty;
            RemindBox.IsChecked = due.Remind;
        }
        UpdateDueControls();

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

    private void OnTodayClicked(object sender, RoutedEventArgs e) => DueDatePicker.SelectedDate = DateTime.Today;

    private void OnTomorrowClicked(object sender, RoutedEventArgs e) => DueDatePicker.SelectedDate = DateTime.Today.AddDays(1);

    private void OnNextWeekClicked(object sender, RoutedEventArgs e)
    {
        // Next Monday.
        var days = ((int)DayOfWeek.Monday - (int)DateTime.Today.DayOfWeek + 7) % 7;
        DueDatePicker.SelectedDate = DateTime.Today.AddDays(days == 0 ? 7 : days);
    }

    private void OnClearDueClicked(object sender, RoutedEventArgs e)
    {
        DueDatePicker.SelectedDate = null;
        DueTimeBox.Clear();
        RemindBox.IsChecked = false;
    }

    private void OnDueChanged(object sender, RoutedEventArgs e) => UpdateDueControls();

    private void OnDueTimeChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdateDueControls();

    /// <summary>The due date the controls describe; false if the time can't be read.</summary>
    private bool TryReadDue(out TaskDue? due)
    {
        due = null;
        if (DueDatePicker.SelectedDate is not { } date)
        {
            return string.IsNullOrWhiteSpace(DueTimeBox.Text);
        }
        var remind = RemindBox.IsChecked == true;
        if (string.IsNullOrWhiteSpace(DueTimeBox.Text))
        {
            due = TaskDue.OnDate(date, remind);
            return true;
        }
        if (!TimeOfDayParser.TryParse(DueTimeBox.Text, out var time))
        {
            return false;
        }
        due = TaskDue.OnDateTime(date.Date + time, remind);
        return true;
    }

    private void UpdateDueControls()
    {
        if (DueHint is null)
        {
            return; // Still loading.
        }
        var hasDate = DueDatePicker.SelectedDate is not null;
        RemindBox.IsEnabled = hasDate;
        ClearDueButton.IsEnabled = hasDate || DueTimeBox.Text.Length > 0;

        DueHint.Foreground = _hintBrush;
        if (!TryReadDue(out var due))
        {
            DueHint.Foreground = ErrorBrush;
            DueHint.Text = hasDate ? "Type a time such as 15:00 or 3pm, or leave it empty." : "Pick a date for this time.";
        }
        else if (due is null)
        {
            DueHint.Text = "No due date.";
        }
        else
        {
            var now = DateTimeOffset.Now;
            DueHint.Text = $"Due: {due.Describe(now)}"
                           + (due.ReminderAt is { } at
                               ? at <= now
                                   ? ". That time has passed, so SnapDo reminds you right away."
                                   : $". SnapDo reminds you {(due.HasTime ? "then" : $"at {at.ToLocalTime():t} that day")} (while it's running)."
                               : ".");
        }
    }

    private void Save()
    {
        var text = TaskText.Normalize(TaskTextBox.Text);
        if (text.Length == 0)
        {
            return; // An empty task would be a delete; that has its own button.
        }
        if (!TryReadDue(out var due))
        {
            DueTimeBox.Focus();
            DueTimeBox.SelectAll();
            return;
        }
        if (text != _task.Text)
        {
            _store.UpdateText(_task.Id, text);
        }
        if (due != _task.Due)
        {
            _store.SetDue(_task.Id, due);
        }
        DialogResult = true;
    }
}
