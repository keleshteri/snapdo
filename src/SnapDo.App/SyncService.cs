using System.Windows.Threading;
using SnapDo.Core;
using SnapDo.Core.Sync;
using SnapDo.Core.Sync.Todoist;

namespace SnapDo.App;

/// <summary>
/// Runs Todoist sync in the background: a few seconds after each local change,
/// every 5 minutes, and on "Sync now". Lives on the UI thread; network calls are async.
/// </summary>
public sealed class SyncService : IDisposable
{
    public const string ProjectIdKey = "todoist.project_id";
    public const string ProjectNameKey = "todoist.project_name";
    public const string UserIdKey = "todoist.user_id";
    public const string UserNameKey = "todoist.user_name";
    public const string SourceLabelsKey = "todoist.source_labels";
    public const string ImportKey = "todoist.import";

    /// <summary>Source labels in Todoist are on unless the user turned them off.</summary>
    public static bool SourceLabelsEnabled(TaskStore store) => store.GetSetting(SourceLabelsKey) != "0";

    /// <summary>Bringing new Todoist tasks into SnapDo is on unless the user turned it off.</summary>
    public static bool ImportEnabled(TaskStore store) => store.GetSetting(ImportKey) != "0";

    /// <summary>When Todoist says to slow down without saying how long.</summary>
    private static readonly TimeSpan DefaultRateLimitPause = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(3);

    private readonly TaskStore _store;
    private readonly TokenStore _tokens;
    private readonly DispatcherTimer _intervalTimer = new() { Interval = Interval };
    private readonly DispatcherTimer _debounceTimer = new() { Interval = Debounce };
    private TodoistClient? _client;
    private SyncEngine? _engine;
    private bool _running;
    private bool _again;
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

    public SyncService(TaskStore store, TokenStore tokens)
    {
        _store = store;
        _tokens = tokens;
        _intervalTimer.Tick += async (_, _) => await SyncNowAsync();
        _debounceTimer.Tick += async (_, _) =>
        {
            _debounceTimer.Stop();
            await SyncNowAsync();
        };
    }

    public bool IsConnected => _engine is not null;

    public string Status { get; private set; } = "Todoist: not connected";

    /// <summary>Status text changed (always raised on the UI thread).</summary>
    public event EventHandler? StatusChanged;

    /// <summary>A sync changed local tasks (e.g. completed in Todoist), so lists should refresh.</summary>
    public event EventHandler? TasksChanged;

    /// <summary>(Re)reads the token and project and starts or stops syncing.</summary>
    public void Reconfigure()
    {
        _intervalTimer.Stop();
        _debounceTimer.Stop();
        _client?.Dispose();
        _client = null;
        _engine = null;

        var token = _tokens.Load();
        if (token is null)
        {
            SetStatus("Todoist: not connected");
            return;
        }

        _client = new TodoistClient(token, _store.GetSetting(ProjectIdKey), addSourceLabel: SourceLabelsEnabled(_store));
        _engine = new SyncEngine(_store, _client, new SyncOptions(ImportNew: ImportEnabled(_store)));
        _pausedUntil = DateTimeOffset.MinValue;
        _intervalTimer.Start();
        SetStatus($"Todoist: connected{ProjectSuffix()}");
        RequestSync(immediate: true);
    }

    /// <summary>Asks for a sync soon. Several quick changes are batched into one run.</summary>
    public void RequestSync(bool immediate = false)
    {
        if (!IsConnected)
        {
            return;
        }
        _debounceTimer.Stop();
        var wait = _pausedUntil - DateTimeOffset.UtcNow;
        _debounceTimer.Interval = wait > TimeSpan.Zero ? wait : immediate ? TimeSpan.FromMilliseconds(200) : Debounce;
        _debounceTimer.Start();
    }

    /// <param name="userAsked">"Sync now" was clicked: run even while waiting out a rate limit.</param>
    public async Task SyncNowAsync(bool userAsked = false)
    {
        if (_engine is null)
        {
            return;
        }
        if (!userAsked && DateTimeOffset.UtcNow < _pausedUntil)
        {
            return; // Todoist asked us to wait; the debounce timer runs when the pause ends.
        }
        if (_running)
        {
            _again = true;
            return;
        }

        _running = true;
        try
        {
            do
            {
                _again = false;
                SetStatus("Todoist: syncing…");
                var result = await _engine.RunOnceAsync();
                Report(result);
                if (result.ChangedLocalTasks || result.Created > 0 || result.Deleted > 0 || result.TaskErrors > 0)
                {
                    TasksChanged?.Invoke(this, EventArgs.Empty);
                }
                if (result.Stopped?.Failure == SyncFailure.Unauthorized)
                {
                    _intervalTimer.Stop(); // Wait for the user to reconnect.
                    break;
                }
                if (result.Stopped is { Failure: SyncFailure.RateLimited } limited)
                {
                    var pause = limited.RetryAfter ?? DefaultRateLimitPause;
                    _pausedUntil = DateTimeOffset.UtcNow + pause;
                    Log.Info($"Todoist rate limit: waiting {pause.TotalSeconds:0} s");
                    RequestSync();
                    break;
                }
            }
            while (_again);
        }
        catch (Exception ex)
        {
            Log.Error("Sync failed unexpectedly", ex);
            SetStatus("Todoist: sync failed (see snapdo.log)");
        }
        finally
        {
            _running = false;
        }
    }

    private void Report(SyncResult result)
    {
        if (result.Stopped is { } stopped)
        {
            SetStatus($"Todoist: {stopped.Message}");
        }
        else if (result.TaskErrors > 0)
        {
            SetStatus($"Todoist: {result.TaskErrors} task(s) couldn't sync. Hover the ⚠ in the list for details.");
        }
        else
        {
            SetStatus($"Todoist: synced at {DateTime.Now:t}{ProjectSuffix()}");
        }
    }

    private string ProjectSuffix() =>
        _store.GetSetting(ProjectNameKey) is { Length: > 0 } name ? $" · {name}" : " · Inbox";

    private void SetStatus(string status)
    {
        Status = status;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _intervalTimer.Stop();
        _debounceTimer.Stop();
        _client?.Dispose();
    }
}
