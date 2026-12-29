#:project ../src/SnapDo.Core/SnapDo.Core.csproj

// Signs a release's checksum files so SnapDo's updater trusts them (see UpdateSignature in SnapDo.Core).
//   dotnet run build/sign-release.cs -- <artifacts folder> <version>
// The private key (PKCS#8 PEM) comes from the SNAPDO_UPDATE_KEY environment variable: the GitHub secret
// UPDATE_SIGNING_KEY in the release workflow. Writes <file>.sha256.sig next to every SnapDo-<version>-*.sha256.

using System.Security.Cryptography;
using SnapDo.Core.Updates;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: dotnet run build/sign-release.cs -- <artifacts folder> <version>");
    return 2;
}
var (folder, version) = (args[0], args[1]);
var pem = Environment.GetEnvironmentVariable("SNAPDO_UPDATE_KEY");
if (string.IsNullOrWhiteSpace(pem))
{
    Console.Error.WriteLine("SNAPDO_UPDATE_KEY is not set.");
    return 1;
}

using var key = ECDsa.Create();
key.ImportFromPem(pem);
// A different key would produce releases no installed SnapDo accepts.
if (UpdateSignature.PublicKeyOf(key) != UpdateSignature.ReleasePublicKey)
{
    Console.Error.WriteLine("SNAPDO_UPDATE_KEY is not the release key built into SnapDo (UpdateSignature.ReleasePublicKey).");
    return 1;
}

var files = Directory.GetFiles(folder, $"SnapDo-{version}-*.sha256");
if (files.Length == 0)
{
    Console.Error.WriteLine($"No SnapDo-{version}-*.sha256 files in {folder}.");
    return 1;
}
foreach (var file in files)
{
    var data = File.ReadAllBytes(file);
    var signature = UpdateSignature.Sign(data, key);
    if (!UpdateSignature.Verify(data, signature))
    {
        Console.Error.WriteLine($"The signature for {Path.GetFileName(file)} doesn't verify.");
        return 1;
    }
    File.WriteAllText(file + ".sig", signature);
    Console.WriteLine($"Signed {Path.GetFileName(file)}");
}
return 0;
