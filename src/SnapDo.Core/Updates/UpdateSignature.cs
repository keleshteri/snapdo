using System.Security.Cryptography;

namespace SnapDo.Core.Updates;

/// <summary>
/// Release signing. Every release's checksum files are signed with SnapDo's release key, and SnapDo only installs an
/// update whose checksum carries a valid signature. A checksum next to the download proves the file arrived intact;
/// the signature proves it came from SnapDo's release build, so a release file swapped by anyone without the key
/// is refused.
/// </summary>
public static class UpdateSignature
{
    /// <summary>
    /// The public half of the release key: ECDSA P-256, SubjectPublicKeyInfo, base64. The private half exists only
    /// as the GitHub secret UPDATE_SIGNING_KEY and in the maintainer's offline backup.
    /// </summary>
    public const string ReleasePublicKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEQeA5LlNsnn5vSNPiYLPA/PFGrptTNHSCrgOo2ZbKwTH1Pla6cYv/WmXtGUcAdjuCzP89vIy7W03Zxa5cQfiBvA==";

    /// <summary>Signs <paramref name="data"/>; returns the signature as base64 (what a .sig file holds).</summary>
    public static string Sign(byte[] data, ECDsa key) => Convert.ToBase64String(key.SignData(data, HashAlgorithmName.SHA256));

    /// <summary>True if <paramref name="signature"/> (base64) is a valid signature of <paramref name="data"/>.</summary>
    public static bool Verify(byte[] data, string signature, string publicKey = ReleasePublicKey)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return key.VerifyData(data, Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>The public key (SubjectPublicKeyInfo, base64) of a private key, to check it is the release key.</summary>
    public static string PublicKeyOf(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
}
