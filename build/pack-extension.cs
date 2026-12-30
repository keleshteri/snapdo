#:project ../src/SnapDo.Core/SnapDo.Core.csproj

// Packs the browser extension for the Chrome Web Store and Microsoft Edge Add-ons.
//   dotnet run build/pack-extension.cs -- <extension folder> <output zip> <version>
// The stores sign extensions themselves, so the "key" that fixes the unpacked extension's ID is left out.
// The extension's version (manifest.json) must match SnapDo's, without any pre-release suffix.

using System.IO.Compression;
using System.Text.Json;
using SnapDo.Core.Browser;

if (args.Length != 3)
{
    Console.Error.WriteLine("Usage: dotnet run build/pack-extension.cs -- <extension folder> <output zip> <version>");
    return 2;
}
var (folder, output, version) = (Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), args[2].Split('-', '+')[0]);

var manifest = NativeHostRegistration.StoreManifest(File.ReadAllText(Path.Combine(folder, "manifest.json")));
using (var doc = JsonDocument.Parse(manifest))
{
    var manifestVersion = doc.RootElement.GetProperty("version").GetString();
    if (manifestVersion != version)
    {
        Console.Error.WriteLine($"extension/manifest.json says version {manifestVersion}, but this build is {version}.");
        return 1;
    }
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
Console.WriteLine($"Packed {Path.GetFileName(output)} for the Chrome Web Store and Edge Add-ons.");
return 0;
