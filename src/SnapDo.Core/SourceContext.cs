using System.Text.RegularExpressions;

namespace SnapDo.Core;

/// <summary>
/// Pure rules for turning raw foreground-window info into useful task context:
/// which apps are browsers, private-window detection, URL cleanup and short labels.
/// </summary>
public static partial class SourceContext
{
    public const int MaxLabelLength = 90;

    public enum BrowserKind { None, Chromium, Firefox }

    private static readonly Dictionary<string, BrowserKind> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = BrowserKind.Chromium,
        ["msedge"] = BrowserKind.Chromium,
        ["brave"] = BrowserKind.Chromium,
        ["vivaldi"] = BrowserKind.Chromium,
        ["opera"] = BrowserKind.Chromium,
        ["firefox"] = BrowserKind.Firefox,
    };

    public static BrowserKind GetBrowserKind(string? processName) =>
        processName is not null && Browsers.TryGetValue(StripExe(processName), out var kind) ? kind : BrowserKind.None;

    /// <summary>True for Incognito / InPrivate / Private Browsing windows: their URLs are never stored.</summary>
    public static bool IsPrivateWindow(string? windowTitle)
    {
        if (string.IsNullOrEmpty(windowTitle))
        {
            return false;
        }
        var t = Clean(windowTitle);
        return t.Contains("(Incognito)", StringComparison.OrdinalIgnoreCase)
            || t.Contains("InPrivate", StringComparison.OrdinalIgnoreCase)
            || t.Contains("Private Browsing", StringComparison.OrdinalIgnoreCase)
            || t.EndsWith("- Private", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Turns address-bar text into an absolute http(s) URL, or null.
    /// "github.com/x" becomes "https://github.com/x"; search text and browser-internal pages give null.
    /// </summary>
    public static string? NormalizeUrl(string? addressBarText)
    {
        if (string.IsNullOrWhiteSpace(addressBarText))
        {
            return null;
        }
        var s = addressBarText.Trim();
        if (s.Contains(' '))
        {
            return null; // Typed search terms, not a URL.
        }
        if (!s.Contains("://", StringComparison.Ordinal))
        {
            if (!s.Contains('.') && !s.StartsWith("localhost", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            s = "https://" + s;
        }
        return Uri.TryCreate(s, UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.AbsoluteUri
            : null;
    }

    /// <summary>Short label for a source, e.g. "Slack · #design (Acme)" or "Google Chrome · Pull request #1".</summary>
    public static string Describe(TaskSource source)
    {
        var app = FirstNonEmpty(source.AppName, source.ProcessName) ?? "Unknown app";
        var context = CleanTitle(source.ProcessName, source.WindowTitle, app);
        var label = string.IsNullOrEmpty(context) ? app : $"{app} · {context}";
        return label.Length <= MaxLabelLength ? label : label[..(MaxLabelLength - 1)].TrimEnd() + "…";
    }

    /// <summary>Removes the app's own name and noise from a window title, leaving the useful part.</summary>
    public static string CleanTitle(string? processName, string? windowTitle, string? appName = null)
    {
        if (string.IsNullOrWhiteSpace(windowTitle))
        {
            return string.Empty;
        }
        var title = Clean(windowTitle);
        var process = StripExe(processName ?? string.Empty).ToLowerInvariant();

        switch (process)
        {
            case "slack":
                var slack = SlackTitle().Match(title);
                if (slack.Success)
                {
                    var name = slack.Groups["name"].Value.Trim();
                    var kind = slack.Groups["kind"].Value;
                    if (kind.Contains("channel", StringComparison.OrdinalIgnoreCase) && !name.StartsWith('#'))
                    {
                        name = "#" + name;
                    }
                    return $"{name} ({slack.Groups["ws"].Value.Trim()})";
                }
                title = SlackSuffix().Replace(title, string.Empty);
                title = SlackSimple().Replace(title, "${name} (${ws})");
                break;
            case "msedge":
                title = EdgeSuffix().Replace(title, string.Empty);
                break;
            case "chrome" or "brave" or "vivaldi" or "opera":
                title = ChromiumSuffix().Replace(title, string.Empty);
                break;
            case "firefox":
                title = FirefoxSuffix().Replace(title, string.Empty);
                break;
            case "ms-teams" or "teams":
                title = TeamsSuffix().Replace(title, string.Empty);
                break;
            case "olk" or "outlook":
                title = OutlookSuffix().Replace(title, string.Empty);
                break;
            default:
                if (!string.IsNullOrEmpty(appName))
                {
                    title = Regex.Replace(title, @"\s+[-–—|]\s+" + Regex.Escape(appName) + "$", string.Empty, RegexOptions.IgnoreCase);
                }
                break;
        }

        title = title.Trim();
        return string.Equals(title, appName, StringComparison.OrdinalIgnoreCase)
               || string.Equals(title, process, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : title;
    }

    private static string Clean(string s) => s.Replace("​", string.Empty).Trim();

    private static string StripExe(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    // "design (Channel) - Acme - Slack", "Sara (DM) - Acme - Slack"
    [GeneratedRegex(@"^(?<name>.+?) \((?<kind>Channel|Private channel|DM|Direct message|Group DM)\) - (?<ws>.+?) - Slack$", RegexOptions.IgnoreCase)]
    private static partial Regex SlackTitle();

    // "#design - Acme" after the " - Slack" suffix is removed
    [GeneratedRegex(@"^(?<name>[#@].+?) - (?<ws>[^-]+)$")]
    private static partial Regex SlackSimple();

    [GeneratedRegex(@"\s+[-|]\s+Slack$", RegexOptions.IgnoreCase)]
    private static partial Regex SlackSuffix();

    // "Page and 2 more pages - Work - Microsoft Edge", "Page - Microsoft Edge"
    [GeneratedRegex(@"(?: and \d+ more pages?)?(?: - [^-]+)? - Microsoft Edge$", RegexOptions.IgnoreCase)]
    private static partial Regex EdgeSuffix();

    [GeneratedRegex(@" - (?:Google Chrome|Brave|Vivaldi|Opera)(?: \(Incognito\))?$", RegexOptions.IgnoreCase)]
    private static partial Regex ChromiumSuffix();

    [GeneratedRegex(@" [—-] (?:Mozilla Firefox|Firefox)(?: Private Browsing)?$", RegexOptions.IgnoreCase)]
    private static partial Regex FirefoxSuffix();

    [GeneratedRegex(@" \| Microsoft Teams$", RegexOptions.IgnoreCase)]
    private static partial Regex TeamsSuffix();

    [GeneratedRegex(@" - (?:[^-]+ - )?Outlook$", RegexOptions.IgnoreCase)]
    private static partial Regex OutlookSuffix();
}
