using System.Security.Cryptography;
using System.Text;

namespace SnapDo.Core.Sync;

/// <summary>
/// Keeps an API token encrypted on disk with Windows DPAPI (CurrentUser): only this
/// Windows account on this PC can decrypt it.
/// </summary>
public sealed class TokenStore(string filePath)
{
    private static readonly byte[] Entropy = "SnapDo.TokenStore.v1"u8.ToArray();

    public static TokenStore ForTodoist() => new(Path.Combine(AppPaths.DataDirectory, "todoist.token"));

    public bool HasToken => File.Exists(filePath);

    public void Save(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The Todoist token is encrypted with Windows DPAPI.");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(token.Trim()), Entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(filePath, encrypted);
    }

    /// <returns>The token, or null if none is saved or it can't be decrypted (e.g. copied from another PC).</returns>
    public string? Load()
    {
        if (!File.Exists(filePath))
        {
            return null;
        }
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The Todoist token is encrypted with Windows DPAPI.");
        }
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(filePath), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (CryptographicException ex)
        {
            Log.Error("Saved token could not be decrypted", ex);
            return null;
        }
    }

    public void Delete()
    {
        if (File.Exists(filePath))
        {
            File.Delete(filePath);
        }
    }
}
