#:project ../libs/core/SnapDo.Core.csproj

// Packs the browser extension for the Chrome Web Store and Microsoft Edge Add-ons.
//   dotnet run build/pack-extension.cs -- <extension folder> <output zip>
// The stores sign extensions themselves, so the "key" that fixes the unpacked extension's ID is left out.
// The extension has its own version (manifest.json), bumped whenever its files change (build/extension-version.ps1 checks).

using System.IO.Compression;
using System.Text.Json;
using SnapDo.Core.Browser;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: dotnet run build/pack-extension.cs -- <extension folder> <output zip>");
    return 2;
}
var (folder, output) = (Path.GetFullPath(args[0]), Path.GetFullPath(args[1]));

var manifest = NativeHostRegistration.StoreManifest(File.ReadAllText(Path.Combine(folder, "manifest.json")));
string version;
using (var doc = JsonDocument.Parse(manifest))
{
    version = doc.RootElement.GetProperty("version").GetString() ?? "";
}

if (File.Exists(output))
{
    File.Delete(output);
}
using (var zip = ZipFile.Open(output, ZipArchiveMode.Create))
{
    foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
        // Forward slashes: the stores reject zips with backslash paths.
        var name = Path.GetRelativePath(folder, file).Replace('\\', '/');
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var target = entry.Open();
        if (name == "manifest.json")
        {
            using var writer = new StreamWriter(target, new System.Text.UTF8Encoding(false));
            writer.Write(manifest);
        }
        else
        {
            using var source = File.OpenRead(file);
            source.CopyTo(target);
        }
        Console.WriteLine($"  {name}");
    }
}
Console.WriteLine($"Packed extension {version} into {Path.GetFileName(output)} for the Chrome Web Store and Edge Add-ons.");
return 0;
