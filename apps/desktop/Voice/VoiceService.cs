using System.Diagnostics;
using System.Net.Http;
using System.Windows.Threading;
using SnapDo.App.Interop;
using SnapDo.Core;
using SnapDo.Core.Voice;
using static SnapDo.App.Interop.NativeMethods;

namespace SnapDo.App.Voice;

/// <summary>What starts listening: a hotkey or a mouse button, and how to tell it's still held.</summary>
internal sealed record VoiceTrigger(string Name, Func<bool> IsHeld)
{
    public static VoiceTrigger Key(HotkeyGesture gesture) => new(gesture.ToString(), () => IsKeyDown((ushort)gesture.Key));
}

/// <summary>What was said, and in which language.</summary>
internal sealed record VoiceResult(string Text, VoiceLanguage? Language);

/// <summary>
/// Voice input: the voice hotkey starts listening. Hold it while you speak and let go to finish, or tap it once
/// to start and again to finish. Esc cancels. Speech is recognized on this PC; audio is never saved or sent.
/// </summary>
internal sealed class VoiceService : IDisposable
{
    /// <summary>A press shorter than this switches to tap mode (press again to finish).</summary>
    private static readonly TimeSpan TapThreshold = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan MaxLength = TimeSpan.FromMinutes(2);
    /// <summary>Models leave memory after this long without voice input.</summary>
    private static readonly TimeSpan UnloadAfter = TimeSpan.FromMinutes(10);

    private readonly TaskStore _store;
    private readonly SerialWorker _worker = new("SnapDo voice");
    private readonly DispatcherTimer _unloadTimer;
    private readonly HttpClient _http;
    private SpeechEngine? _engine;
    private VoiceOverlay? _overlay;
    private string? _libraryProblem;
    private bool _libraryChecked;

    private bool _busy;
    private bool _tapMode;
    private TaskCompletionSource<bool>? _stop; // true: finish, false: cancel

