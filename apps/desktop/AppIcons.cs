using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapDo.App.Interop;
using SnapDo.Core;

namespace SnapDo.App;

/// <summary>
/// Small icons for task sources: the real icon of the app's .exe when Windows can read it.
/// Icons are cached per .exe path; a missing or unreadable file gives null (the list shows a letter badge).
/// </summary>
public static class AppIcons
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? For(TaskSource? source)
    {
        var path = source?.ExePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        if (Cache.TryGetValue(path, out var cached))
        {
            return cached;
        }
        var icon = Load(path);
        Cache[path] = icon;
        return icon;
    }

    private static ImageSource? Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            var info = new NativeMethods.SHFILEINFO();
            var ok = NativeMethods.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
                NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON);
            if (ok == IntPtr.Zero || info.hIcon == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                var image = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally
            {
                NativeMethods.DestroyIcon(info.hIcon);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            Log.Info($"No icon for {Path.GetFileName(path)}: {ex.GetType().Name}");
            return null;
        }
    }

    // Brand-like colours for well-known sources, so a "C" badge reads as ClickUp at a glance.
    private static readonly Dictionary<string, Color> KnownColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["slack"] = Color.FromRgb(0x4A, 0x15, 0x4B),
        ["clickup"] = Color.FromRgb(0x7B, 0x68, 0xEE),
        ["github"] = Color.FromRgb(0x24, 0x29, 0x2F),
        ["gitlab"] = Color.FromRgb(0xE2, 0x43, 0x29),
        ["teams"] = Color.FromRgb(0x5B, 0x5F, 0xC7),
        ["outlook"] = Color.FromRgb(0x0F, 0x6C, 0xBD),
        ["gmail"] = Color.FromRgb(0xC5, 0x22, 0x1F),
        ["jira"] = Color.FromRgb(0x00, 0x52, 0xCC),
        ["linear"] = Color.FromRgb(0x5E, 0x6A, 0xD2),
        ["notion"] = Color.FromRgb(0x19, 0x19, 0x19),
        ["trello"] = Color.FromRgb(0x00, 0x79, 0xBF),
        ["discord"] = Color.FromRgb(0x58, 0x65, 0xF2),
        ["whatsapp"] = Color.FromRgb(0x12, 0x8C, 0x7E),
        ["telegram"] = Color.FromRgb(0x22, 0x9E, 0xD9),
        ["google-docs"] = Color.FromRgb(0x1A, 0x73, 0xE8),
    };

    /// <summary>A steady colour per source, for the letter badge when there is no icon.</summary>
    public static Brush BadgeBrush(string key)
    {
        if (KnownColors.TryGetValue(key, out var known))
        {
            var knownBrush = new SolidColorBrush(known);
            knownBrush.Freeze();
            return knownBrush;
        }
        Color[] palette =
        [
            Color.FromRgb(0x4A, 0x15, 0x4B), // aubergine
            Color.FromRgb(0x7B, 0x68, 0xEE), // violet
            Color.FromRgb(0x0B, 0x6E, 0x99), // blue
            Color.FromRgb(0x1A, 0x7F, 0x37), // green
            Color.FromRgb(0xBC, 0x4C, 0x00), // orange
            Color.FromRgb(0x57, 0x60, 0x6A), // grey
        ];
        var hash = 0;
        foreach (var c in key)
        {
            hash = unchecked(hash * 31 + c);
        }
        var brush = new SolidColorBrush(palette[(hash & 0x7FFFFFFF) % palette.Length]);
        brush.Freeze();
        return brush;
    }
}
