using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using SnapDo.Core.Updates;

namespace SnapDo.Tests;

public class AppVersionTests
{
    [Theory]
    [InlineData("0.7.0", "0.6.0", 1)]
    [InlineData("v0.7.0", "0.7.0", 0)]
    [InlineData("0.10.0", "0.9.9", 1)]
    [InlineData("1.0.0", "0.99.99", 1)]
    [InlineData("0.7.0", "0.7.0-beta.1", 1)]
    [InlineData("0.7.0-beta.2", "0.7.0-beta.10", -1)]
    [InlineData("0.7.0-beta.1", "0.7.0-alpha.5", 1)]
    [InlineData("0.7.0+abc123", "0.7.0", 0)]
    public void Compare_FollowsSemanticVersioning(string a, string b, int expected)
    {
        Assert.Equal(expected, Math.Sign(AppVersion.Compare(a, b)));
        Assert.Equal(-expected, Math.Sign(AppVersion.Compare(b, a)));
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("1.2")]
    [InlineData("1.2.3-")]
    [InlineData("")]
    public void TryParse_RejectsNonVersions(string value) => Assert.False(AppVersion.TryParse(value, out _));
}

public sealed class UpdateCheckerTests : IDisposable
{
    private readonly RecordingHandler _handler = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"snapdo-update-{Guid.NewGuid():N}");

    // A release key for the tests only; the real one never leaves the release build.
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose()
    {
        _key.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private UpdateChecker Checker(string current = "0.7.0") => new(current, _handler, publicKey: UpdateSignature.PublicKeyOf(_key));

    private static string Release(string tag, bool prerelease = false, string runtime = "win-x64", bool withSha = true, bool withSig = true)
    {
        var v = tag.TrimStart('v');
        var sha = withSha
            ? $$""",{"name":"SnapDo-{{v}}-{{runtime}}.zip.sha256","browser_download_url":"https://dl.example/{{v}}.sha256"}"""
            : string.Empty;
        if (withSig)
        {
            sha += $$""",{"name":"SnapDo-{{v}}-{{runtime}}.zip.sha256.sig","browser_download_url":"https://dl.example/{{v}}.sha256.sig"}""";
        }
        return $$"""
            {"tag_name":"{{tag}}","html_url":"https://github.com/keleshteri/snapdo/releases/tag/{{tag}}",
             "body":"Edit and delete tasks","draft":false,"prerelease":{{(prerelease ? "true" : "false")}},
             "assets":[{"name":"SnapDo-{{v}}-{{runtime}}.zip","browser_download_url":"https://dl.example/{{v}}.zip"}{{sha}}]}
            """;
    }

    [Fact]
    public async Task NewerRelease_IsOffered_WithTheZipForThisRuntime()
    {
        _handler.Reply(HttpStatusCode.OK, Release("v0.8.0"));

        var update = await Checker().CheckAsync("win-x64");

        Assert.NotNull(update);
        Assert.Equal("0.8.0", update.Version);
        Assert.Equal("SnapDo-0.8.0-win-x64.zip", update.ZipName);
        Assert.Equal("https://dl.example/0.8.0.zip", update.ZipUrl.ToString());
        Assert.Equal("https://dl.example/0.8.0.sha256.sig", update.SignatureUrl.ToString());
        Assert.Equal("Edit and delete tasks", update.Notes);
        var req = Assert.Single(_handler.Requests);
        Assert.Equal("https://api.github.com/repos/keleshteri/snapdo/releases/latest", req.Url);
        Assert.Null(req.Auth);
    }

    [Theory]
    [InlineData("v0.7.0")]
    [InlineData("v0.6.0")]
    public async Task SameOrOlderRelease_IsNotOffered(string tag)
    {
        _handler.Reply(HttpStatusCode.OK, Release(tag));
        Assert.Null(await Checker().CheckAsync("win-x64"));
    }

    [Fact]
    public async Task PreRelease_MissingZip_MissingChecksum_OrMissingSignature_IsNotOffered()
    {
        _handler.Reply(HttpStatusCode.OK, Release("v0.8.0-beta.1", prerelease: true));
        Assert.Null(await Checker().CheckAsync("win-x64"));

        _handler.Reply(HttpStatusCode.OK, Release("v0.8.0", runtime: "win-x64"));
        Assert.Null(await Checker().CheckAsync("win-arm64"));

        _handler.Reply(HttpStatusCode.OK, Release("v0.8.0", withSha: false, withSig: false));
        Assert.Null(await Checker().CheckAsync("win-x64"));

        _handler.Reply(HttpStatusCode.OK, Release("v0.8.0", withSig: false));
        Assert.Null(await Checker().CheckAsync("win-x64"));
    }

    [Fact]
    public async Task NoReleases_IsNotAnError_ButServerErrorIs()
    {
        _handler.Reply(HttpStatusCode.NotFound, "{}");
        Assert.Null(await Checker().CheckAsync("win-x64"));

        _handler.Reply(HttpStatusCode.InternalServerError, "{}");
        await Assert.ThrowsAsync<UpdateException>(() => Checker().CheckAsync("win-x64"));
    }

    private static byte[] ZipWithExe(byte[] exe)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = zip.CreateEntry("SnapDo.exe").Open();
            entry.Write(exe);
        }
        return ms.ToArray();
    }

    private void ReplyBytes(byte[] bytes) =>
        _handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });

    private static UpdateInfo Info => new("0.8.0", "https://github.com/x", null, "SnapDo-0.8.0-win-x64.zip",
        new Uri("https://dl.example/0.8.0.zip"), new Uri("https://dl.example/0.8.0.sha256"), new Uri("https://dl.example/0.8.0.sha256.sig"));

    /// <summary>Queues the checksum file and its signature (made with <paramref name="signer"/>, default the test key).</summary>
    private void ReplySignedChecksum(string checksum, ECDsa? signer = null)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(checksum);
        ReplyBytes(bytes);
        _handler.Reply(HttpStatusCode.OK, UpdateSignature.Sign(bytes, signer ?? _key));
    }

    [Fact]
    public async Task Download_ChecksTheSignatureAndHash_AndUnpacksTheExe()
    {
        var exe = "new exe"u8.ToArray();
        var zip = ZipWithExe(exe);
        ReplySignedChecksum($"{Convert.ToHexStringLower(SHA256.HashData(zip))}  SnapDo-0.8.0-win-x64.zip\r\n");
        ReplyBytes(zip);
        var reports = new List<double>();

        var path = await Checker().DownloadAsync(Info, _dir, new SyncProgress(reports));

        Assert.Equal(exe, File.ReadAllBytes(path));
        Assert.Equal("SnapDo.exe", Path.GetFileName(path));
        Assert.Equal(1.0, reports.Last());
    }

    [Fact]
    public async Task Download_WithWrongHash_IsRejected()
    {
        ReplySignedChecksum(new string('a', 64) + "  SnapDo-0.8.0-win-x64.zip");
        ReplyBytes(ZipWithExe("tampered"u8.ToArray()));

        var ex = await Assert.ThrowsAsync<UpdateException>(() => Checker().DownloadAsync(Info, _dir));
        Assert.Contains("checksum", ex.Message);
        Assert.False(File.Exists(Path.Combine(_dir, "SnapDo.exe")));
    }

    [Fact]
    public async Task Download_SignedWithAnotherKey_IsRejected_BeforeTheZipIsFetched()
    {
        // Someone replaced the zip and wrote a matching checksum, but doesn't have the release key.
        var zip = ZipWithExe("evil"u8.ToArray());
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        ReplySignedChecksum($"{Convert.ToHexStringLower(SHA256.HashData(zip))}  SnapDo-0.8.0-win-x64.zip", other);

        var ex = await Assert.ThrowsAsync<UpdateException>(() => Checker().DownloadAsync(Info, _dir));

        Assert.Contains("isn't signed", ex.Message);
        Assert.Equal(2, _handler.Requests.Count);
        Assert.False(File.Exists(Path.Combine(_dir, "SnapDo.exe")));
    }

    [Fact]
    public void Signatures_FailForChangedData_OtherKeys_AndGarbage()
    {
        var data = "abc  SnapDo.zip"u8.ToArray();
        var publicKey = UpdateSignature.PublicKeyOf(_key);
        var signature = UpdateSignature.Sign(data, _key);

        Assert.True(UpdateSignature.Verify(data, signature, publicKey));
        Assert.False(UpdateSignature.Verify("abd  SnapDo.zip"u8.ToArray(), signature, publicKey));
        Assert.False(UpdateSignature.Verify(data, signature)); // The real release key didn't sign it.
        Assert.False(UpdateSignature.Verify(data, "not base64!", publicKey));
        Assert.False(UpdateSignature.Verify(data, Convert.ToBase64String(new byte[64]), publicKey));
    }

    [Fact]
    public void TheBuiltInReleaseKey_IsAValidP256PublicKey()
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(UpdateSignature.ReleasePublicKey), out _);
        Assert.Equal(256, key.KeySize);
    }

    [Fact]
    public void ParseSha256_RejectsGarbage()
    {
        Assert.Equal(new string('a', 64), UpdateChecker.ParseSha256(new string('A', 64) + "  x.zip"));
        Assert.Throws<UpdateException>(() => UpdateChecker.ParseSha256("<html>not found</html>"));
    }

    /// <summary>Progress&lt;T&gt; posts to a sync context; this reports straight away.</summary>
    private sealed class SyncProgress(List<double> list) : IProgress<double>
    {
        public void Report(double value) => list.Add(value);
    }
}

