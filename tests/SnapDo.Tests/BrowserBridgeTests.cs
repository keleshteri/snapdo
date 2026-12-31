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
        var origins = root.GetProperty("allowed_origins").EnumerateArray().Select(o => o.GetString()).ToArray();
        Assert.Equal(NativeHostRegistration.ExtensionIds.Select(id => $"chrome-extension://{id}/"), origins);
        Assert.Contains($"chrome-extension://{NativeHostRegistration.ExtensionId}/", origins);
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
        var manifest = Path.Combine(FindRepoRoot(), "apps", "extension", "src", "manifest.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
        var key = Convert.FromBase64String(doc.RootElement.GetProperty("key").GetString()!);
        var hash = System.Security.Cryptography.SHA256.HashData(key);
        var id = string.Concat(Convert.ToHexString(hash[..16]).ToLowerInvariant().Select(c => (char)('a' + Convert.ToInt32(c.ToString(), 16))));

        Assert.Equal(NativeHostRegistration.ExtensionId, id);
    }

    [Fact]
    public void ExtensionVersion_IsOneChromeAccepts()
    {
        // The extension has its own version (build/extension-version.ps1 checks it's bumped when it changes):
        // one to four dot-separated numbers, as Chrome requires.
        var root = FindRepoRoot();
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "apps", "extension", "src", "manifest.json")));

        Assert.Matches(@"^\d+(\.\d+){0,3}$", doc.RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public void StoreFile_InTheRepo_IsBuiltIn_AndValid()
    {
        var fromRepo = ExtensionStore.Parse(File.ReadAllText(Path.Combine(FindRepoRoot(), "apps", "extension", "store.json")));

        Assert.Equal(fromRepo, ExtensionStore.Current);
        Assert.NotNull(fromRepo.ChromePublisherId);
    }

    [Fact]
    public void StoreFile_ListingIds_BecomeAllowedCallersAndStoreLinks()
    {
        var store = ExtensionStore.Parse("""
            {
              "chrome": { "publisherId": "e68a0a97-e3de-4372-a80b-adafe85f73fd", "extensionId": "abcdefghijklmnopabcdefghijklmnop" },
              "edge": { "productId": "11111111-2222-3333-4444-555555555555", "extensionId": "ponmlkjihgfedcbaponmlkjihgfedcba" }
            }
            """);

        Assert.Equal("abcdefghijklmnopabcdefghijklmnop", store.ChromeExtensionId);
        Assert.Equal("https://chromewebstore.google.com/detail/abcdefghijklmnopabcdefghijklmnop", store.ChromeWebStoreUrl!.AbsoluteUri);
        Assert.Equal("https://microsoftedge.microsoft.com/addons/detail/ponmlkjihgfedcbaponmlkjihgfedcba", store.EdgeAddonsUrl!.AbsoluteUri);
        Assert.Equal("11111111-2222-3333-4444-555555555555", store.EdgeProductId);
    }

    [Fact]
    public void StoreFile_EmptyListings_HaveNoLinks()
    {
        var store = ExtensionStore.Parse("""{ "chrome": { "publisherId": null, "extensionId": "" }, "edge": {} }""");

        Assert.Equal(new ExtensionStore(null, null, null, null), store);
        Assert.Null(store.ChromeWebStoreUrl);
        Assert.Null(store.EdgeAddonsUrl);
    }

    [Theory]
    [InlineData("""{ "chrome": { "extensionId": "not-an-id" } }""")]
    [InlineData("""{ "chrome": { "extensionId": "ABCDEFGHIJKLMNOPABCDEFGHIJKLMNOP" } }""")]
    [InlineData("""{ "chrome": { "publisherId": "e68a0a97" } }""")]
    [InlineData("""{ "edge": { "productId": "x" } }""")]
    [InlineData("""{ "edge": { "extensionId": "qqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqq" } }""")]
    public void StoreFile_RejectsMalformedIds(string json)
    {
        Assert.Throws<FormatException>(() => ExtensionStore.Parse(json));
    }

    [Fact]
    public void EveryExtensionCopy_IsAllowed_AndStoreIdsLookLikeExtensionIds()
    {
        Assert.Equal(NativeHostRegistration.ExtensionId, NativeHostRegistration.ExtensionIds[0]);
        foreach (var id in NativeHostRegistration.ExtensionIds)
        {
            Assert.Matches("^[a-p]{32}$", id);
            Assert.True(NativeHostRegistration.IsAllowedCaller([$"chrome-extension://{id}/"]));
        }
    }

    [Fact]
    public void StoreManifest_DropsOnlyTheKey()
    {
        var original = File.ReadAllText(Path.Combine(FindRepoRoot(), "apps", "extension", "src", "manifest.json"));
        var store = NativeHostRegistration.StoreManifest(original);

        using var before = JsonDocument.Parse(original);
        using var after = JsonDocument.Parse(store);
        Assert.False(after.RootElement.TryGetProperty("key", out _));
        var expected = before.RootElement.EnumerateObject().Where(p => p.Name != "key").Select(p => (p.Name, p.Value.GetRawText()));
        var actual = after.RootElement.EnumerateObject().Select(p => (p.Name, p.Value.GetRawText()));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void StoreManifest_RefusesAKeyItCannotCleanlyRemove()
    {
        Assert.Throws<FormatException>(() => NativeHostRegistration.StoreManifest("{ \"name\": \"x\" }"));
        Assert.Throws<FormatException>(() => NativeHostRegistration.StoreManifest("{ \"name\": \"x\", \"key\": \"a\" }"));
    }

    [Fact]
    public void PrivacyPolicy_ListsEveryExtensionPermission()
    {
        var root = FindRepoRoot();
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "apps", "extension", "src", "manifest.json")));
        var policy = File.ReadAllText(Path.Combine(root, "PRIVACY.md"));
        foreach (var permission in doc.RootElement.GetProperty("permissions").EnumerateArray())
        {
            Assert.Contains($"`{permission.GetString()}`", policy);
        }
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
