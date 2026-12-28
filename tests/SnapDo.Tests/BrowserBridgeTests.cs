using System.Text;
using System.Text.Json;
using SnapDo.Core.Browser;

namespace SnapDo.Tests;

public sealed class BrowserBridgeTests
{
    [Fact]
    public void NativeMessaging_RoundTrips_WithLittleEndianLength()
    {
        using var stream = new MemoryStream();
        NativeMessaging.Write(stream, "{\"text\":\"héllo\"}");
        NativeMessaging.Write(stream, "{}");

        var bytes = stream.ToArray();
        Assert.Equal(Encoding.UTF8.GetByteCount("{\"text\":\"héllo\"}"), BitConverter.ToInt32(bytes, 0));

        stream.Position = 0;
        Assert.Equal("{\"text\":\"héllo\"}", NativeMessaging.Read(stream));
        Assert.Equal("{}", NativeMessaging.Read(stream));
        Assert.Null(NativeMessaging.Read(stream));
    }

    [Fact]
    public void NativeMessaging_RejectsHugeOrTruncatedMessages()
    {
        using var huge = new MemoryStream(BitConverter.GetBytes(NativeMessaging.MaxIncomingBytes + 1));
        Assert.Throws<InvalidDataException>(() => NativeMessaging.Read(huge));

        using var truncated = new MemoryStream([10, 0, 0, 0, (byte)'{']);
        Assert.Throws<InvalidDataException>(() => NativeMessaging.Read(truncated));

        using var shortHeader = new MemoryStream([1, 0]);
        Assert.Throws<InvalidDataException>(() => NativeMessaging.Read(shortHeader));
    }

    [Fact]
    public void Capture_Parses_AndBecomesABrowserSource()
    {
        var capture = BrowserCapture.Parse("""
            {"action":"save","text":"Fix the login bug","url":"https://app.clickup.com/t/abc","title":"Fix login | ClickUp","browser":"msedge","incognito":false}
            """)!;

        Assert.False(capture.OpenEditor);
        var source = capture.Source();
        Assert.Equal("Microsoft Edge", source.AppName);
        Assert.Equal("msedge", source.ProcessName);
        Assert.Equal("https://app.clickup.com/t/abc", source.Url);
        Assert.Equal("Fix login | ClickUp", source.WindowTitle);
        Assert.StartsWith("ClickUp", source.Label);
    }

    [Fact]
    public void Capture_Private_KeepsOnlyTheBrowser_AndOddUrlsAreDropped()
    {
        var incognito = new BrowserCapture { Text = "x", Url = "https://secret.example", Title = "Secret", Browser = "chrome", Incognito = true };
        Assert.Equal(new SnapDo.Core.TaskSource("Google Chrome", "chrome", null, null, null), incognito.Source());

        var file = new BrowserCapture { Text = "x", Url = "file:///C:/Users/me/notes.html", Browser = "unknown-browser" };
        Assert.Null(file.Source().Url);
        Assert.Equal("chrome", file.Source().ProcessName);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"incognito\":\"yes\"}")]
    public void Capture_RejectsGarbage(string json) => Assert.Null(BrowserCapture.Parse(json));

    [Fact]
    public void Capture_EditAction_OpensEditor()
    {
        Assert.True(BrowserCapture.Parse("{\"action\":\"EDIT\",\"text\":\"\"}")!.OpenEditor);
        var roundTrip = BrowserCapture.Parse(new BrowserCapture { Action = "edit", Text = "t" }.ToJson());
        Assert.Equal("t", roundTrip!.Text);
    }

    [Fact]
    public void Reply_RoundTrips()
    {
        var json = new BrowserReply(true, "Saved").ToJson();
        Assert.Equal("{\"ok\":true,\"message\":\"Saved\"}", json);
        Assert.Equal(new BrowserReply(true, "Saved"), BrowserReply.Parse(json));
    }

    [Fact]
    public void HostManifest_PointsAtTheExe_AndAllowsOnlyTheExtension()
    {
        using var doc = JsonDocument.Parse(NativeHostRegistration.ManifestJson(@"C:\Tools\SnapDo.exe"));
        var root = doc.RootElement;

        Assert.Equal(NativeHostRegistration.HostName, root.GetProperty("name").GetString());
        Assert.Equal(@"C:\Tools\SnapDo.exe", root.GetProperty("path").GetString());
        Assert.Equal("stdio", root.GetProperty("type").GetString());
        var origin = Assert.Single(root.GetProperty("allowed_origins").EnumerateArray());
        Assert.Equal($"chrome-extension://{NativeHostRegistration.ExtensionId}/", origin.GetString());
    }

    [Fact]
    public void HostLaunch_IsRecognised_AndOnlyTheSnapDoExtensionIsAllowed()
    {
        var ours = new[] { $"chrome-extension://{NativeHostRegistration.ExtensionId}/", "--parent-window=0" };
        var other = new[] { "chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/" };

        Assert.True(NativeHostRegistration.IsHostLaunch(ours));
        Assert.True(NativeHostRegistration.IsAllowedCaller(ours));
        Assert.True(NativeHostRegistration.IsHostLaunch(other));
        Assert.False(NativeHostRegistration.IsAllowedCaller(other));
        Assert.False(NativeHostRegistration.IsHostLaunch(["--startup"]));
        Assert.False(NativeHostRegistration.IsHostLaunch([]));
    }

    [Fact]
    public void ExtensionId_MatchesThePublicKeyInTheExtensionManifest()
    {
        // Chrome derives an unpacked extension's ID from manifest.json's "key": SHA-256, first 16 bytes, hex mapped to a–p.
        var manifest = Path.Combine(FindRepoRoot(), "extension", "manifest.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
        var key = Convert.FromBase64String(doc.RootElement.GetProperty("key").GetString()!);
        var hash = System.Security.Cryptography.SHA256.HashData(key);
        var id = string.Concat(Convert.ToHexString(hash[..16]).ToLowerInvariant().Select(c => (char)('a' + Convert.ToInt32(c.ToString(), 16))));

        Assert.Equal(NativeHostRegistration.ExtensionId, id);
    }

    [Fact]
    public void ExtensionVersion_MatchesTheAppVersion()
    {
        var root = FindRepoRoot();
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "extension", "manifest.json")));
        var props = System.Xml.Linq.XDocument.Load(Path.Combine(root, "Directory.Build.props"));
        var appVersion = props.Descendants("VersionPrefix").First().Value;

        Assert.Equal(appVersion, doc.RootElement.GetProperty("version").GetString());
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
