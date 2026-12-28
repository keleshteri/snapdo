using System.Windows.Threading;
using SnapDo.Core;
using SnapDo.Core.ClickUp;

namespace SnapDo.App.Inbox;

/// <summary>Syncs every ClickUp account shortly after start and then every few minutes. Lives on the UI thread.</summary>
public sealed class ClickUpService : IDisposable
{
    private static readonly TimeSpan FirstSync = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly ClickUpAccounts _accounts;
    private readonly ClickUpSync _sync;
    private readonly DispatcherTimer _timer = new() { Interval = FirstSync };
    private bool _syncing;

    public ClickUpService(TaskStore store)
    {
        _accounts = new ClickUpAccounts(store, new DpapiProtector());
        _sync = new ClickUpSync(store);
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = Interval;
            await SyncAllAsync();
        };
    }

    public IReadOnlyList<ClickUpAccount> Accounts => _accounts.All();

    /// <summary>Raised after a sync changed tasks (on the UI thread).</summary>
    public event EventHandler<ClickUpSyncResult>? TasksChanged;

    /// <summary>Raised after any sync, so Settings can show the new status.</summary>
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
            await SyncAsync(account);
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

    public async Task SyncAllAsync()
    {
        foreach (var account in _accounts.All())
        {
            await SyncAsync(account);
        }
    }

    private async Task SyncAsync(ClickUpAccount account)
    {
        if (_syncing)
        {
            return;
        }
        _syncing = true;
        try
        {
            var token = _accounts.TokenFor(account.Id);
            if (token is null)
            {
                _accounts.Update(account with { LastError = "The saved token can't be read on this PC. Remove the account and add it again." });
                return;
            }
            using var client = NewClient(token);
            var (updatedAccount, result) = await _sync.SyncAsync(account, client, DateTimeOffset.UtcNow);
            _accounts.Update(updatedAccount);
            if (result.Created.Count + result.Updated.Count > 0)
            {
                Log.Info($"ClickUp sync: {result.Created.Count} new, {result.Updated.Count} updated");
                TasksChanged?.Invoke(this, result);
            }
        }
        catch (ClickUpException ex)
        {
            Log.Error("ClickUp sync failed", ex);
            _accounts.Update(account with { LastError = ex.Message });
        }
        catch (Exception ex)
        {
            Log.Error("ClickUp sync failed", ex);
            _accounts.Update(account with { LastError = "Sync failed. See snapdo.log." });
        }
        finally
        {
            _syncing = false;
            Synced?.Invoke(this, EventArgs.Empty);
        }
    }

    private static ClickUpClient NewClient(string token) => new(token, userAgent: $"SnapDo/{AppInfo.Version}");

    public void Dispose() => _timer.Stop();
}
