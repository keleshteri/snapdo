using NAudio.Wave;

namespace SnapDo.App.Voice;

/// <summary>
/// Records the default microphone as 16 kHz mono (Windows converts from the device's own format).
/// <see cref="Samples"/> is raised on a recording thread, every 50 ms.
/// </summary>
internal sealed class Microphone : IDisposable
{
    private readonly WaveInEvent _wave;
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Microphone()
    {
        // -1: the "sound mapper", Windows' default recording device.
        _wave = new WaveInEvent { DeviceNumber = -1, WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 50 };
        _wave.DataAvailable += OnData;
        _wave.RecordingStopped += (_, e) =>
        {
            Error = e.Exception;
            _stopped.TrySetResult();
        };
    }

    /// <summary>A block of samples (-1..1).</summary>
    public event Action<float[]>? Samples;

    /// <summary>Loudness of the latest block, 0..1 (for the level meter).</summary>
    public float Level { get; private set; }

    /// <summary>The loudest sample so far; exactly 0 means Windows gave SnapDo silence (microphone blocked).</summary>
    public float Peak { get; private set; }

    public Exception? Error { get; private set; }

    /// <summary>True if there is any recording device.</summary>
    public static bool Exists => WaveInEvent.DeviceCount > 0;

    /// <exception cref="NAudio.MmException">No microphone, or Windows refused it.</exception>
    public void Start() => _wave.StartRecording();

    /// <summary>Stops and waits until the last recorded block has been delivered.</summary>
    public Task StopAsync()
    {
        _wave.StopRecording();
        return _stopped.Task;
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        var samples = new float[e.BytesRecorded / 2];
        float peak = 0;
        double sum = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var s = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
            samples[i] = s;
            peak = Math.Max(peak, Math.Abs(s));
            sum += s * s;
        }
        if (samples.Length > 0)
        {
            // RMS on a rough log scale: quiet speech still moves the meter.
            var rms = Math.Sqrt(sum / samples.Length);
            Level = (float)Math.Clamp((20 * Math.Log10(rms + 1e-9) + 55) / 45, 0, 1);
            Peak = Math.Max(Peak, peak);
        }
        Samples?.Invoke(samples);
    }

    public void Dispose() => _wave.Dispose();
}
