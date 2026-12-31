using static SnapDo.Core.Voice.TinyAsrNative;

namespace SnapDo.Core.Voice;

/// <summary>
/// On-device speech recognition with tinyasr: loads the recognizers it needs (and keeps them until
/// <see cref="Unload"/>), picks the spoken language with tinylid, and runs one <see cref="Utterance"/> at a time.
/// Not thread-safe: make every call from one thread or under one lock.
/// </summary>
public sealed unsafe class SpeechEngine(VoiceModels files) : IDisposable
{
    public const int SampleRate = 16000;

    private readonly Dictionary<string, nint> _recognizers = [];
    private nint _languageId;

    /// <summary>How many threads one recognition may use: half the logical cores, 1 to 4.</summary>
    public static uint Threads { get; } = (uint)Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// <summary>Starts recognizing speech in one of these languages.</summary>
    /// <exception cref="VoiceModelException">A model is missing or couldn't be loaded.</exception>
    public Utterance Start(IReadOnlyList<VoiceLanguage> languages)
    {
        if (languages.Count == 0)
        {
            throw new ArgumentException("Choose at least one language.", nameof(languages));
        }
        return new Utterance(this, languages);
    }

    internal nint Recognizer(VoiceLanguage language)
    {
        if (_recognizers.TryGetValue(language.Pack, out var recognizer))
        {
            return recognizer;
        }
        var file = VoiceModels.Packs[language.Pack];
        RequireInstalled(file);
        RequireInstalled(VoiceModels.Vad);
        var err = stackalloc byte[512];
        recognizer = tinyasr_load_file(files.PathOf(file), files.PathOf(VoiceModels.Vad), err, 512);
        if (recognizer == 0)
        {
            throw new VoiceModelException($"Couldn't load the {language.Name} speech model: {Utf8(err)}");
        }
        tinyasr_set_threads(recognizer, Threads);
        _recognizers[language.Pack] = recognizer;
        Log.Info($"Voice: loaded the {language.Pack} model");
        return recognizer;
    }

    internal nint LanguageId()
    {
        if (_languageId != 0)
        {
            return _languageId;
        }
        RequireInstalled(VoiceModels.LanguageId);
        var bytes = File.ReadAllBytes(files.PathOf(VoiceModels.LanguageId));
        var vad = File.ReadAllBytes(files.PathOf(VoiceModels.Vad));
        nint lid;
        fixed (byte* p = bytes)
        {
            lid = tinylid_load(p, (nuint)bytes.Length);
        }
        if (lid == 0)
        {
            throw new VoiceModelException("Couldn't load the language detection model.");
        }
        fixed (byte* p = vad)
        {
            tinylid_set_vad(lid, p, (nuint)vad.Length); // listen only to the speech, not the silence around it
        }
        return _languageId = lid;
    }

    private void RequireInstalled(VoiceModelFile file)
    {
        if (!files.IsInstalled(file))
        {
            throw new VoiceModelException($"The voice model {file.Name} isn't downloaded yet.");
        }
    }

    /// <summary>
    /// Which of the languages is spoken: null when there is no speech in the audio yet.
    /// Uses up to the first 30 seconds.
    /// </summary>
    internal (VoiceLanguage Language, float Probability)? Detect(ReadOnlySpan<float> audio, IReadOnlyList<VoiceLanguage> languages)
    {
        var lid = LanguageId();
        var lang = stackalloc byte[32];
        float p;
        int found;
        fixed (float* a = audio)
        {
            found = tinylid_detect(lid, a, (nuint)audio.Length, string.Join(",", languages.Select(l => l.Code)), lang, 32, &p);
        }
        return found == 1 && VoiceLanguage.Find(Utf8(lang)) is { } language ? (language, p) : null;
    }

    /// <summary>
    /// A whole recording, such as a voice message: works out the language (from the first 30 seconds) when there
    /// is more than one, then transcribes it all. Empty text when there is no speech.
    /// </summary>
    /// <param name="progress">Share done, 0 to 1, reported about once per second of audio.</param>
    public (string Text, VoiceLanguage? Language) TranscribeFile(float[] audio, IReadOnlyList<VoiceLanguage> languages,
        Action<double>? progress = null, CancellationToken cancel = default)
    {
        var language = languages[0];
        if (languages.Count > 1)
        {
            if (Detect(audio, languages) is not { } guess)
            {
                return (string.Empty, null);
            }
            language = guess.Language;
        }
        return (TranscribeAll(audio, language, progress, cancel), language);
    }

    /// <summary>Full-context transcription of finished audio (used when the language changes at the end, and for files).</summary>
    internal string TranscribeAll(ReadOnlySpan<float> audio, VoiceLanguage language, Action<double>? progress = null, CancellationToken cancel = default)
    {
        var err = stackalloc byte[512];
        var file = tinyasr_file_new(Recognizer(language), language.Code, 0, err, 512);
        if (file == 0)
        {
            throw new VoiceModelException($"Couldn't start recognizing {language.Name}: {Utf8(err)}");
        }
        try
        {
            var transcript = new Transcript();
            fixed (float* a = audio)
            {
                for (var i = 0; i < audio.Length; i += SampleRate)
                {
                    cancel.ThrowIfCancellationRequested();
                    progress?.Invoke((double)i / audio.Length);
                    tinyasr_file_push(file, a + i, (nuint)Math.Min(SampleRate, audio.Length - i));
                    for (string? json; (json = Utf8(tinyasr_file_next(file))) != null;)
                    {
                        transcript.ApplyFilePieces(json);
                    }
                }
            }
            tinyasr_file_finish(file);
            for (string? json; (json = Utf8(tinyasr_file_next(file))) != null;)
            {
                transcript.ApplyFilePieces(json);
            }
            return transcript.Committed;
        }
        finally
        {
            tinyasr_file_free(file);
        }
    }

