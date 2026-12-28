using System.Web;

namespace SnapDo.Core.Inbox;

/// <summary>
/// What a Slack notification points at, read from its launch link
/// (slack://channel?team=T…&amp;id=C…&amp;message=1712345678.123456&amp;thread_ts=…) and header id ("T…|msg|C…").
/// </summary>
public sealed record SlackLink(string Team, string Channel, string? Message, string? Thread)
{
    /// <summary>One task per Slack thread (or per message outside a thread).</summary>
    public string ThreadKey => $"slack:{Team}:{Channel}:{Thread ?? Message ?? "channel"}";

    /// <summary>Opens the message (or thread) in the Slack app.</summary>
    public string Uri =>
        $"slack://channel?team={Escape(Team)}&id={Escape(Channel)}"
        + (Message is null ? string.Empty : $"&message={Escape(Message)}")
        + (Thread is null ? string.Empty : $"&thread_ts={Escape(Thread)}");

    public static SlackLink? Parse(string? launch, string? headerId)
    {
        string? team = null, channel = null, message = null, thread = null;
        if (System.Uri.TryCreate(launch, UriKind.Absolute, out var uri) && uri.Scheme == "slack")
        {
            var q = HttpUtility.ParseQueryString(uri.Query);
            team = q["team"];
            channel = q["id"];
            message = q["message"];
            thread = q["thread_ts"];
        }
        if ((team is null || channel is null) && headerId?.Split('|') is [var t, _, var c, ..])
        {
            team ??= t;
            channel ??= c;
        }
        return IsId(team) && IsId(channel)
            ? new SlackLink(team!, channel!, IsTimestamp(message) ? message : null, IsTimestamp(thread) ? thread : null)
            : null;
    }

    private static bool IsId(string? s) => s is { Length: > 1 and < 40 } && s.All(char.IsAsciiLetterOrDigit);

    private static bool IsTimestamp(string? s) => s is { Length: > 0 and < 40 } && s.All(c => char.IsAsciiDigit(c) || c == '.');

    private static string Escape(string s) => System.Uri.EscapeDataString(s);
}
