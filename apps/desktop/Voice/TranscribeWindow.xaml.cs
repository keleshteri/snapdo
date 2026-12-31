using System.IO;
using System.Windows;
using Microsoft.Win32;
using SnapDo.Core;

namespace SnapDo.App.Voice;

/// <summary>
/// Turns a voice message (Telegram, WhatsApp…) or another audio file into text you can save as a task or copy.
/// Open one from the tray menu, or drop it on this window or on the task list.
/// </summary>
public partial class TranscribeWindow : Window
{
    private readonly App _app;
    private CancellationTokenSource? _running;
    private string? _fileName;

    internal TranscribeWindow(App app)
    {
        _app = app;
        InitializeComponent();
        Closed += (_, _) => _running?.Cancel();
        ShowIdle();
    }

    /// <summary>Asks for a file; false if none was chosen.</summary>
    public bool ChooseFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Transcribe a voice message",
            Filter = AudioFile.DialogFilter,
            InitialDirectory = DefaultFolder(),
        };
        if (dialog.ShowDialog(this.IsVisible ? this : null) != true)
        {
            return false;
        }
        _ = TranscribeAsync(dialog.FileName);
        return true;
    }

    /// <summary>Telegram Desktop saves voice messages to Downloads\Telegram Desktop.</summary>
    private static string DefaultFolder()
    {
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var telegram = Path.Combine(downloads, "Telegram Desktop");
        return Directory.Exists(telegram) ? telegram : downloads;
    }

    public async Task TranscribeAsync(string path)
    {
        _running?.Cancel();
        var cancel = new CancellationTokenSource();
        _running = cancel;
        _fileName = Path.GetFileName(path);
        FileText.Text = _fileName;
        StatusText.ClearValue(ForegroundProperty);
        StatusText.Text = "Reading the file…";
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        TranscriptBox.Text = string.Empty;
        SetButtons(busy: true);
        try
        {
            var progress = new Progress<double>(p =>
            {
                if (!cancel.IsCancellationRequested)
                {
                    Progress.IsIndeterminate = false;
                    Progress.Value = p;
                    StatusText.Text = $"Writing it down… {p:P0}";
                }
            });
            var result = await _app.Voice.TranscribeFileAsync(path, progress, cancel.Token);
            if (cancel.IsCancellationRequested)
            {
                return;
            }
            TranscriptBox.Text = result.Text;
            TranscriptBox.FlowDirection = result.Language?.IsRightToLeft == true ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            StatusText.Text = result.Text.Length == 0
                ? "No speech found in this file."
                : $"{result.Language?.Name ?? "Done"}. Check the text, then save it as a task or copy it.";
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is AudioFileException or SnapDo.Core.Voice.VoiceModelException)
        {
            Log.Error("Voice message: transcription failed", ex);
            ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error("Voice message: transcription failed", ex);
            ShowError("Something went wrong. See snapdo.log in %AppData%\\SnapDo.");
        }
        finally
        {
            if (ReferenceEquals(_running, cancel))
            {
                _running = null;
                Progress.Visibility = Visibility.Collapsed;
                SetButtons(busy: false);
            }
        }
    }

    private void ShowIdle()
    {
        FileText.Text = "Voice message";
        StatusText.Text = $"Choose a voice message or audio file, or drop one here. Telegram Desktop: right-click a voice message → Save As. " +
                          $"Recognized on this PC; up to {AudioFile.MaxLength.TotalMinutes:0} minutes.";
        Progress.Visibility = Visibility.Collapsed;
        SetButtons(busy: false);
    }

    private void ShowError(string message)
    {
        StatusText.Text = message;
        StatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xCF, 0x22, 0x2E));
    }

    private void SetButtons(bool busy)
    {
        var hasText = !busy && TranscriptBox.Text.Trim().Length > 0;
        SaveButton.IsEnabled = hasText;
        CopyButton.IsEnabled = hasText;
        TranscriptBox.IsReadOnly = busy;
    }

    private void OnSaveClicked(object sender, RoutedEventArgs e)
    {
        var text = TaskText.Normalize(TranscriptBox.Text);
        if (text.Length == 0)
        {
            return;
        }
        _app.SaveVoiceMessageTask(text, _fileName);
        Close();
    }

    private void OnCopyClicked(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(TranscriptBox.Text.Trim());
        StatusText.ClearValue(ForegroundProperty);
        StatusText.Text = "Copied. Press Ctrl+V to paste it.";
    }

    private void OnTranscriptChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => SetButtons(_running is not null);

    private void OnOpenClicked(object sender, RoutedEventArgs e) => ChooseFile();

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedAudio(e.Data) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DroppedAudio(e.Data) is { } path)
        {
            _ = TranscribeAsync(path);
        }
    }

    /// <summary>The first audio file in what's being dragged, or null.</summary>
    internal static string? DroppedAudio(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files
            ? files.FirstOrDefault(AudioFile.IsAudio)
            : null;
}
