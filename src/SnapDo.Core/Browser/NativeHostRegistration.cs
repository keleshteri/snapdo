using System.Text.Json;

namespace SnapDo.Core.Browser;

/// <summary>
/// Tells Chrome and Edge that SnapDo.exe is the native messaging host for the SnapDo extension:
/// a manifest file in the data folder, pointed to from HKCU\Software\{browser}\NativeMessagingHosts.
/// </summary>
public static class NativeHostRegistration
{
    public const string HostName = "com.snapdo.capture";

    /// <summary>The extension's fixed ID (from the public key in extension/manifest.json).</summary>
    public const string ExtensionId = "mmofhgnmnlaahlcoboebpmpnipadkalj";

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
            ["allowed_origins"] = new[] { $"chrome-extension://{ExtensionId}/" },
        }, new JsonSerializerOptions { WriteIndented = true });

    /// <summary>True if the arguments are how a browser starts a native host: the caller's origin comes first.</summary>
    public static bool IsHostLaunch(IReadOnlyList<string> args) =>
        args.Count > 0 && args[0].StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase);

    /// <summary>True if the browser that started the host is the SnapDo extension.</summary>
    public static bool IsAllowedCaller(IReadOnlyList<string> args) =>
        IsHostLaunch(args) && string.Equals(args[0].TrimEnd('/'), $"chrome-extension://{ExtensionId}", StringComparison.OrdinalIgnoreCase);
}
