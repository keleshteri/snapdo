namespace SnapDo.Tests;

/// <summary>Guards against symbols such as ✓ or → that were read as Windows-1252 and saved again as UTF-8.</summary>
public sealed class SourceFilesTests
{
    private static readonly string[] Extensions = [".cs", ".xaml", ".md", ".js", ".json", ".ps1", ".yml", ".csproj", ".props"];

    [Fact]
    public void NoSourceFileContainsMojibake()
    {
        var root = FindRepoRoot();
        var bad = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file);
            if (!Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)
                || relative.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj" or ".git" or "artifacts"))
            {
                continue;
            }
            var bytes = File.ReadAllBytes(file);
            // UTF-8 "â" (C3 A2) followed by a byte that starts another Latin-1/Windows-1252 look-alike:
            // what a UTF-8 symbol becomes when it is read as Windows-1252 and saved again.
            for (var i = 0; i + 2 < bytes.Length; i++)
            {
                if (bytes[i] == 0xC3 && bytes[i + 1] == 0xA2 && bytes[i + 2] is 0xC2 or 0xC5 or 0xC6 or 0xCB or 0xE2)
                {
                    bad.Add(relative);
                    break;
                }
            }
        }
        Assert.Empty(bad);
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SnapDo.slnx")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
