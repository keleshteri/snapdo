using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using SnapDo.Core;

namespace SnapDo.App.Voice;

/// <summary>
/// Turns other apps' sound (music, videos) down while you speak, and back up afterwards, through each app's
/// own volume in the Windows mixer. Call apps are left alone, so a call isn't muted while you dictate.
/// </summary>
internal sealed class QuietMedia
{
    /// <summary>The share of their volume apps keep while you speak.</summary>
    private const float Level = 0.2f;

    private static readonly HashSet<string> CallApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "ms-teams", "Teams", "Zoom", "Discord", "Skype", "slack", "Telegram", "WhatsApp", "Signal", "Webex", "CiscoCollabHost",
    };

    private readonly List<(AudioSessionControl Session, float Volume, float Lowered)> _lowered = [];

    /// <summary>Turns the other apps down; runs on a worker thread (Windows' audio objects don't need the UI thread).</summary>
    public Task LowerAsync() => Task.Run(() =>
    {
        lock (_lowered)
        {
            try
            {
                using var devices = new MMDeviceEnumerator();
                var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var manager = device.AudioSessionManager;
                manager.RefreshSessions();
                var sessions = manager.Sessions;
                for (var i = 0; i < sessions.Count; i++)
                {
                    var session = sessions[i];
                    if (session.IsSystemSoundsSession || session.State != AudioSessionState.AudioSessionStateActive
                        || session.GetProcessID == Environment.ProcessId || IsCallApp(session.GetProcessID))
                    {
                        continue;
                    }
                    var volume = session.SimpleAudioVolume.Volume;
                    var lowered = volume * Level;
                    session.SimpleAudioVolume.Volume = lowered;
                    _lowered.Add((session, volume, lowered));
                }
                if (_lowered.Count > 0)
                {
                    Log.Info($"Voice: turned {_lowered.Count} app(s) down while listening");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Voice: couldn't turn other apps down", ex);
            }
        }
    });

    /// <summary>Puts the volumes back, except where you changed one yourself meanwhile.</summary>
    public Task RestoreAsync() => Task.Run(() =>
    {
        lock (_lowered)
        {
            foreach (var (session, volume, lowered) in _lowered)
            {
                try
                {
                    if (Math.Abs(session.SimpleAudioVolume.Volume - lowered) < 0.01f)
                    {
                        session.SimpleAudioVolume.Volume = volume;
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Voice: couldn't turn an app back up", ex); // it probably closed
                }
            }
            _lowered.Clear();
        }
    });

    private static bool IsCallApp(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return CallApps.Contains(process.ProcessName);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
