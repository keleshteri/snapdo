using System.IO;
using System.Reflection;
using Microsoft.Win32;
using SnapDo.Core;
using SnapDo.Core.Browser;

namespace SnapDo.App.Browser;

/// <summary>Connects Chrome and Edge to SnapDo: native host registration, plus the extension's files to load.</summary>
internal static class BrowserSetup
{
    private const string ResourcePrefix = "extension/";

    /// <summary>Where the extension is unpacked, for "Load unpacked" in the browser.</summary>
    public static string ExtensionDirectory => Path.Combine(AppPaths.DataDirectory, "browser", "extension");

    /// <summary>True if Chrome or Edge has the SnapDo host registered.</summary>
    public static bool IsConnected => NativeHostRegistration.RegistryKeys.Any(k => ReadDefault(k) is not null);

    /// <summary>Writes the host manifest, registers it for Chrome and Edge, and unpacks the extension.</summary>
    public static void Connect()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("SnapDo's location is unknown.");
        var manifest = NativeHostRegistration.ManifestPath;
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        File.WriteAllText(manifest, NativeHostRegistration.ManifestJson(exe));
        foreach (var key in NativeHostRegistration.RegistryKeys)
        {
            using var k = Registry.CurrentUser.CreateSubKey(key);
            k.SetValue(string.Empty, manifest, RegistryValueKind.String);
        }
        UnpackExtension();
    }

    public static void Disconnect()
    {
        foreach (var key in NativeHostRegistration.RegistryKeys)
        {
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }
        try
        {
            File.Delete(NativeHostRegistration.ManifestPath);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// After an update or a move, points the host at this SnapDo.exe and refreshes the extension files.
    /// Does nothing unless the browsers were connected before.
    /// </summary>
    public static void Repair()
    {
        if (!IsConnected || Environment.ProcessPath is not { } exe)
        {
            return;
        }
        var manifest = NativeHostRegistration.ManifestPath;
        var expected = NativeHostRegistration.ManifestJson(exe);
        if (!File.Exists(manifest) || File.ReadAllText(manifest) != expected
            || NativeHostRegistration.RegistryKeys.Any(k => ReadDefault(k) != manifest))
        {
            Connect();
            Log.Info("Browser extension connection now points at this copy of SnapDo");
        }
        else
        {
            UnpackExtension();
        }
    }

    private static void UnpackExtension()
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in assembly.GetManifestResourceNames())
        {
            var normalized = name.Replace('\\', '/');
            if (!normalized.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            {
                continue;
            }
            var relative = normalized[ResourcePrefix.Length..];
            var target = Path.GetFullPath(Path.Combine(ExtensionDirectory, relative));
            if (!target.StartsWith(Path.GetFullPath(ExtensionDirectory), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var source = assembly.GetManifestResourceStream(name)!;
            using var file = File.Create(target);
            source.CopyTo(file);
        }
    }

    private static string? ReadDefault(string key)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key);
        return k?.GetValue(string.Empty) as string;
    }
}
