using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapDo.Core.Updates;

/// <summary>A newer release, with the download for this PC.</summary>
public sealed record UpdateInfo(string Version, string PageUrl, string? Notes, string ZipName, Uri ZipUrl, Uri Sha256Url,
    Uri SignatureUrl);

/// <summary>Failure while checking for or downloading an update; the message is meant for the user.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Looks for a newer SnapDo on GitHub Releases (the latest release, never drafts or pre-releases),
/// downloads the zip for this PC and checks it against the published SHA-256, whose signature must verify
/// with SnapDo's release key (<see cref="UpdateSignature"/>), before using it.
/// </summary>
public sealed class UpdateChecker : IDisposable
{
    public const string DefaultRepository = "keleshteri/snapdo";
    public static readonly Uri DefaultApiBase = new("https://api.github.com/");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly HttpClient _http;
    private readonly string _repository;
    private readonly string _publicKey;

    /// <param name="publicKey">The key release checksums must be signed with (tests use their own).</param>
    public UpdateChecker(string currentVersion, HttpMessageHandler? handler = null, Uri? apiBase = null,
        string repository = DefaultRepository, string publicKey = UpdateSignature.ReleasePublicKey)
    {
        CurrentVersion = currentVersion;
        _repository = repository;
        _publicKey = publicKey;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = apiBase ?? DefaultApiBase;
        _http.Timeout = TimeSpan.FromMinutes(5);
        // GitHub requires a User-Agent; keep it generic.
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"SnapDo/{currentVersion}");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public string CurrentVersion { get; }

    /// <summary>win-x64 or win-arm64, matching the release zip names.</summary>
    public static string CurrentRuntime =>
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64
            ? "win-arm64"
            : "win-x64";

    /// <returns>The newer release, or null when this version is the latest (or the release has no zip for this PC).</returns>
    public async Task<UpdateInfo?> CheckAsync(string runtime, CancellationToken ct = default)
    {
        ReleaseDto? release;
        try
        {
            using var response = await _http.GetAsync($"repos/{_repository}/releases/latest", ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null; // No releases yet (or the repository isn't public).
            }
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException($"GitHub answered {(int)response.StatusCode} when checking for updates.");
            }
            release = await response.Content.ReadFromJsonAsync<ReleaseDto>(Json, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("Can't reach GitHub to check for updates.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException("GitHub didn't respond in time.", ex);
        }
        catch (JsonException ex)
        {
            throw new UpdateException("GitHub sent a release SnapDo doesn't understand.", ex);
        }

        if (release is null || release.Draft || release.Prerelease
            || !AppVersion.TryParse(release.TagName, out var version)
            || !AppVersion.IsNewer(version, CurrentVersion))
        {
            return null;
        }

        var zipName = $"SnapDo-{version}-{runtime}.zip";
        var zip = release.Assets?.FirstOrDefault(a => string.Equals(a.Name, zipName, StringComparison.OrdinalIgnoreCase));
        var sha = release.Assets?.FirstOrDefault(a => string.Equals(a.Name, zipName + ".sha256", StringComparison.OrdinalIgnoreCase));
        var sig = release.Assets?.FirstOrDefault(a => string.Equals(a.Name, zipName + ".sha256.sig", StringComparison.OrdinalIgnoreCase));
        if (zip is null || sha is null || sig is null)
        {
            Log.Info($"Release {version} has no {zipName} with a signed checksum; not offering it.");
            return null;
        }

        return new UpdateInfo(version, release.HtmlUrl, release.Body, zipName,
            new Uri(zip.BrowserDownloadUrl), new Uri(sha.BrowserDownloadUrl), new Uri(sig.BrowserDownloadUrl));
    }

    /// <summary>
    /// Downloads the update into <paramref name="workDir"/>, checks the zip's SHA-256 and unpacks SnapDo.exe.
    /// </summary>
    /// <param name="progress">0 to 1 while the zip downloads.</param>
    /// <returns>Path of the new SnapDo.exe.</returns>
    public async Task<string> DownloadAsync(UpdateInfo update, string workDir, IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (Directory.Exists(workDir))
        {
            Directory.Delete(workDir, recursive: true);
        }
        Directory.CreateDirectory(workDir);
        var zipPath = Path.Combine(workDir, update.ZipName);

        try
        {
            // The checksum only counts if SnapDo's release key signed it.
            var checksum = await _http.GetByteArrayAsync(update.Sha256Url, ct);
            var signature = await _http.GetStringAsync(update.SignatureUrl, ct);
            if (!UpdateSignature.Verify(checksum, signature, _publicKey))
            {
                throw new UpdateException(
                    "This update isn't signed by SnapDo's release key, so it wasn't installed. Download SnapDo from its release page instead.");
            }
            var expected = ParseSha256(System.Text.Encoding.UTF8.GetString(checksum));

            using (var response = await _http.GetAsync(update.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = File.Create(zipPath);
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    if (total > 0)
                    {
                        progress?.Report((double)done / total.Value);
                    }
                }
            }

            string actual;
            await using (var file = File.OpenRead(zipPath))
            {
                actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
            }
            if (actual != expected)
            {
                throw new UpdateException("The download is damaged (its checksum doesn't match). Try again later.");
            }

            using var archive = ZipFile.OpenRead(zipPath);
            var entry = archive.Entries.FirstOrDefault(e => e.FullName.Equals("SnapDo.exe", StringComparison.OrdinalIgnoreCase))
                        ?? throw new UpdateException("The download doesn't contain SnapDo.exe.");
            var exePath = Path.Combine(workDir, "SnapDo.exe");
            entry.ExtractToFile(exePath, overwrite: true);
            return exePath;
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("Couldn't download the update. Check your internet connection.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException("The download took too long. Try again later.", ex);
        }
        catch (InvalidDataException ex)
        {
            throw new UpdateException("The download isn't a valid zip file.", ex);
        }
    }

    /// <summary>Reads "&lt;hex&gt;  file.zip" (the format build/publish.ps1 writes).</summary>
    public static string ParseSha256(string text)
    {
        var hash = text.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
        {
            throw new UpdateException("The release's checksum file is not valid.");
        }
        return hash.ToLowerInvariant();
    }

    public void Dispose() => _http.Dispose();

    private sealed record ReleaseDto(string? TagName, string HtmlUrl, string? Body, bool Draft, bool Prerelease, List<AssetDto>? Assets);

    private sealed record AssetDto(string Name, string BrowserDownloadUrl);
}
