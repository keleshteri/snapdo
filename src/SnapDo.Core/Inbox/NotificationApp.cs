using System.Text.RegularExpressions;

namespace SnapDo.Core.Inbox;

/// <summary>
/// The app that sent a notification, from its Windows app id (AUMID), e.g.
/// "91750D7E.Slack_8she8kybcnzg4!Slack" is Slack. <see cref="Key"/> is stable and used in settings.
/// </summary>
public sealed partial record NotificationApp(string Key, string DisplayName, bool IsBrowser)
{
    // Matched against the id's words: "91750D7E.Slack_8she8kybcnzg4!Slack" → 91750d7e, slack, 8she8kybcnzg4, slack.
    private static readonly Dictionary<string, NotificationApp> Known = new()
    {
        ["slack"] = new("slack", "Slack", false),
        ["clickup"] = new("clickup", "ClickUp", false),
        ["msteams"] = new("teams", "Teams", false),
        ["teams"] = new("teams", "Teams", false),
        ["outlookforwindows"] = new("outlook", "Outlook", false),
        ["outlook"] = new("outlook", "Outlook", false),
        ["olk"] = new("outlook", "Outlook", false),
        ["discord"] = new("discord", "Discord", false),
        ["whatsapp"] = new("whatsapp", "WhatsApp", false),
        ["whatsappdesktop"] = new("whatsapp", "WhatsApp", false),
        ["telegram"] = new("telegram", "Telegram", false),
        ["zoom"] = new("zoom", "Zoom", false),
        ["notion"] = new("notion", "Notion", false),
        ["linear"] = new("linear", "Linear", false),
        ["chrome"] = new("chrome", "Google Chrome", true),
        ["msedge"] = new("edge", "Microsoft Edge", true),
        ["microsoftedge"] = new("edge", "Microsoft Edge", true),
        ["brave"] = new("brave", "Brave", true),
        ["vivaldi"] = new("vivaldi", "Vivaldi", true),
        ["opera"] = new("opera", "Opera", true),
        ["firefox"] = new("firefox", "Firefox", true),
        ["dia"] = new("dia", "Dia", true),
        ["arc"] = new("arc", "Arc", true),
    };

    /// <summary>The app for an AUMID.</summary>
    /// <param name="displayName">The name Windows shows for the app, if known; used for apps SnapDo doesn't recognise.</param>
    public static NotificationApp FromAppId(string appId, string? displayName = null)
    {
        foreach (var word in Words(appId))
        {
            if (Known.TryGetValue(word, out var app))
            {
                return app;
            }
        }
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            foreach (var word in Words(displayName))
            {
                if (Known.TryGetValue(word, out var app))
                {
                    return app;
                }
            }
        }

        // Unknown: Windows' name, else a readable part of the id ("Anysphere.Cursor" → Cursor, "C:\Tools\foo.exe" → foo).
        var name = displayName?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            name = appId.Contains('!') ? appId[(appId.LastIndexOf('!') + 1)..] : appId;
            name = name.Replace('/', '\\').Split('\\').Last();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^4];
            }
            name = name.Split('_')[0];
            name = name.Split('.').Last();
            if (name.Length == 0)
            {
                name = appId;
            }
        }
        var key = NotKeyChar().Replace(name.ToLowerInvariant(), string.Empty);
        return new NotificationApp(key.Length > 0 ? key[..Math.Min(key.Length, 40)] : "app", name, false);
    }

    /// <summary>SnapDo's own notifications ("Saved to SnapDo ✓") must never come back as Inbox items.</summary>
    public static bool IsSnapDo(string appId) => appId.Contains("snapdo", StringComparison.OrdinalIgnoreCase);

    /// <summary>Apps collected without asking once the Inbox is on. Others are listed in Settings, off.</summary>
    public bool CollectedByDefault => Key is "slack" or "teams" or "outlook" or "clickup";

    private static IEnumerable<string> Words(string s) =>
        NotKeyChar().Split(s.ToLowerInvariant()).Where(w => w.Length > 0);

    [GeneratedRegex("[^a-z0-9]")]
    private static partial Regex NotKeyChar();
}
