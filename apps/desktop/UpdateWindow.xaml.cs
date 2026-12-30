using System.ComponentModel;
using System.Windows;
using SnapDo.Core;
using SnapDo.Core.Updates;

namespace SnapDo.App;

/// <summary>Shows a new version and installs it: Update now, Later, or Skip this version.</summary>
public partial class UpdateWindow : Window
{
    private readonly UpdateService _updates;
    private readonly UpdateInfo _update;
    private readonly Action<string> _restart;
    private CancellationTokenSource? _cts;

    /// <param name="restart">Called with the exe path once the new version is in place.</param>
    public UpdateWindow(UpdateService updates, UpdateInfo update, Action<string> restart)
    {
        _updates = updates;
        _update = update;
        _restart = restart;
        InitializeComponent();

        HeadingText.Text = $"SnapDo {update.Version} is available";
        SubText.Text = $"You have {AppInfo.Version}.";
        NotesBox.Text = string.IsNullOrWhiteSpace(update.Notes) ? "No release notes." : update.Notes.Trim();

        if (UpdateService.InstalledExe is null)
        {
            // Development build: can't replace itself, so send the user to the download instead.
            UpdateButton.Content = "Download…";
            SubText.Text += " This copy can't update itself (development build).";
        }
    }

    private async void OnUpdateClicked(object sender, RoutedEventArgs e)
    {
        if (UpdateService.InstalledExe is null)
        {
            UpdateService.OpenReleasePage(_update);
            Close();
            return;
        }

        UpdateButton.IsEnabled = SkipButton.IsEnabled = false;
        LaterButton.Content = "Cancel";
        ErrorText.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressText.Text = "Downloading…";
        _cts = new CancellationTokenSource();

        var progress = new Progress<double>(p =>
        {
            Progress.Value = p;
            ProgressText.Text = $"Downloading… {p:P0}";
        });

        try
        {
            var exe = await _updates.InstallAsync(_update, progress, _cts.Token);
            ProgressText.Text = "Restarting…";
            _restart(exe);
        }
        catch (OperationCanceledException)
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            ResetButtons();
        }
        catch (UpdateException ex)
        {
            ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error("Update failed", ex);
            ShowError("The update failed. Nothing was changed. See snapdo.log in %AppData%\\SnapDo.");
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void ShowError(string message)
    {
        ProgressPanel.Visibility = Visibility.Collapsed;
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        ResetButtons();
    }

    private void ResetButtons()
    {
        UpdateButton.IsEnabled = SkipButton.IsEnabled = true;
        LaterButton.Content = "Later";
    }

    private void OnLaterClicked(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            return;
        }
        Close();
    }

    private void OnSkipClicked(object sender, RoutedEventArgs e)
    {
        _updates.Skip(_update);
        Close();
    }

    private void OnReleasePageClicked(object sender, RoutedEventArgs e) => UpdateService.OpenReleasePage(_update);

    protected override void OnClosing(CancelEventArgs e)
    {
        _cts?.Cancel();
        base.OnClosing(e);
    }
}
