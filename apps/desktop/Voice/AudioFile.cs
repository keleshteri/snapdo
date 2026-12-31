using System.IO;
using Concentus;
using Concentus.Oggfile;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using SnapDo.Core.Voice;

namespace SnapDo.App.Voice;

/// <summary>
/// Reads a voice message or another audio file as 16 kHz mono samples, the way the recognizer wants them.
/// Telegram and WhatsApp voice messages (Ogg Opus) are decoded by Concentus; MP3, M4A, WAV, WMA, FLAC and
/// the sound of MP4 videos by Windows' own decoders (Media Foundation).
/// </summary>
internal static class AudioFile
{
    public static readonly TimeSpan MaxLength = TimeSpan.FromMinutes(30);

    public static readonly string[] Extensions = [".ogg", ".oga", ".opus", ".mp3", ".m4a", ".aac", ".wav", ".wma", ".flac", ".mp4"];

    /// <summary>For the open dialog.</summary>
    public static string DialogFilter =>
        $"Voice messages and audio ({string.Join(", ", Extensions.Select(e => "*" + e))})|{string.Join(";", Extensions.Select(e => "*" + e))}|All files (*.*)|*.*";

    public static bool IsAudio(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <exception cref="AudioFileException">The file can't be read, or is longer than <see cref="MaxLength"/>.</exception>
    public static float[] Read(string path, CancellationToken cancel = default)
    {
        try
        {
            return IsOgg(path) && ReadOpus(path, cancel) is { } opus ? opus : ReadWithWindows(path, cancel);
        }
        catch (Exception ex) when (ex is not (AudioFileException or OperationCanceledException))
        {
            throw new AudioFileException($"SnapDo can't read {Path.GetFileName(path)} as audio. ({ex.Message})", ex);
        }
    }

    private static bool IsOgg(string path)
    {
        using var file = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        return file.Read(magic) == 4 && magic.SequenceEqual("OggS"u8);
    }

    /// <summary>Null if the Ogg file isn't Opus (say, Vorbis): then Windows gets a try.</summary>
    private static float[]? ReadOpus(string path, CancellationToken cancel)
    {
        const int rate = 48000; // Opus always decodes at 48 kHz; a mono decoder mixes stereo down
        using var file = File.OpenRead(path);
        var reader = new OpusOggReadStream(OpusCodecFactory.CreateDecoder(rate, 1), file);
        var samples = new List<float>();
        var max = (long)(MaxLength.TotalSeconds * rate);
        while (reader.HasNextPacket)
        {
            cancel.ThrowIfCancellationRequested();
            var packet = reader.DecodeNextPacket();
            if (packet is null)
            {
                if (reader.LastError is { Length: > 0 } && samples.Count == 0)
                {
                    return null;
                }
                continue;
            }
            foreach (var s in packet)
            {
                samples.Add(s / 32768f);
            }
            if (samples.Count > max)
            {
                throw TooLong(path);
            }
        }
        return samples.Count == 0 ? null : Resample(new ArraySampleProvider(samples.ToArray(), rate), cancel, path);
    }

    private static float[] ReadWithWindows(string path, CancellationToken cancel)
    {
        using var reader = new MediaFoundationReader(path);
        if (reader.TotalTime > MaxLength + TimeSpan.FromSeconds(1))
        {
            throw TooLong(path);
        }
        ISampleProvider samples = reader.ToSampleProvider();
        samples = samples.WaveFormat.Channels switch
        {
            1 => samples,
            2 => new StereoToMonoSampleProvider(samples),
            _ => new DownmixSampleProvider(samples),
        };
        return Resample(samples, cancel, path);
    }

    private static float[] Resample(ISampleProvider source, CancellationToken cancel, string path)
    {
        var resampled = source.WaveFormat.SampleRate == SpeechEngine.SampleRate
            ? source
            : new WdlResamplingSampleProvider(source, SpeechEngine.SampleRate);
        var result = new List<float>();
        var buffer = new float[SpeechEngine.SampleRate];
        var max = (long)(MaxLength.TotalSeconds * SpeechEngine.SampleRate);
        for (int read; (read = resampled.Read(buffer, 0, buffer.Length)) > 0;)
        {
            cancel.ThrowIfCancellationRequested();
            result.AddRange(buffer.AsSpan(0, read));
            if (result.Count > max)
            {
                throw TooLong(path);
            }
        }
        return result.ToArray();
    }

    private static AudioFileException TooLong(string path) =>
        new($"{Path.GetFileName(path)} is longer than {MaxLength.TotalMinutes:0} minutes. SnapDo transcribes up to {MaxLength.TotalMinutes:0} minutes at a time.");

    /// <summary>Samples already in memory.</summary>
    private sealed class ArraySampleProvider(float[] samples, int rate) : ISampleProvider
    {
        private int _position;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);

        public int Read(float[] buffer, int offset, int count)
        {
            var n = Math.Min(count, samples.Length - _position);
            Array.Copy(samples, _position, buffer, offset, n);
            _position += n;
            return n;
        }
    }

    /// <summary>Averages any number of channels down to one.</summary>
    private sealed class DownmixSampleProvider(ISampleProvider source) : ISampleProvider
    {
        private readonly int _channels = source.WaveFormat.Channels;
        private float[] _buffer = [];

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);

        public int Read(float[] buffer, int offset, int count)
        {
            if (_buffer.Length < count * _channels)
            {
                _buffer = new float[count * _channels];
            }
            var frames = source.Read(_buffer, 0, count * _channels) / _channels;
            for (var f = 0; f < frames; f++)
            {
                var sum = 0f;
                for (var c = 0; c < _channels; c++)
                {
                    sum += _buffer[f * _channels + c];
                }
                buffer[offset + f] = sum / _channels;
            }
            return frames;
        }
    }
}

internal sealed class AudioFileException(string message, Exception? inner = null) : Exception(message, inner);
