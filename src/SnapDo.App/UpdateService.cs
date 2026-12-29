using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using SnapDo.Core;
using SnapDo.Core.Updates;

namespace SnapDo.App;

/// <summary>
/// Checks GitHub for a newer SnapDo shortly after start and then once a day, and installs it on request.
/// Lives on the UI thread.
/// </summary>
public sealed class UpdateService : IDisposable
{
    public const string AutoCheckKey = "updates.auto_check";
    public const string SkippedVersionKey = "updates.skipped_version";

    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    private readonly TaskStore _store;
    private readonly UpdateChecker _checker = new(AppInfo.Version);
    private readonly DispatcherTimer _timer = new() { Interval = FirstCheckDelay };
    private bool _checking;

    public UpdateService(TaskStore store)
    {
        _store = store;
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = Interval;
            if (AutoCheckEnabled)
            {
                await CheckAsync(userAsked: false);
            }
        };
    }

    public bool AutoCheckEnabled
    {
        get => _store.GetSetting(AutoCheckKey) != "0";
        set => _store.SetSetting(AutoCheckKey, value ? null : "0");
    }

    /// <summary>The newer version found by the last check, or null.</summary>
    public UpdateInfo? Available { get; private set; }

    /// <summary>Raised when a check finds a version the user hasn't skipped (only on automatic checks).</summary>
    public event EventHandler<UpdateInfo>? UpdateFound;

    /// <summary>Raised whenever <see cref="Available"/> changes.</summary>
    public event EventHandler? AvailableChanged;

    /// <summary>
    /// The exe that would be replaced: a published single-file SnapDo.exe. Null when running from a
    /// development build (bin\Debug with loose DLLs), where updating in place makes no sense.
    /// </summary>
    public static string? InstalledExe
    {
        get
        {
            var exe = Environment.ProcessPath;
            if (exe is null || !Path.GetFileName(exe).Equals("SnapDo.exe", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "SnapDo.dll")) ? null : exe;
        }
    }

    public void Start()
    {
        if (InstalledExe is { } exe)
        {
            UpdateInstaller.CleanUp(exe);
        }
        _timer.Start();
    }

    /// <param name="userAsked">From "Check for updates": a skipped version is offered again, and no event is raised.</param>
    /// <returns>The newer version, or null if this is the latest.</returns>
    /// <exception cref="UpdateException">Only when <paramref name="userAsked"/>; automatic checks just log failures.</exception>
    public async Task<UpdateInfo?> CheckAsync(bool userAsked)
    {
        if (_checking)
        {
            return Available;
        }
        _checking = true;
        try
        {
            var found = await _checker.CheckAsync(UpdateChecker.CurrentRuntime);
            SetAvailable(found);
            if (found is not null)
            {
                Log.Info($"Update available: {found.Version}");
                if (!userAsked && _store.GetSetting(SkippedVersionKey) != found.Version)
                {
                    UpdateFound?.Invoke(this, found);
                }
            }
            return found;
        }
        catch (UpdateException ex) when (!userAsked)
        {
            Log.Error("Update check failed", ex);
            return null;
        }
        finally
        {
            _checking = false;
        }
    }

    public void Skip(UpdateInfo update) => _store.SetSetting(SkippedVersionKey, update.Version);

    /// <summary>
    /// Downloads, verifies and swaps in the new exe. When this returns, the next start of
    /// SnapDo.exe runs the new version; the caller restarts the app.
    /// </summary>
    /// <exception cref="UpdateException">Nothing was changed; the message says why.</exception>
    public async Task<string> InstallAsync(UpdateInfo update, IProgress<double> progress, CancellationToken ct)
    {
        var exe = InstalledExe ?? throw new UpdateException("This is a development build, so it can't update itself.");
        if (!UpdateInstaller.CanReplace(exe))
        {
            throw new UpdateException(
                $"SnapDo can't write to {Path.GetDirectoryName(exe)}. Download the new version from the release page instead.");
        }

        var workDir = Path.Combine(Path.GetTempPath(), "SnapDo-update", update.Version);
        var newExe = await _checker.DownloadAsync(update, workDir, progress, ct);
        UpdateInstaller.Replace(exe, newExe);
        RecordInstalledVersion(exe, update.Version);
        Log.Info($"Installed {update.Version}; restarting");
        TryDelete(workDir);
        return exe;
    }

    /// <summary>If this copy came from the installer, Settings > Apps shows the new version too.</summary>
    private static void RecordInstalledVersion(string exe, string version)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InstalledCopy.UninstallKeyPath, writable: true);
            if (key is null || !InstalledCopy.IsThisCopy(key.GetValue("InstallLocation") as string, exe))
            {
                return; // A copy run from a folder of its own.
            }
            key.SetValue("DisplayVersion", version, RegistryValueKind.String);
            if (AppVersion.TryParse(version, out var parsed) && parsed.Split('.', '-') is [var major, var minor, ..]
                && int.TryParse(major, out var ma) && int.TryParse(minor, out var mi))
            {
                key.SetValue("VersionMajor", ma, RegistryValueKind.DWord);
                key.SetValue("VersionMinor", mi, RegistryValueKind.DWord);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Error("Couldn't update the version shown in Settings > Apps", ex);
        }
    }

    public static void OpenReleasePage(UpdateInfo update) =>
        Process.Start(new ProcessStartInfo(update.PageUrl) { UseShellExecute = true });

    private void SetAvailable(UpdateInfo? update)
    {
        if (update?.Version == Available?.Version)
        {
            return;
        }
        Available = update;
        AvailableChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void TryDelete(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left in %Temp%; harmless.
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _checker.Dispose();
    }
}
