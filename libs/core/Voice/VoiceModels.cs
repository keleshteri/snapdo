using System.IO.Compression;
using System.Security.Cryptography;

namespace SnapDo.Core.Voice;

/// <summary>One model file: where to download it (gzipped) and the SHA-256 of both forms.</summary>
public sealed record VoiceModelFile(string Name, long DownloadSize, string DownloadSha256, long Size, string Sha256)
{
    public string Url => $"{VoiceModels.BaseUrl}{Name}.gz";
}

/// <summary>What a download is doing, for a progress bar.</summary>
public sealed record VoiceDownloadProgress(string File, long Done, long Total);

/// <summary>
/// The model files voice input needs, downloaded on first use from the tinyasr repository at the commit
/// build/tinyasr.ps1 builds tinyasr.dll from (the library reads only the model version of its own release).
/// Every file is checked against the SHA-256 below before it is used.
/// </summary>
public sealed class VoiceModels(string directory, HttpClient http)
{
    public const string Commit = "c2e03f26442ab2e4b9e14c3919a85eede2f86d84";
    public const string BaseUrl = $"https://raw.githubusercontent.com/dkaraush/tinyasr/{Commit}/models/";

    /// <summary>Silero VAD: finds speech in the audio (needed by every recognizer and by tinylid).</summary>
    public static readonly VoiceModelFile Vad = new("silero_vad.onnx", 1_936_861,
        "4f4fd094f7d05a852d037c5c190c91fd2c0b87047f4f788da63ad7322e7fbc13", 2_204_103,
        "f6f4407b41e05e277e7f5cfd9b9ae957b1dfe763c6076a934734c0b448e09b31");

    /// <summary>tinylid: tells which language is spoken, when more than one is chosen.</summary>
    public static readonly VoiceModelFile LanguageId = new("tinylid.bin", 3_878_012,
        "3c5a84e8ef21c8245f07a9fe1f3ea2c0bf1366b2a2db7ecc26668d491ecf8e79", 4_443_098,
        "fd4535843d26625a3267b5ca269e145007c62188da718672930bb409653e64bc");

    /// <summary>The recognizers, by pack name (<see cref="VoiceLanguage.Pack"/>).</summary>
    public static readonly IReadOnlyDictionary<string, VoiceModelFile> Packs = new Dictionary<string, VoiceModelFile>
    {
        ["en-fa"] = new("en-fa.tzf", 30_111_631, "026ec5da9f9eede7619f2c18e1fe2766a389dd6368f998572d2edc7cb9e36411",
            34_619_127, "35464d05b0f542c898a1194fb7d5abcb99f2743760abcf4dc48934e08a0583c8"),
        ["ar"] = new("ar.tzf", 31_288_207, "5fe1ead077de58c3ad899b9ca8f25bf64797872ca8f8a380d41a8ed927e8cbb4",
            47_732_701, "9d7104277ee5cb5e6e2b66ad135ea1eea841ea43b1eb4108227e1ad47bcfaf41"),
        ["fr-de"] = new("fr-de.tzf", 32_274_593, "bad824503ae2250abab9004e36e863746e540209e01200a2294314e185a6b226",
            37_013_290, "18d414e8063fc51930fde88790432d1072043f8a23962c494371471d3cdbb4dc"),
    };

    public string Directory { get; } = Path.Combine(directory, "models-" + Commit[..8]);

    /// <summary>The files these languages need: VAD, language ID (for two or more) and one recognizer per pack.</summary>
    public static IReadOnlyList<VoiceModelFile> FilesFor(IEnumerable<VoiceLanguage> languages)
    {
        var list = languages.ToList();
        var files = new List<VoiceModelFile> { Vad };
        if (list.Count > 1)
        {
            files.Add(LanguageId);
        }
        files.AddRange(list.Select(l => l.Pack).Distinct().Select(p => Packs[p]));
        return files;
    }

    public string PathOf(VoiceModelFile file) => Path.Combine(Directory, file.Name);

    /// <summary>Downloaded and complete (the full check happened when it was downloaded).</summary>
    public bool IsInstalled(VoiceModelFile file) =>
        new FileInfo(PathOf(file)) is { Exists: true } info && info.Length == file.Size;

    public IReadOnlyList<VoiceModelFile> Missing(IEnumerable<VoiceLanguage> languages) =>
        FilesFor(languages).Where(f => !IsInstalled(f)).ToList();

    /// <summary>Bytes still to download for these languages.</summary>
    public long MissingDownloadSize(IEnumerable<VoiceLanguage> languages) => Missing(languages).Sum(f => f.DownloadSize);