    public VoiceService(TaskStore store)
    {
        _store = store;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"SnapDo/{AppInfo.Version}");
        Models = new VoiceModels(AppPaths.VoiceDirectory, _http);
        _unloadTimer = new DispatcherTimer { Interval = UnloadAfter };
        _unloadTimer.Tick += (_, _) =>
        {
            _unloadTimer.Stop();
            if (!_busy && _engine is { } engine)
            {
                _worker.Post(engine.Unload);
                Log.Info("Voice: models unloaded after 10 minutes unused");
            }
        };
    }

    public VoiceModels Models { get; }

    /// <summary>The last things you said (memory only), to copy again from the tray menu.</summary>
    public RecentDictations Recent { get; } = new();

    private readonly QuietMedia _quietMedia = new();

    public VoiceSettings Settings => VoiceSettings.Load(_store);

    public bool IsListening => _busy;

    /// <summary>Null if the speech library works here, else why not.</summary>
    public string? LibraryProblem
    {
        get
        {
            if (!_libraryChecked)
            {
                _libraryChecked = true;
                _libraryProblem = VoiceLibrary.Prepare();
                if (_libraryProblem is not null)
                {
                    Log.Info($"Voice: {_libraryProblem}");
                }
            }
            return _libraryProblem;
        }
    }

    /// <summary>Null when voice input is ready to use, else what still has to happen.</summary>
    public string? SetupProblem()
    {
        if (LibraryProblem is { } problem)
        {
            return problem;
        }
        var settings = Settings;
        if (!settings.Enabled)
        {
            return "Voice input is turned off.";
        }
        var missing = Models.MissingDownloadSize(settings.Languages);
        return missing > 0
            ? $"The speech models for {string.Join(", ", settings.Languages.Select(l => l.Name))} aren't downloaded yet ({VoiceModels.DescribeSize(missing)})."
            : null;
    }

    public async Task DownloadAsync(IReadOnlyList<VoiceLanguage> languages, IProgress<VoiceDownloadProgress> progress, CancellationToken cancel)
    {
        await Models.DownloadAsync(languages, progress, cancel);
        Log.Info($"Voice: models downloaded for {string.Join(",", languages.Select(l => l.Code))}");
    }

    public async Task RemoveModelsAsync()
    {
        if (_engine is { } engine)
        {
            await _worker.Run(engine.Unload);
        }
        await Task.Run(Models.RemoveAll);
        Log.Info("Voice: downloaded models removed");
    }

    /// <summary>
    /// Transcribes a voice message or other audio file in the languages chosen in Settings. Empty text when
    /// there's no speech in it. Runs alongside dictation on the same worker, so a long file holds a dictation
    /// back until it's done.
    /// </summary>
    /// <exception cref="AudioFileException">The file can't be read, or is too long.</exception>
    public async Task<VoiceResult> TranscribeFileAsync(string path, IProgress<double> progress, CancellationToken cancel)
    {
        var settings = Settings;
        var audio = await Task.Run(() => AudioFile.Read(path, cancel), cancel);
        _unloadTimer.Stop();
        try
        {
            _engine ??= new SpeechEngine(Models);
            var engine = _engine;
            var watch = Stopwatch.StartNew();
            var (text, language) = await _worker.Run(() => engine.TranscribeFile(audio, settings.Languages, progress.Report, cancel));
            Log.Info($"Voice: file of {audio.Length / (double)SpeechEngine.SampleRate:F1} s in {language?.Code ?? "?"}, " +
                     $"{text.Length} characters, {watch.Elapsed.TotalSeconds:F1} s");
            text = settings.Tidy(text, language, VoiceReplacements.Load(_store));
            return new VoiceResult(text, language);
        }
        finally
        {
            if (!_busy)
            {
                _unloadTimer.Start();
            }
        }
    }

    /// <summary>
    /// Handles a press of a voice hotkey or the voice mouse button. While listening in tap mode it finishes that recording (and returns null);
    /// otherwise it listens until the hotkey is let go (or pressed again), then returns what was said: null when
    /// cancelled or nothing was understood (the overlay says why).
    /// </summary>
    /// <param name="listening">What the voice bar says while you speak, e.g. "Listening for Telegram".</param>
    public async Task<VoiceResult?> TriggerPressedAsync(VoiceTrigger trigger, string listening = "Listening")
    {
        if (_busy)
        {
            if (_tapMode)
            {
                _stop?.TrySetResult(true);
            }
            return null;
        }
        _busy = true;
        _tapMode = false;
        _overlayGeneration++; // a problem still showing gives way to the new recording
        _unloadTimer.Stop();
        var lowering = Settings.QuietMedia ? _quietMedia.LowerAsync() : null;
        try
        {
            return await ListenAsync(trigger, listening);
        }
        finally
        {
            if (lowering is not null)
            {
                await lowering;
                await _quietMedia.RestoreAsync();
            }
            _busy = false;
            _unloadTimer.Start();
        }
    }

    private async Task<VoiceResult?> ListenAsync(VoiceTrigger trigger, string listening)
    {
        var overlay = _overlay ??= new VoiceOverlay();
        overlay.SetText(string.Empty, false); // nothing left over from the last time
        var settings = Settings;
        var pressed = Stopwatch.StartNew();
        _engine ??= new SpeechEngine(Models);
        var engine = _engine;

        // The microphone opens at once; audio waits in the worker's queue while the models load (~1 s the first time).
        Utterance? utterance = null;
        var started = _worker.Run(() => utterance = engine.Start(settings.Languages));
        using var mic = new Microphone();
        string liveText = string.Empty;
        var rightToLeft = settings.Languages.All(l => l.IsRightToLeft);
        void Push(float[] samples) => _worker.Post(() =>
        {
            if (utterance?.Push(samples) == true)
            {
                liveText = utterance.Text;
                rightToLeft = utterance.Language?.IsRightToLeft ?? rightToLeft;
            }
        });
        var testAudio = TestAudio();
        mic.Samples += samples =>
        {
            if (testAudio is null)
            {
                Push(samples);
            }
        };
        try
        {
            mic.Start();
        }
        catch (Exception ex) when (ex is NAudio.MmException or InvalidOperationException)
        {
            Log.Error("Voice: couldn't open the microphone", ex);
            _worker.Post(() => utterance?.Dispose());
            ShowProblem(overlay, Microphone.Exists
                ? "Windows didn't let SnapDo use the microphone. Check Settings → Privacy → Microphone."
                : "No microphone found.");
            return null;
        }
        if (testAudio is not null)
        {
            for (var i = 0; i < testAudio.Length; i += 800)
            {
                Push(testAudio[i..Math.Min(i + 800, testAudio.Length)]);
            }
        }
        // Watch the keys from the start: a tap or a release counts even while the models are still loading.
        var ready = false;
        _stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = _stop;
        var shownText = string.Empty;
        string ListeningHint() => _tapMode
            ? $"{listening}… press {trigger.Name} again to finish · Esc cancels"
            : $"{listening}… let go of {trigger.Name} to finish · Esc cancels";
        // Esc belongs to SnapDo while you speak, so it doesn't also close the chat or dialog you're typing into.
        // If another app holds Esc as a hotkey, the key check below still sees it.
        using var escape = TryRegisterEscape(() => stop.TrySetResult(false));
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
        timer.Tick += (_, _) =>
        {
            if (ready)
            {
                overlay.SetLevel(mic.Level);
                if (liveText != shownText)
                {
                    shownText = liveText;
                    overlay.SetText(shownText, rightToLeft);
                }
            }
            if (!_tapMode && !trigger.IsHeld())
            {
                if (pressed.Elapsed < TapThreshold)
                {
                    _tapMode = true;
                    if (ready)
                    {
                        overlay.ShowListening(ListeningHint());
                    }
                }
                else
                {
                    stop.TrySetResult(true);
                }
            }
            if (IsKeyDown(VK_ESCAPE))
            {
                stop.TrySetResult(false);
            }
            if (pressed.Elapsed > MaxLength)
            {
                stop.TrySetResult(true);
            }
        };
        timer.Start();

        if (!engine.IsLoaded)
        {
            overlay.ShowWorking("Getting ready… you can start speaking");
        }
        try
        {
            await started;
        }
        catch (Exception ex) when (ex is VoiceModelException or DllNotFoundException or BadImageFormatException)
        {
            timer.Stop();
            Log.Error("Voice: couldn't start", ex);
            await mic.StopAsync();
            ShowProblem(overlay, ex.Message);
            return null;
        }
        ready = true;
        if (!stop.Task.IsCompleted)
        {
            overlay.ShowListening(ListeningHint());
        }

        var finish = await stop.Task;
        timer.Stop();
        await mic.StopAsync(); // the last blocks are queued on the worker before this returns
        if (mic.Error is { } micError)
        {
            Log.Error("Voice: recording stopped with an error", micError);
        }
        if (!finish)
        {
            _worker.Post(utterance!.Dispose);
            overlay.Hide();
            Log.Info("Voice: cancelled");
            return null;
        }

        overlay.ShowWorking("Writing it down…");
        string text;
        try
        {
            text = await _worker.Run(utterance!.Finish);
        }
        catch (Exception ex) when (ex is VoiceModelException)
        {
            Log.Error("Voice: recognition failed", ex);
            ShowProblem(overlay, ex.Message);
            return null;
        }
        Log.Info($"Voice: {utterance!.Seconds:F1} s in {utterance.Language?.Code ?? "?"}, {text.Length} characters");
        text = settings.Tidy(text, utterance.Language, VoiceReplacements.Load(_store));

        if (text.Length == 0)
        {
            ShowProblem(overlay, mic.Peak == 0
                ? "No sound from the microphone. Check that it's on, and Settings → Privacy → Microphone."
                : "Didn't catch that. Hold the hotkey while you speak.");
            return null;
        }
        overlay.Hide();
        Recent.Add(text);
        return new VoiceResult(text, utterance.Language);
    }

    /// <summary>
    /// For end-to-end tests only: with a scratch data folder (SNAPDO_DATA_DIR) and SNAPDO_VOICE_TEST_AUDIO naming
    /// a file of 16 kHz mono float samples, that file is heard instead of the microphone.
    /// </summary>
    private static float[]? TestAudio()
    {
        if (Environment.GetEnvironmentVariable("SNAPDO_DATA_DIR") is not { Length: > 0 }
            || Environment.GetEnvironmentVariable("SNAPDO_VOICE_TEST_AUDIO") is not { Length: > 0 } path
            || !System.IO.File.Exists(path))
        {
            return null;
        }
        var bytes = System.IO.File.ReadAllBytes(path);
        var samples = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 4);
        return samples;
    }

        private static GlobalHotkey? TryRegisterEscape(Action pressed)
    {
        try
        {
            var hotkey = new GlobalHotkey(0, VK_ESCAPE, "Esc");
            hotkey.Pressed += (_, _) => pressed();
            return hotkey;
        }
        catch (InvalidOperationException ex)
        {
            Log.Info($"Voice: Esc isn't free as a hotkey ({ex.Message})");
            return null;
        }
    }

    private int _overlayGeneration;

    /// <summary>Shows a problem for a few seconds without blocking the next press of the hotkey.</summary>
    private void ShowProblem(VoiceOverlay overlay, string message)
    {
        overlay.ShowProblem(message);
        var generation = ++_overlayGeneration;
        _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ =>
        {
            if (generation == _overlayGeneration && !_busy)
            {
                overlay.Hide();
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public void Dispose()
    {
        _stop?.TrySetResult(false);
        _quietMedia.RestoreAsync().Wait(TimeSpan.FromSeconds(2)); // never leave other apps turned down
        if (_engine is { } engine)
        {
            _worker.Post(engine.Dispose);
        }
        _worker.Dispose();
        _http.Dispose();
        _overlay?.Close();
    }
}
