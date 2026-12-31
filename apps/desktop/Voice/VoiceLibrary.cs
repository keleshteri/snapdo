using System.IO;
using System.Security.Cryptography;
using SnapDo.Core;
using SnapDo.Core.Voice;

namespace SnapDo.App.Voice;

/// <summary>
/// tinyasr.dll travels inside SnapDo.exe (so the release signature covers it) and is unpacked on first use to
/// %LocalAppData%\SnapDo\voice, under a name with its hash; it is checked against the embedded copy each start.
/// </summary>
internal static class VoiceLibrary
{
    private const string ResourceName = "native/tinyasr.dll";

    /// <summary>Unpacks and selects the library. Returns null on success, or why voice input can't work.</summary>
    public static string? Prepare()
    {
        try
        {
            using var resource = typeof(VoiceLibrary).Assembly.GetManifestResourceStream(ResourceName);
            if (resource is null)
            {
                return "This copy of SnapDo was built without voice input.";
            }
            var bytes = new byte[resource.Length];
            resource.ReadExactly(bytes);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var path = Path.Combine(AppPaths.VoiceDirectory, $"tinyasr-{hash[..16]}.dll");
            if (!File.Exists(path) || Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) != hash)
            {
                Directory.CreateDirectory(AppPaths.VoiceDirectory);
                var temp = path + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path, overwrite: true);
                RemoveOldCopies(path);
            }
            TinyAsrLibrary.UsePath(path);
            var version = TinyAsrLibrary.Version();
            return version == 10 ? null : $"The speech library has an unexpected version ({version}).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or BadImageFormatException)
        {
            Log.Error("Couldn't prepare the speech library", ex);
            return $"Couldn't load the speech library: {ex.Message}";
        }
    }

    private static void RemoveOldCopies(string current)
    {
        foreach (var old in Directory.GetFiles(AppPaths.VoiceDirectory, "tinyasr-*.dll"))
        {
            if (!string.Equals(old, current, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.Delete(old);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // In use by another SnapDo still running (an update); next time.
                }
            }
        }
    }
}
