using System.Text.Json;
using System.Text.RegularExpressions;

namespace SnapDo.Core.Browser;

/// <summary>
/// Where the browser extension is listed: apps/extension/store.json, built into SnapDo.Core.
/// An ID is null until the listing exists (the first upload to each store is done by hand).
/// </summary>
public sealed partial record ExtensionStore(
    string? ChromePublisherId,
    string? ChromeExtensionId,
    string? EdgeProductId,
    string? EdgeExtensionId)
{
    public const string ResourceName = "extension-store.json";

    /// <summary>The listings this build of SnapDo knows about.</summary>
    public static ExtensionStore Current { get; } = Load();

    public Uri? ChromeWebStoreUrl =>
        ChromeExtensionId is null ? null : new Uri($"https://chromewebstore.google.com/detail/{ChromeExtensionId}");

    public Uri? EdgeAddonsUrl =>
        EdgeExtensionId is null ? null : new Uri($"https://microsoftedge.microsoft.com/addons/detail/{EdgeExtensionId}");

    /// <summary>Reads store.json, checking every ID it has.</summary>
    public static ExtensionStore Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        var store = new ExtensionStore(
            Read(root, "chrome", "publisherId"),
            Read(root, "chrome", "extensionId"),
            Read(root, "edge", "productId"),
            Read(root, "edge", "extensionId"));

        Check(store.ChromeExtensionId, ExtensionIdPattern(), "chrome.extensionId", "32 letters a-p");
        Check(store.EdgeExtensionId, ExtensionIdPattern(), "edge.extensionId", "32 letters a-p");
        Check(store.ChromePublisherId, GuidPattern(), "chrome.publisherId", "a GUID");
        Check(store.EdgeProductId, GuidPattern(), "edge.productId", "a GUID");
        return store;
    }

    private static ExtensionStore Load()
    {
        using var stream = typeof(ExtensionStore).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"{ResourceName} is not built into SnapDo.Core.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    private static string? Read(JsonElement root, string section, string name) =>
        root.TryGetProperty(section, out var s) && s.ValueKind == JsonValueKind.Object
        && s.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;

    private static void Check(string? value, Regex pattern, string name, string expected)
    {
        if (value is not null && !pattern.IsMatch(value))
        {
            throw new FormatException($"store.json: {name} should be {expected}, not '{value}'.");
        }
    }

    [GeneratedRegex("^[a-p]{32}$")]
    private static partial Regex ExtensionIdPattern();

    [GeneratedRegex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex GuidPattern();
}
