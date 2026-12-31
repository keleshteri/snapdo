using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using SnapDo.Core;
using SnapDo.Core.Voice;

namespace SnapDo.Tests;

public sealed class VoiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"snapdo-voice-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    // ---- Settings ---------------------------------------------------------

    [Fact]
    public void Settings_DefaultIsOffWithEnglish()
    {
        var store = NewStore();
        var settings = VoiceSettings.Load(store);
        Assert.False(settings.Enabled);
        Assert.Equal([VoiceLanguage.English], settings.Languages);
        Assert.Equal(VoiceAction.Save, settings.Action);
        Assert.Equal("Ctrl+Alt+V", VoiceSettings.LoadHotkey(store).ToString());
        Assert.True(settings.Typing); // on once voice is on
        Assert.Equal(TypingMethod.Paste, settings.Method);
        Assert.Equal("Ctrl+Shift+Space", VoiceSettings.LoadTypingHotkey(store).ToString());
        Assert.True(VoiceSettings.DefaultTypingHotkey.IsValid);
    }

    [Fact]
    public void Settings_TypingRoundTrip()
    {
        var store = NewStore();
        (VoiceSettings.Default with { Typing = false, Method = TypingMethod.Type }).Save(store);
        var loaded = VoiceSettings.Load(store);
        Assert.False(loaded.Typing);
        Assert.Equal(TypingMethod.Type, loaded.Method);

        VoiceSettings.Default.Save(store); // the defaults leave nothing behind
        Assert.Null(store.GetSetting(VoiceSettings.TypingKey));
        Assert.Null(store.GetSetting(VoiceSettings.MethodKey));
    }

    // ---- Voice typing spacing -------------------------------------------

    private static readonly DateTimeOffset T0 = new(2026, 12, 31, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Spacing_FirstPieceHasNoSpace()
    {
        Assert.Equal("buy milk", new DictationSpacing().Prepare(1, "buy milk", T0));
    }

    [Fact]
    public void Spacing_NextPieceInSameWindowGetsASpace()
    {
        var spacing = new DictationSpacing();
        spacing.Typed(1, "buy milk", T0);
        Assert.Equal(" and eggs", spacing.Prepare(1, "and eggs", T0.AddSeconds(20)));
    }

    [Theory]
    [InlineData(2, 20)]   // another window
    [InlineData(1, 180)]  // too long ago
    public void Spacing_StartsFresh(int window, int seconds)
    {
        var spacing = new DictationSpacing();
        spacing.Typed(1, "buy milk", T0);
        Assert.Equal("and eggs", spacing.Prepare(window, "and eggs", T0.AddSeconds(seconds)));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("؟")]
    [InlineData("، بعد")]
    [InlineData(" already spaced")]
    public void Spacing_NoSpaceBeforePunctuation(string text)
    {
        var spacing = new DictationSpacing();
        spacing.Typed(1, "سلام", T0);
        Assert.Equal(text, spacing.Prepare(1, text, T0.AddSeconds(5)));
    }

    [Fact]
    public void Spacing_NoSpaceAfterANewLine()
    {
        var spacing = new DictationSpacing();
        spacing.Typed(1, "first line\n", T0);
        Assert.Equal("second", spacing.Prepare(1, "second", T0.AddSeconds(5)));
    }

    [Fact]
    public void Settings_RoundTrip()
    {
        var store = NewStore();
        new VoiceSettings(true, [VoiceLanguage.German, VoiceLanguage.Persian], VoiceAction.Edit).Save(store);
        var loaded = VoiceSettings.Load(store);
        Assert.True(loaded.Enabled);
        Assert.Equal([VoiceLanguage.Persian, VoiceLanguage.German], loaded.Languages); // settings order
        Assert.Equal(VoiceAction.Edit, loaded.Action);
    }

    [Theory]
    [InlineData("en,fa", "en,fa")]
    [InlineData(" DE , ar ", "ar,de")]
    [InlineData("es,xx,en,en", "en")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Settings_ParseLanguages(string? text, string expected) =>
        Assert.Equal(expected, string.Join(",", VoiceSettings.ParseLanguages(text).Select(l => l.Code)));

    [Fact]
    public void Languages_RightToLeft() =>
        Assert.Equal(["fa", "ar"], VoiceLanguage.All.Where(l => l.IsRightToLeft).Select(l => l.Code));

    // ---- Model files ------------------------------------------------------

    [Fact]
    public void FilesFor_OneLanguageNeedsNoLanguageDetection()
    {
        var files = VoiceModels.FilesFor([VoiceLanguage.Arabic]).Select(f => f.Name);
        Assert.Equal(["silero_vad.onnx", "ar.tzf"], files);
    }

    [Fact]
    public void FilesFor_EnglishAndPersianShareOneModel()
    {
        var files = VoiceModels.FilesFor([VoiceLanguage.English, VoiceLanguage.Persian]).Select(f => f.Name);
        Assert.Equal(["silero_vad.onnx", "tinylid.bin", "en-fa.tzf"], files);
    }

    [Fact]
    public void FilesFor_AllFourLanguages_About100MB()
    {
        var files = VoiceModels.FilesFor(VoiceLanguage.All);
        Assert.Equal(5, files.Count);
        Assert.InRange(files.Sum(f => f.DownloadSize), 95_000_000, 105_000_000);
        Assert.All(files, f => Assert.StartsWith($"https://raw.githubusercontent.com/dkaraush/tinyasr/{VoiceModels.Commit}/models/", f.Url));
    }

    [Fact]
    public void Catalog_HasAPackForEveryLanguage() =>
        Assert.All(VoiceLanguage.All, l => Assert.True(VoiceModels.Packs.ContainsKey(l.Pack), l.Code));

    [Fact]
    public async Task Download_ChecksAndUnpacks()
    {
        var (file, packed) = FakeModel("hello voice model");
        var handler = new BytesHandler(packed);
        var models = new VoiceModels(_dir, new HttpClient(handler));
        var reports = new List<VoiceDownloadProgress>();

        Assert.False(models.IsInstalled(file));
        await models.DownloadAsync([file], new SyncProgress(reports), CancellationToken.None);

        Assert.True(models.IsInstalled(file));
        Assert.Equal("hello voice model", File.ReadAllText(models.PathOf(file)));
        Assert.Equal(file.Url, handler.Urls.Single());
        Assert.Equal(packed.Length, reports[^1].Done);
        Assert.Equal([models.PathOf(file)], Directory.GetFiles(models.Directory)); // no .part files left

        await models.DownloadAsync([file], null, CancellationToken.None); // already there: no request
        Assert.Single(handler.Urls);
    }

    [Fact]
    public async Task Download_WrongChecksum_KeepsNothing()
    {
        var (file, packed) = FakeModel("real");
        var (_, other) = FakeModel("evil");
        var models = new VoiceModels(_dir, new HttpClient(new BytesHandler(other)));
        var lied = file with { DownloadSize = other.Length };

        var ex = await Assert.ThrowsAsync<VoiceModelException>(() => models.DownloadAsync([lied], null, CancellationToken.None));
        Assert.Contains("checksum", ex.Message);
        Assert.False(models.IsInstalled(lied));
        Assert.Empty(Directory.GetFiles(models.Directory));
    }

    [Fact]
    public async Task Download_TooBig_Stops()
    {
        var (file, packed) = FakeModel("model");
        var models = new VoiceModels(_dir, new HttpClient(new BytesHandler([.. packed, .. new byte[100]])));
        await Assert.ThrowsAsync<VoiceModelException>(() => models.DownloadAsync([file], null, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(models.Directory));
    }

    [Fact]
    public async Task Download_ServerError_SaysSo()
    {
        var (file, _) = FakeModel("model");
        var models = new VoiceModels(_dir, new HttpClient(new BytesHandler(null)));
        var ex = await Assert.ThrowsAsync<VoiceModelException>(() => models.DownloadAsync([file], null, CancellationToken.None));
        Assert.Contains("404", ex.Message);
    }

    [Fact]
    public async Task RemoveAll_DeletesEveryVersion()
    {
        var (file, packed) = FakeModel("model");
        var models = new VoiceModels(_dir, new HttpClient(new BytesHandler(packed)));
        await models.DownloadAsync([file], null, CancellationToken.None);
        Directory.CreateDirectory(Path.Combine(_dir, "models-old"));
        Assert.True(models.InstalledSize() > 0);

        models.RemoveAll();

        Assert.False(models.IsInstalled(file));
        Assert.Empty(Directory.GetDirectories(_dir));
    }

    // ---- Transcript -------------------------------------------------------

    [Fact]
    public void Transcript_CommitsPartialsAndJoins()
    {
        var t = new Transcript();
        Assert.True(t.Apply("""[{"type":"partial","open":[{"text":"Hello","start":0,"end":0.4}],"tail":[{"text":"wor","start":0.5,"end":0.7}]}]"""));
        Assert.Equal("Hello wor", t.Live);
        Assert.Equal("", t.Committed);

        t.Apply("""[{"type":"commit","words":[{"text":"Hello,","start":0,"end":0.4},{"text":"world","start":0.5,"end":0.9},{"text":".","start":0.9,"end":0.9,"join":true}]},{"type":"eou","at":1.2,"p":0.9}]""");
        Assert.Equal("Hello, world.", t.Committed);
        Assert.Equal("Hello, world.", t.Live);

        t.Apply("""[{"type":"partial","open":[{"text":"Bye","start":1.5,"end":1.8}],"tail":[]}]""");
        Assert.Equal("Hello, world. Bye", t.Live);
        Assert.False(t.Apply("[]"));
        Assert.False(t.Apply(null));
    }

    [Fact]
    public void Transcript_ReplaceAndPersian()
    {
        var t = new Transcript();
        t.Apply("""[{"type":"commit","words":[{"text":"a","start":0,"end":1}]}]""");
        t.Apply("""[{"type":"replace","words":[{"text":"فردا","start":0,"end":0.5},{"text":"ساعت","start":0.5,"end":1},{"text":"۱۰","start":1,"end":1.2}]}]""");
        Assert.Equal("فردا ساعت ۱۰", t.Committed);
    }

    [Fact]
    public void Transcript_FilePieces()
    {
        var t = new Transcript();
        t.ApplyFilePieces("""[{"text":"Erinnere mich daran,","start":0,"end":1.5},{"text":"Milch zu kaufen.","start":1.6,"end":3}]""");
        Assert.Equal("Erinnere mich daran, Milch zu kaufen.", t.Committed);
    }

    // ---- The real library (when built) -----------------------------------

    /// <summary>artifacts\native\win-x64\tinyasr.dll, built by build\tinyasr.ps1; null when it isn't there.</summary>
    private static string? BuiltLibrary()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SnapDo.slnx")))
        {
            dir = dir.Parent;
        }
        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "win-arm64" : "win-x64";
        var path = dir is null ? null : Path.Combine(dir.FullName, "artifacts", "native", arch, "tinyasr.dll");
        return path is not null && File.Exists(path) ? path : null;
    }

    [Fact]
    public void Library_HasTheExpectedVersion()
    {
        if (BuiltLibrary() is not { } dll)
        {
            return; // not built here (needs Rust): build\tinyasr.ps1
        }
        TinyAsrLibrary.UsePath(dll);
        Assert.Equal(10u, TinyAsrLibrary.Version());
    }

    /// <summary>
    /// Recognizes real speech when SNAPDO_VOICE_TEST_DIR names a folder with the unpacked model files
    /// (en-fa.tzf, ar.tzf, fr-de.tzf, silero_vad.onnx, tinylid.bin) and 16 kHz mono float32 clips <c>xx-*.f32</c>,
    /// where xx is the language spoken and the rest of the name (dashes for spaces) a phrase it must contain.
    /// </summary>
    [Fact]
    public void Library_RecognizesSpeech()
    {
        var testDir = Environment.GetEnvironmentVariable("SNAPDO_VOICE_TEST_DIR");
        if (BuiltLibrary() is not { } dll || string.IsNullOrEmpty(testDir) || !Directory.Exists(testDir))
        {
            return;
        }
        TinyAsrLibrary.UsePath(dll);
        var models = new VoiceModels(_dir, new HttpClient(new BytesHandler(null)));
        Directory.CreateDirectory(models.Directory);
        foreach (var file in VoiceModels.FilesFor(VoiceLanguage.All))
        {
            File.Copy(Path.Combine(testDir, file.Name), models.PathOf(file));
        }

        using var engine = new SpeechEngine(models);
        var clips = Directory.GetFiles(testDir, "*.f32");
        Assert.NotEmpty(clips);
        foreach (var clip in clips)
        {
            var name = Path.GetFileNameWithoutExtension(clip);
            var expected = VoiceLanguage.Find(name[..2])!;
            var phrase = name[3..].Replace('-', ' ');
            var bytes = File.ReadAllBytes(clip);
            var audio = new float[bytes.Length / 4];
            Buffer.BlockCopy(bytes, 0, audio, 0, audio.Length * 4);

            using var utterance = engine.Start(VoiceLanguage.All);
            for (var i = 0; i < audio.Length; i += 800) // 50 ms blocks, as the microphone delivers them
            {
                utterance.Push(audio.AsSpan(i, Math.Min(800, audio.Length - i)));
            }
            var text = utterance.Finish();
            Assert.Equal(expected, utterance.Language);
            Assert.Contains(phrase, text, StringComparison.OrdinalIgnoreCase);

            // The same clip as a whole recording (a voice message), with progress.
            var reported = new List<double>();
            var (fileText, fileLanguage) = engine.TranscribeFile(audio, VoiceLanguage.All, reported.Add);
            Assert.Equal(expected, fileLanguage);
            Assert.Contains(phrase, fileText, StringComparison.OrdinalIgnoreCase);
            Assert.NotEmpty(reported);
            Assert.All(reported, p => Assert.InRange(p, 0, 1));
        }

        Assert.Equal((string.Empty, (VoiceLanguage?)null), engine.TranscribeFile(new float[16000 * 3], VoiceLanguage.All));
        Assert.Throws<OperationCanceledException>(() =>
            engine.TranscribeFile(new float[16000 * 3], [VoiceLanguage.English], null, new CancellationToken(canceled: true)));

        using var silence = engine.Start([VoiceLanguage.English, VoiceLanguage.German]);
        silence.Push(new float[16000 * 2]);
        Assert.Equal("", silence.Finish());
    }

    // ---- Helpers ----------------------------------------------------------

    private TaskStore NewStore()
    {
        var store = new TaskStore(Path.Combine(_dir, "tasks.db"));
        store.Initialize();
        return store;
    }

    private static (VoiceModelFile File, byte[] Packed) FakeModel(string content)
    {
        var raw = Encoding.UTF8.GetBytes(content);
        using var buffer = new MemoryStream();
        using (var gz = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            gz.Write(raw);
        }
        var packed = buffer.ToArray();
        var file = new VoiceModelFile("test.tzf", packed.Length, Convert.ToHexStringLower(SHA256.HashData(packed)),
            raw.Length, Convert.ToHexStringLower(SHA256.HashData(raw)));
        return (file, packed);
    }

    /// <summary>Replies with these bytes, or 404 for null.</summary>
    private sealed class BytesHandler(byte[]? body) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri!.ToString());
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    /// <summary>IProgress that records on the reporting thread (Progress&lt;T&gt; would post later).</summary>
    private sealed class SyncProgress(List<VoiceDownloadProgress> reports) : IProgress<VoiceDownloadProgress>
    {
        public void Report(VoiceDownloadProgress value) => reports.Add(value);
    }
}