    /// <summary>True while any model is in memory (~55 MB per recognizer).</summary>
    public bool IsLoaded => _recognizers.Count > 0 || _languageId != 0;

    /// <summary>Frees the models; they load again on the next use.</summary>
    public void Unload()
    {
        foreach (var recognizer in _recognizers.Values)
        {
            tinyasr_free(recognizer);
        }
        _recognizers.Clear();
        if (_languageId != 0)
        {
            tinylid_free(_languageId);
            _languageId = 0;
        }
    }

    public void Dispose() => Unload();
}

/// <summary>
/// One recognition, from the moment the hotkey goes down until <see cref="Finish"/>. Push audio as it is recorded;
/// <see cref="Text"/> grows while you speak. With several languages the recognizer starts once tinylid is sure which
/// one is spoken (usually after 1–2 s), and the language is checked again on the whole recording at the end.
/// </summary>
public sealed unsafe class Utterance : IDisposable
{
    /// <summary>Audio tinylid needs before its first guess, then between guesses.</summary>
    private const int FirstGuessSamples = SpeechEngine.SampleRate * 3 / 2;
    private const int GuessStepSamples = SpeechEngine.SampleRate / 2;
    /// <summary>A guess this sure starts the recognizer; after 4 s of audio any guess does.</summary>
    private const float SureEnough = 0.7f;
    private const int GuessAnywaySamples = SpeechEngine.SampleRate * 4;
    /// <summary>Long recordings keep only the start for the final language check (tinylid hears 30 s).</summary>
    private const int MaxKeptSamples = SpeechEngine.SampleRate * 60 * 5;

    private readonly SpeechEngine _engine;
    private readonly IReadOnlyList<VoiceLanguage> _languages;
    private readonly List<float> _audio = [];
    private readonly Transcript _transcript = new();
    private nint _session;
    private int _nextGuessAt = FirstGuessSamples;
    private bool _finished;

    internal Utterance(SpeechEngine engine, IReadOnlyList<VoiceLanguage> languages)
    {
        _engine = engine;
        _languages = languages;
        if (languages.Count == 1)
        {
            StartSession(languages[0]);
        }
        else
        {
            engine.LanguageId(); // load it now, not in the middle of speaking
            foreach (var l in languages)
            {
                engine.Recognizer(l);
            }
        }
    }

    /// <summary>The language being recognized, once known.</summary>
    public VoiceLanguage? Language { get; private set; }

    /// <summary>What has been recognized so far (final and not yet final words).</summary>
    public string Text => _transcript.Live;

    /// <summary>Seconds of audio received.</summary>
    public double Seconds => _received / (double)SpeechEngine.SampleRate;

    private long _received;

    /// <summary>Adds recorded audio (16 kHz mono, -1..1). Returns true if <see cref="Text"/> changed.</summary>
    public bool Push(ReadOnlySpan<float> pcm)
    {
        ObjectDisposedException.ThrowIf(_finished, this);
        _received += pcm.Length;
        if (_audio.Count < MaxKeptSamples)
        {
            _audio.AddRange(pcm[..Math.Min(pcm.Length, MaxKeptSamples - _audio.Count)]);
        }

        if (_session == 0)
        {
            if (_audio.Count < _nextGuessAt)
            {
                return false;
            }
            _nextGuessAt = _audio.Count + GuessStepSamples;
            var guess = _engine.Detect(_audio.ToArray(), _languages);
            if (guess is not { } g || (g.Probability < SureEnough && _audio.Count < GuessAnywaySamples))
            {
                return false;
            }
            StartSession(g.Language);
            return PushToSession(_audio.ToArray());
        }
        return PushToSession(pcm);
    }

    private void StartSession(VoiceLanguage language)
    {
        var err = stackalloc byte[512];
        _session = TinyAsrNative.tinyasr_session_new(_engine.Recognizer(language), language.Code, 0, 0, 0, err, 512);
        if (_session == 0)
        {
            throw new VoiceModelException($"Couldn't start recognizing {language.Name}: {TinyAsrNative.Utf8(err)}");
        }
        Language = language;
    }

    private bool PushToSession(ReadOnlySpan<float> pcm)
    {
        fixed (float* a = pcm)
        {
            return _transcript.Apply(TinyAsrNative.Utf8(TinyAsrNative.tinyasr_session_push(_session, a, (nuint)pcm.Length)));
        }
    }

    /// <summary>Stops listening and returns the final text (empty when nothing was said).</summary>
    public string Finish()
    {
        ObjectDisposedException.ThrowIf(_finished, this);
        _finished = true;
        try
        {
            if (_languages.Count > 1)
            {
                // The whole recording says more than its first seconds did.
                var audio = _audio.ToArray();
                var guess = _engine.Detect(audio, _languages);
                if (guess is null)
                {
                    return string.Empty; // no speech at all
                }
                if (guess.Value.Language != Language)
                {
                    Log.Info($"Voice: language is {guess.Value.Language.Code} (p={guess.Value.Probability:F2}), not {Language?.Code ?? "unknown"}");
                    Language = guess.Value.Language;
                    return _engine.TranscribeAll(audio, guess.Value.Language);
                }
            }
            _transcript.Apply(TinyAsrNative.Utf8(TinyAsrNative.tinyasr_session_finish(_session)));
            return _transcript.Committed;
        }
        finally
        {
            Free();
        }
    }

    private void Free()
    {
        if (_session != 0)
        {
            TinyAsrNative.tinyasr_session_free(_session);
            _session = 0;
        }
    }

    public void Dispose()
    {
        _finished = true;
        Free();
    }
}