public sealed class UpdateInstallerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("snapdo-install-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Replace_SwapsTheExe_KeepsOld_ThenCleanUpRemovesIt()
    {
        var current = Path.Combine(_dir, "SnapDo.exe");
        var downloaded = Path.Combine(_dir, "download", "SnapDo.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(downloaded)!);
        File.WriteAllText(current, "old");
        File.WriteAllText(downloaded, "new");
        File.WriteAllText(UpdateInstaller.OldPath(current), "from an earlier update");

        Assert.True(UpdateInstaller.CanReplace(current));
        UpdateInstaller.Replace(current, downloaded);

        Assert.Equal("new", File.ReadAllText(current));
        Assert.Equal("old", File.ReadAllText(UpdateInstaller.OldPath(current)));
        Assert.False(File.Exists(downloaded));

        UpdateInstaller.CleanUp(current);
        Assert.False(File.Exists(UpdateInstaller.OldPath(current)));
    }

    [Fact]
    public void Replace_PutsTheOldExeBack_WhenTheNewOneIsMissing()
    {
        var current = Path.Combine(_dir, "SnapDo.exe");
        File.WriteAllText(current, "old");

        Assert.Throws<UpdateException>(() => UpdateInstaller.Replace(current, Path.Combine(_dir, "missing.exe")));

        Assert.Equal("old", File.ReadAllText(current));
        Assert.False(File.Exists(UpdateInstaller.OldPath(current)));
    }
}

public sealed class InstalledCopyTests
{
    [Theory]
    [InlineData(@"C:\Users\sam\AppData\Local\Programs\SnapDo", true)]
    [InlineData(@"C:\Users\sam\AppData\Local\Programs\SnapDo\", true)]
    [InlineData(@"c:\users\SAM\appdata\local\programs\snapdo", true)]
    [InlineData(@"""C:\Users\sam\AppData\Local\Programs\SnapDo\""", true)]
    [InlineData(@"C:\Users\sam\AppData\Local\Programs\SnapDo2", false)]
    [InlineData(@"C:\Users\sam\Downloads", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsThisCopy_ComparesTheInstallFolder(string? installLocation, bool expected) =>
        Assert.Equal(expected, InstalledCopy.IsThisCopy(installLocation, @"C:\Users\sam\AppData\Local\Programs\SnapDo\SnapDo.exe"));

    [Fact]
    public void TheAppId_MatchesTheInstallerScript()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "SnapDo.slnx"))) root = Path.GetDirectoryName(root)!;
        var iss = File.ReadAllText(Path.Combine(root, "installer", "SnapDo.iss"));
        // Inno Setup writes a literal "{" as "{{".
        Assert.Contains("AppId={" + InstalledCopy.AppId, iss);
        Assert.Contains("AppMutex=SnapDo.SingleInstance", iss);
    }
}
