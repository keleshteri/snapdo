using System.Windows;
using System.Windows.Controls;

namespace SnapDo.App;

public partial class SettingsWindow : Window
{
    private readonly UpdateService _updates;
    private readonly Func<Task> _checkForUpdates;

    public SettingsWindow(UpdateService updates, Func<Task> checkForUpdates)
    {
        _updates = updates;
        _checkForUpdates = checkForUpdates;
        InitializeComponent();

        VersionText.Text = $"You have SnapDo {AppInfo.Version}.";
        AutoUpdateBox.IsChecked = _updates.AutoCheckEnabled;
    }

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
}
