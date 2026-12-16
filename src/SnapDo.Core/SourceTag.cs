using System.Text;
using System.Text.RegularExpressions;

namespace SnapDo.Core;

/// <summary>
/// Short, stable name for where a task came from, e.g. "slack" / "Slack" or "clickup" / "ClickUp".
/// Used to filter the task list and as the Todoist label. Web apps opened in a browser
/// count as the web app (ClickUp in Edge is "clickup"), other web pages are "browser".
/// </summary>
public sealed record SourceTag(string Key, string DisplayName)
{
    public const string ManualKey = "manual";
    public const string BrowserKey = "browser";
    public const int MaxKeyLength = 40;

    public static readonly SourceTag Manual = new(ManualKey, "Typed in SnapDo");

    // Desktop apps by process name.
    private static readonly Dictionary<string, SourceTag> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["slack"] = new("slack", "Slack"),
        ["clickup"] = new("clickup", "ClickUp"),
        ["ms-teams"] = new("teams", "Teams"),
        ["teams"] = new("teams", "Teams"),
        ["olk"] = new("outlook", "Outlook"),
        ["outlook"] = new("outlook", "Outlook"),
        ["discord"] = new("discord", "Discord"),
        ["whatsapp"] = new("whatsapp", "WhatsApp"),
        ["whatsapp.root"] = new("whatsapp", "WhatsApp"),
        ["telegram"] = new("telegram", "Telegram"),
        ["notion"] = new("notion", "Notion"),
        ["linear"] = new("linear", "Linear"),
        ["code"] = new("vscode", "VS Code"),
        ["winword"] = new("word", "Word"),
        ["excel"] = new("excel", "Excel"),
        ["onenote"] = new("onenote", "OneNote"),
        ["obsidian"] = new("obsidian", "Obsidian"),
        ["zoom"] = new("zoom", "Zoom"),
    };

    // Web apps by host (exact host or any subdomain of it).
    private static readonly (string Host, SourceTag Tag)[] Sites =
    [
        ("slack.com", new("slack", "Slack")),
        ("clickup.com", new("clickup", "ClickUp")),
        ("teams.microsoft.com", new("teams", "Teams")),
        ("teams.live.com", new("teams", "Teams")),
        ("outlook.office.com", new("outlook", "Outlook")),
        ("outlook.office365.com", new("outlook", "Outlook")),
        ("outlook.live.com", new("outlook", "Outlook")),
        ("mail.google.com", new("gmail", "Gmail")),
        ("github.com", new("github", "GitHub")),
        ("gitlab.com", new("gitlab", "GitLab")),
        ("atlassian.net", new("jira", "Jira")),
        ("linear.app", new("linear", "Linear")),
        ("notion.so", new("notion", "Notion")),
        ("trello.com", new("trello", "Trello")),
        ("discord.com", new("discord", "Discord")),
        ("web.whatsapp.com", new("whatsapp", "WhatsApp")),
        ("web.telegram.org", new("telegram", "Telegram")),
        ("docs.google.com", new("google-docs", "Google Docs")),
    ];

    // Web apps by window-title suffix, for browser windows whose URL wasn't stored (e.g. private windows).
    private static readonly (string Suffix, SourceTag Tag)[] TitleSuffixes =
    [
        ("Slack", new("slack", "Slack")),
        ("ClickUp", new("clickup", "ClickUp")),
        ("Gmail", new("gmail", "Gmail")),
        ("GitHub", new("github", "GitHub")),
        ("Jira", new("jira", "Jira")),
        ("Notion", new("notion", "Notion")),
        ("Microsoft Teams", new("teams", "Teams")),
        ("Outlook", new("outlook", "Outlook")),
    ];

    public static SourceTag For(TaskSource? source)
    {
        if (source is null || source.IsEmpty)
        {
            return Manual;
        }

        var process = StripExe(source.ProcessName ?? string.Empty);
        if (SourceContext.GetBrowserKind(process) != SourceContext.BrowserKind.None)
        {
            return ForWebPage(source) ?? new SourceTag(BrowserKey, "Browser");
        }
        if (Apps.TryGetValue(process, out var app))
        {
            return app;
        }

        var display = FirstNonEmpty(source.AppName, process) ?? "Other app";
        var key = ToKey(process.Length > 0 ? process : display);
        return new SourceTag(key.Length > 0 ? key : "app", display);
    }

    private static SourceTag? ForWebPage(TaskSource source)
    {
        if (source.Url is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var host = uri.Host.ToLowerInvariant();
            foreach (var (siteHost, tag) in Sites)
            {
                if (host == siteHost || host.EndsWith("." + siteHost, StringComparison.Ordinal))
                {
                    return tag;
                }
            }
        }

        var title = (source.WindowTitle ?? string.Empty).Replace("\u200B", string.Empty).Trim();
        foreach (var (suffix, tag) in TitleSuffixes)
        {
            // "Task | ClickUp - Microsoft Edge", "ClickUp | Board", "Inbox - me@x.com - Gmail"
            var pattern = $@"(?:^|\s[|\-–—]\s){Regex.Escape(suffix)}(?:\s[|\-–—]\s|$)";
            if (Regex.IsMatch(title, pattern, RegexOptions.IgnoreCase))
            {
                return tag;
            }
        }
        return null;
    }

    /// <summary>Lowercase letters, digits and dashes only, so it is a valid, readable Todoist label.</summary>
    public static string ToKey(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else if (sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }
        }
        var key = sb.ToString().Trim('-');
        return key.Length <= MaxKeyLength ? key : key[..MaxKeyLength].TrimEnd('-');
    }

    private static string StripExe(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
