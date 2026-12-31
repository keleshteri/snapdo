using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using static SnapDo.App.Interop.NativeMethods;

namespace SnapDo.App.Voice;

/// <summary>
/// The small "Listening…" bar at the bottom of the screen: a level meter and the words as they are recognized.
/// It never takes focus or clicks, so the app you are in stays active.
/// </summary>
public partial class VoiceOverlay : Window
{
    private static readonly Brush Listening = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly Brush Working = new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA));
    private static readonly Brush Problem = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));

    public VoiceOverlay()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT));
            // Left out of screenshots, recordings and screen sharing (Windows 10 2004 and later; older ones show it).
            SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
        };
        SizeChanged += (_, _) => PlaceAtBottom();
    }

    /// <summary>Bottom centre of the main screen's work area, above the taskbar.</summary>
    private void PlaceAtBottom()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Bottom - ActualHeight - 24;
    }

    public void ShowListening(string status)
    {
        MicGlyph.Foreground = Listening;
        MicGlyph.Text = ""; // microphone
        StatusText.Text = status;
        Meter.Visibility = Visibility.Visible;
        if (!IsVisible)
        {
            LiveText.Text = string.Empty;
            LiveText.Visibility = Visibility.Collapsed;
            LevelBar.Width = 0;
            Show();
        }
    }

    public void ShowWorking(string status)
    {
        MicGlyph.Foreground = Working;
        MicGlyph.Text = ""; // sync
        StatusText.Text = status;
        LevelBar.Width = 0;
        if (!IsVisible)
        {
            Show();
        }
    }

    public void ShowProblem(string message)
    {
        MicGlyph.Foreground = Problem;
        MicGlyph.Text = ""; // warning
        StatusText.Text = message;
        Meter.Visibility = Visibility.Collapsed;
        if (!IsVisible)
        {
            LiveText.Visibility = Visibility.Collapsed;
            Show();
        }
    }

    /// <param name="level">0..1</param>
    public void SetLevel(float level) => LevelBar.Width = 64 * Math.Clamp(level, 0, 1);

    public void SetText(string text, bool rightToLeft)
    {
        LiveText.Text = text;
        LiveText.FlowDirection = rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        LiveText.TextAlignment = TextAlignment.Left; // follows FlowDirection: right-aligned for Persian and Arabic
        LiveText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
