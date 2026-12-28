using System.Windows;
using System.Windows.Threading;
using SnapDo.Core;
using SnapDo.Core.ClickUp;

namespace SnapDo.App.Inbox;

/// <summary>
/// Two-way ClickUp. Pulls every account shortly after start and every few minutes; sends changes made in SnapDo
/// a couple of seconds after you make them (and before each pull). Lives on the UI thread.
/// </summary>
public sealed class ClickUpService : IDisposable
{
    private static readonly TimeSpan FirstSync = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PushDelay = TimeSpan.FromSeconds(2);

    private readonly TaskStore _store;
    private readonly ClickUpAccounts _accounts;
    private readonly ClickUpSync _sync;
    private readonly ClickUpPusher _pusher;
    private readonly DispatcherTimer _timer = new() { Interval = FirstSync };
    private readonly DispatcherTimer _pushTimer = new() { Interval = PushDelay };

    // One ClickUp conversation at a time, so a pull never overwrites a change being sent.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ClickUpService(TaskStore store)
    {
        _store = store;
        _accounts = new ClickUpAccounts(store, new DpapiProtector());
        _sync = new ClickUpSync(store);
        _pusher = new ClickUpPusher(store);
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = Interval;
            await SyncAllAsync();
        };
        _pushTimer.Tick += async (_, _) =>
        {
            _pushTimer.Stop();
            await PushAsync();
        };
        _store.ClickUpChangeQueued += OnChangeQueued;
    }

    public IReadOnlyList<ClickUpAccount> Accounts => _accounts.All();

    /// <summary>Changes made in SnapDo not yet in ClickUp, and the last reason one couldn't be sent.</summary>
    public (int Count, string? LastError) Pending
    {
        get
        {
            var all = _store.GetAllClickUpOutbox();
            return (all.Count, all.Select(e => e.LastError).LastOrDefault(e => e is not null));
        }
    }

    /// <summary>Raised after a pull changed tasks (on the UI thread).</summary>
    public event EventHandler<ClickUpSyncResult>? TasksChanged;

    /// <summary>Raised after any pull or send, so Settings can show the new status.</summary>
    public event EventHandler? Synced;

    public void Start() => _timer.Start();

    /// <summary>Checks the token, saves the account and syncs it.</summary>
    /// <returns>The account, or the problem as a message.</returns>
    public async Task<(ClickUpAccount? Account, string? Error)> AddAccountAsync(string token)
    {
        if (!ClickUpClient.LooksLikeToken(token))
        {
            return (null, "That doesn't look like a ClickUp API token. It starts with pk_.");
        }
        try
        {
            using var client = NewClient(token);
            var user = await client.GetUserAsync();
            var workspaces = await client.GetWorkspacesAsync();
            var account = _accounts.Save(user, workspaces, token);
            Log.Info($"ClickUp account added ({workspaces.Count} workspace(s))");
            await SyncAllAsync();
            return (_accounts.All().FirstOrDefault(a => a.Id == account.Id) ?? account, null);
        }
        catch (ClickUpException ex)
        {
            return (null, ex.Message);
        }
    }

    public void RemoveAccount(string accountId)
    {
        _accounts.Remove(accountId);
        Log.Info("ClickUp account removed");
        Synced?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Turns sending changes back to ClickUp on or off for an account.</summary>
    public void SetWriteBack(string accountId, bool writeBack)
    {
        if (_accounts.All().FirstOrDefault(a => a.Id == accountId) is { } account && account.WriteBack != writeBack)
        {
            _accounts.Update(account with { WriteBack = writeBack });
            if (!writeBack)
            {
                // What you changed while it was on stays in SnapDo only.
                _store.DropClickUpPushesFor(accountId);
            }
            Log.Info($"ClickUp: sending changes {(writeBack ? "on" : "off")} for an account");
            Synced?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Sends pending changes, then pulls every account.</summary>
    public async Task SyncAllAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await PushCoreAsync();
            foreach (var account in _accounts.All())
            {
                await PullAsync(account);
            }
        }
        finally
        {
            _gate.Release();
            Synced?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnChangeQueued(object? sender, EventArgs e)
    {
        // Usually raised on the UI thread; restart the short delay so quick edits go out together.
        void Restart()
        {
            _pushTimer.Stop();
            _pushTimer.Start();
        }
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess())
        {
            d.BeginInvoke(Restart);
        }
        else
        {
            Restart();
        }
    }

    private async Task PushAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await PushCoreAsync();
        }
        finally
        {
            _gate.Release();
            Synced?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task PushCoreAsync()
    {
        try
        {
            var result = await _pusher.PushAsync(_accounts.All(), ClientFor, DateTimeOffset.UtcNow);
            if (result.Sent + result.Failed + result.Dropped > 0)
            {
                Log.Info($"ClickUp send: {result.Sent} sent, {result.Failed} to retry, {result.Dropped} dropped"
                         + (result.LastError is null ? string.Empty : $" (last problem: {result.LastError})"));
            }
        }
        catch (Exception ex)
        {
            Log.Error("Sending changes to ClickUp failed", ex);
        }
    }

    private async Task PullAsync(ClickUpAccount account)
    {
        try
        {
            if (ClientFor(account) is not { } client)
            {
                _accounts.UpdateSyncState(account with { LastError = "The saved token can't be read on this PC. Remove the account and add it again." });
                return;
            }
            using (client)
            {
                var (updatedAccount, result) = await _sync.SyncAsync(account, client, DateTimeOffset.UtcNow);
                _accounts.UpdateSyncState(updatedAccount);
                if (result.Created.Count + result.Updated.Count > 0)
                {
                    Log.Info($"ClickUp sync: {result.Created.Count} new, {result.Updated.Count} updated");
                    TasksChanged?.Invoke(this, result);
                }
            }
        }
        catch (ClickUpException ex)
        {
            Log.Error("ClickUp sync failed", ex);
            _accounts.UpdateSyncState(account with { LastError = ex.Message });
        }
        catch (Exception ex)
        {
            Log.Error("ClickUp sync failed", ex);
            _accounts.UpdateSyncState(account with { LastError = "Sync failed. See snapdo.log." });
        }
    }

    private ClickUpClient? ClientFor(ClickUpAccount account) =>
        _accounts.TokenFor(account.Id) is { } token ? NewClient(token) : null;

    private static ClickUpClient NewClient(string token) => new(token, userAgent: $"SnapDo/{AppInfo.Version}");

    public void Dispose()
    {
        _timer.Stop();
        _pushTimer.Stop();
        _store.ClickUpChangeQueued -= OnChangeQueued;
    }
}
