using System.Text.Json;

namespace SnapDo.Core.Browser;

/// <summary>
/// Tells Chrome and Edge that SnapDo.exe is the native messaging host for the SnapDo extension:
/// a manifest file in the data folder, pointed to from HKCU\Software\{browser}\NativeMessagingHosts.
/// </summary>
public static class NativeHostRegistration
{
    public const string HostName = "com.snapdo.capture";

    /// <summary>The ID of the extension loaded from SnapDo's own folder ("Load unpacked"), fixed by the public key in apps/extension/src/manifest.json.</summary>
    public const string ExtensionId = "mmofhgnmnlaahlcoboebpmpnipadkalj";

    /// <summary>
    /// Every copy of the SnapDo extension allowed to talk to SnapDo.exe: the unpacked one, plus the
    /// Chrome Web Store and Edge Add-ons listings in apps/extension/store.json. The stores sign
    /// extensions with their own keys, so each listing has its own ID.
    /// </summary>
    public static IReadOnlyList<string> ExtensionIds { get; } =
        new[] { ExtensionId, ExtensionStore.Current.ChromeExtensionId, ExtensionStore.Current.EdgeExtensionId }
            .OfType<string>().Distinct().ToArray();

    /// <summary>Registry keys (under HKCU) Chromium browsers read native hosts from. Brave, Vivaldi and Opera use Chrome's.</summary>
    public static readonly IReadOnlyList<string> RegistryKeys =
    [
        $@"Software\Google\Chrome\NativeMessagingHosts\{HostName}",
        $@"Software\Microsoft\Edge\NativeMessagingHosts\{HostName}",
    ];

    public static string ManifestPath => Path.Combine(AppPaths.DataDirectory, "browser", $"{HostName}.json");

    public static string ManifestJson(string exePath) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["name"] = HostName,
            ["description"] = "SnapDo: save selected text as a task",
            ["path"] = exePath,
            ["type"] = "stdio",
            ["allowed_origins"] = ExtensionIds.Select(id => $"chrome-extension://{id}/").ToArray(),
        }, new JsonSerializerOptions { WriteIndented = true });

    /// <summary>True if the arguments are how a browser starts a native host: the caller's origin comes first.</summary>
    public static bool IsHostLaunch(IReadOnlyList<string> args) =>
        args.Count > 0 && args[0].StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase);

    /// <summary>True if the browser that started the host is a copy of the SnapDo extension.</summary>
    public static bool IsAllowedCaller(IReadOnlyList<string> args) =>
        IsHostLaunch(args) && ExtensionIds.Any(id =>
            string.Equals(args[0].TrimEnd('/'), $"chrome-extension://{id}", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The extension's manifest.json as the stores want it: without "key" (a store signs the extension with its own).
    /// Everything else stays byte for byte.
    /// </summary>
    public static string StoreManifest(string manifestJson)
    {
        var newline = manifestJson.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = manifestJson.Replace("\r\n", "\n").Split('\n');
        var kept = lines.Where(l => !l.TrimStart().StartsWith("\"key\":", StringComparison.Ordinal)).ToArray();
        if (kept.Length != lines.Length - 1)
        {
            throw new FormatException("manifest.json should have its \"key\" on one line of its own.");
        }
        var result = string.Join(newline, kept);
        using var doc = JsonDocument.Parse(result);
        if (doc.RootElement.TryGetProperty("key", out _))
        {
            throw new FormatException("manifest.json still has a \"key\".");
        }
        return result;
    }
}
