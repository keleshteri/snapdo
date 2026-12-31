using System.Xml;
using System.Xml.Linq;

namespace SnapDo.Core.Inbox;

/// <summary>The parts of a Windows toast notification SnapDo uses.</summary>
/// <param name="Lines">The visible text lines, in order (title first).</param>
/// <param name="Attribution">The small "via" line some apps add (placement="attribution"), often the website.</param>
/// <param name="Launch">What clicking the toast opens, e.g. slack://channel?team=…&amp;id=…&amp;message=….</param>
/// <param name="HeaderId">The toast header's id, e.g. Slack's "T039A67G6SE|msg|C0BQEJDL7DZ".</param>
/// <param name="HeaderTitle">The toast header's title, e.g. a Slack workspace or channel.</param>
public sealed record ToastContent(
    IReadOnlyList<string> Lines,
    string? Attribution,
    string? Launch,
    string? HeaderId,
    string? HeaderTitle)
{
    public string Title => Lines.Count > 0 ? Lines[0] : string.Empty;

    public string Body => string.Join(Environment.NewLine, Lines.Skip(1));

    /// <summary>Parses toast XML; null if it isn't a toast with any text.</summary>
    public static ToastContent? Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return null;
        }
        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml, LoadOptions.None);
        }
        catch (XmlException)
        {
            return null;
        }
        var toast = doc.Root;
        if (toast is null || toast.Name.LocalName != "toast")
        {
            return null;
        }

        // Only the first binding counts (toasts can carry several for different templates).
        var binding = toast.Element("visual")?.Elements("binding").FirstOrDefault();
        var texts = binding?.Elements("text").ToList() ?? [];
        var lines = texts
            .Where(t => (string?)t.Attribute("placement") is null)
            .Select(t => t.Value.Trim())
            .Where(t => t.Length > 0)
            .ToList();
        var attribution = texts.FirstOrDefault(t => (string?)t.Attribute("placement") == "attribution")?.Value.Trim();
        if (lines.Count == 0)
        {
            return null;
        }
        var header = toast.Element("header");
        return new ToastContent(lines, NullIfEmpty(attribution), NullIfEmpty((string?)toast.Attribute("launch")),
            NullIfEmpty((string?)header?.Attribute("id")), NullIfEmpty((string?)header?.Attribute("title")));
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
