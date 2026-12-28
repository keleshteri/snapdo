using System.Security.Cryptography;
using System.Text;
using SnapDo.Core.ClickUp;

namespace SnapDo.App.Inbox;

/// <summary>Windows DPAPI for the current user: only this Windows account on this PC can decrypt.</summary>
internal sealed class DpapiProtector : ISecretProtector
{
    // Extra entropy so other apps using DPAPI for this user can't simply decrypt SnapDo's values by guessing the purpose.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SnapDo.ClickUp.Token.v1");

    public string Protect(string secret) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser));

    public string Unprotect(string protectedSecret) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedSecret), Entropy, DataProtectionScope.CurrentUser));
}
