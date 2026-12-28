using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapDo.Core.Browser;

/// <summary>What the browser extension sends: the selected text and the page it came from.</summary>
public sealed record BrowserCapture
{
    /// <summary>"save" saves straight away; "edit" opens the quick-add popup first.</summary>
    [JsonPropertyName("action")] public string? Action { get; init; }
    [JsonPropertyName("text")] public string? Text { get; init; }
    [JsonPropertyName("url")] public string? Url { get; init; }
    [JsonPropertyName("title")] public string? Title { get; init; }

    /// <summary>chrome, msedge, brave, vivaldi or opera (the browser's process name).</summary>
    [JsonPropertyName("browser")] public string? Browser { get; init; }
    [JsonPropertyName("incognito")] public bool Incognito { get; init; }

    public bool OpenEditor => string.Equals(Action, "edit", StringComparison.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> BrowserNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "Google Chrome",
        ["msedge"] = "Microsoft Edge",
        ["brave"] = "Brave",
        ["vivaldi"] = "Vivaldi",
        ["opera"] = "Opera",
    };

    /// <summary>Parses a message; null if it isn't a capture.</summary>
    public static BrowserCapture? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, BrowserJson.Default.BrowserCapture);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, BrowserJson.Default.BrowserCapture);

    /// <summary>
    /// The task source: the browser, plus the page title and URL. Private windows keep only the browser name,
    /// as with the hotkey. Only http(s) URLs are kept.
    /// </summary>
    public TaskSource Source()
    {
        var process = Browser is { } b && BrowserNames.ContainsKey(b) ? b.ToLowerInvariant() : "chrome";
        var appName = BrowserNames[process];
        if (Incognito)
        {
            return new TaskSource(appName, process, null, null, null);
        }
        var url = Uri.TryCreate(Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.AbsoluteUri
            : null;
        var title = string.IsNullOrWhiteSpace(Title) ? null : Title.Trim();
        if (title is { Length: > 500 })
        {
            title = title[..500];
        }
        return new TaskSource(appName, process, null, title, url);
    }
}

/// <summary>SnapDo's answer to the extension.</summary>
public sealed record BrowserReply(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("message")] string Message)
{
    public string ToJson() => JsonSerializer.Serialize(this, BrowserJson.Default.BrowserReply);

    public static BrowserReply? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, BrowserJson.Default.BrowserReply);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

[JsonSerializable(typeof(BrowserCapture))]
[JsonSerializable(typeof(BrowserReply))]
internal sealed partial class BrowserJson : JsonSerializerContext;