    /// <summary>Downloads every missing file for these languages, checking each one.</summary>
    /// <exception cref="VoiceModelException">A download failed or a file didn't match its checksum.</exception>
    public Task DownloadAsync(IEnumerable<VoiceLanguage> languages, IProgress<VoiceDownloadProgress>? progress,
                              CancellationToken cancel) =>
        DownloadAsync(FilesFor(languages), progress, cancel);

    /// <summary>Downloads the files of this list that are missing, checking each one.</summary>
    public async Task DownloadAsync(IReadOnlyList<VoiceModelFile> files, IProgress<VoiceDownloadProgress>? progress,
                                    CancellationToken cancel)
    {
        var missing = files.Where(f => !IsInstalled(f)).ToList();
        var total = missing.Sum(f => f.DownloadSize);
        long before = 0;
        System.IO.Directory.CreateDirectory(Directory);
        foreach (var file in missing)
        {
            var offset = before;
            await DownloadAsync(file, done => progress?.Report(new VoiceDownloadProgress(file.Name, offset + done, total)), cancel);
            before += file.DownloadSize;
        }
        progress?.Report(new VoiceDownloadProgress(string.Empty, total, total));
    }

    private async Task DownloadAsync(VoiceModelFile file, Action<long> progress, CancellationToken cancel)
    {
        var target = PathOf(file);
        var packed = target + ".gz.part";
        var unpacked = target + ".part";
        try
        {
            // 1. The gzipped file, hashed while it streams in.
            try
            {
                using var response = await http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, cancel);
                if (!response.IsSuccessStatusCode)
                {
                    throw new VoiceModelException($"Downloading {file.Name} failed: the server answered {(int)response.StatusCode}.");
                }
                await using var body = await response.Content.ReadAsStreamAsync(cancel);
                await using var output = File.Create(packed);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await body.ReadAsync(buffer, cancel)) > 0)
                {
                    if (done + read > file.DownloadSize)
                    {
                        throw new VoiceModelException($"{file.Name} is bigger than expected; it was not used.");
                    }
                    sha.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                    done += read;
                    progress(done);
                }
                if (done != file.DownloadSize || !Matches(sha.GetHashAndReset(), file.DownloadSha256))
                {
                    throw new VoiceModelException($"{file.Name} didn't download correctly (checksum mismatch); it was not used.");
                }
            }
            catch (HttpRequestException ex)
            {
                throw new VoiceModelException($"Couldn't download {file.Name}: {ex.Message}", ex);
            }

            // 2. Unpacked, and checked again.
            await using (var input = new GZipStream(File.OpenRead(packed), CompressionMode.Decompress))
            await using (var output = File.Create(unpacked))
            {
                await input.CopyToAsync(output, cancel);
            }
            if (!Matches(await HashFileAsync(unpacked, cancel), file.Sha256))
            {
                throw new VoiceModelException($"{file.Name} didn't unpack correctly; it was not used.");
            }
            File.Move(unpacked, target, overwrite: true);
        }
        finally
        {
            TryDelete(packed);
            TryDelete(unpacked);
        }
    }

    /// <summary>Deletes every downloaded model (all versions).</summary>
    public void RemoveAll()
    {
        var parent = Path.GetDirectoryName(Directory)!;
        if (!System.IO.Directory.Exists(parent))
        {
            return;
        }
        foreach (var dir in System.IO.Directory.GetDirectories(parent, "models-*"))
        {
            System.IO.Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>Space the downloaded models take on disk.</summary>
    public long InstalledSize() =>
        System.IO.Directory.Exists(Directory)
            ? new DirectoryInfo(Directory).GetFiles().Sum(f => f.Length)
            : 0;

    private static async Task<byte[]> HashFileAsync(string path, CancellationToken cancel)
    {
        await using var stream = File.OpenRead(path);
        return await SHA256.HashDataAsync(stream, cancel);
    }

    private static bool Matches(byte[] hash, string expectedHex) =>
        string.Equals(Convert.ToHexStringLower(hash), expectedHex, StringComparison.OrdinalIgnoreCase);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Couldn't delete {Path.GetFileName(path)}", ex);
        }
    }

    /// <summary>"94 MB" style size.</summary>
    public static string DescribeSize(long bytes) => bytes switch
    {
        >= 1_000_000 => $"{bytes / 1_000_000.0:0} MB",
        >= 1_000 => $"{bytes / 1_000.0:0} KB",
        _ => $"{bytes} bytes",
    };
}

public sealed class VoiceModelException(string message, Exception? inner = null) : Exception(message, inner);
