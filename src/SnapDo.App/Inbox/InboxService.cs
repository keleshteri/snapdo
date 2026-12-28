using System.IO;
using System.Security;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using SnapDo.Core;
using SnapDo.Core.Inbox;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace SnapDo.App.Inbox;

public enum InboxState
{
    /// <summary>Turned off in SnapDo.</summary>
    Off,

    /// <summary>Windows' "notification access" is off for SnapDo (Settings → Privacy → Notifications).</summary>
    Denied,

    Running,

    /// <summary>Neither the notification store nor the API could be read.</summary>
    Failing,
}

/// <summary>
/// Collects Windows notifications into the Inbox while it is turned on. Respects Windows' notification-access
/// permission: if the user denies it there, nothing is read. Reads the notification store every few seconds
/// (it has the full notification, including Slack's message link) and falls back to the notification API.
/// Lives on the UI thread; reading happens on a worker thread.
/// </summary>
public sealed class InboxService : IDisposable
{
    private const string LastOrderKey = "inbox.last_order";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan FirstImport = TimeSpan.FromHours(24);
    private static readonly TimeSpan NameRefresh = TimeSpan.FromMinutes(1);

    private readonly TaskStore _store;
    private readonly InboxRules _rules;
    private readonly InboxProcessor _processor;
    private readonly WindowsNotificationDatabase _database = new(WindowsNotificationDatabase.DefaultPath);
    private readonly DispatcherTimer _timer = new() { Interval = PollInterval };
    private readonly Dictionary<string, string> _displayNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<uint> _apiSeen = [];
    private DateTimeOffset _namesReadAt = DateTimeOffset.MinValue;
    private DateTimeOffset _purgedAt = DateTimeOffset.MinValue;
    private bool _polling;
    private bool _useApi;

    public InboxService(TaskStore store)
    {
        _store = store;
        _rules = new InboxRules(store);
        _processor = new InboxProcessor(store, _rules);
        _timer.Tick += async (_, _) => await PollAsync();
    }

    public InboxRules Rules => _rules;

    public InboxState State { get; private set; } = InboxState.Off;

    /// <summary>Raised on the UI thread after the Inbox changed (new items, tasks made).</summary>
    public event EventHandler? Changed;

    /// <summary>Raised when notifications created or updated tasks automatically.</summary>
    public event EventHandler<InboxResult>? TasksMade;

    public int NewCount => _store.CountNewInboxItems();

    public IReadOnlyList<InboxItem> Items() => _store.GetInbox();

    /// <summary>Starts collecting if the Inbox is on. Call once at start and after turning it on.</summary>
    public async Task StartAsync()
    {
        _timer.Stop();
        if (!_rules.Enabled)
        {
            State = InboxState.Off;
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }
        State = await HasAccessAsync() ? InboxState.Running : InboxState.Denied;
        if (State == InboxState.Running)
        {
            Log.Info("Inbox: collecting notifications");
            await PollAsync();
            _timer.Start();
        }
        else
        {
            Log.Info("Inbox: Windows notification access is off for SnapDo");
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task EnableAsync()
    {
        if (!_rules.Enabled)
        {
            _rules.Enabled = true;
            // Start from the last day's notifications, not the whole history.
            _store.SetSetting(LastOrderKey, null);
        }
        await StartAsync();
    }

    /// <summary>Turns the Inbox off and forgets what it collected.</summary>
    public void Disable()
    {
        _timer.Stop();
        _rules.Enabled = false;
        _store.ClearInbox();
        _store.SetSetting(LastOrderKey, null);
        State = InboxState.Off;
        Log.Info("Inbox turned off");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public InboxProcessor.TaskOutcome? MakeTask(InboxItem item)
    {
        var outcome = _processor.MakeTask(item);
        Changed?.Invoke(this, EventArgs.Empty);
        return outcome;
    }

    public void Dismiss(InboxItem item)
    {
        _store.SetInboxStatus(item.Id, InboxStatus.Dismissed);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void DismissAll()
    {
        _store.DismissAllInbox();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Apps that have sent notifications, for the Settings list: the store's plus those already in the Inbox.</summary>
    public IReadOnlyList<NotificationApp> KnownApps()
    {
        var apps = new List<NotificationApp>();
        try
        {
            if (_database.Exists)
            {
                apps.AddRange(_database.AppIds().Where(id => !NotificationApp.IsSnapDo(id))
                    .Select(id => NotificationApp.FromAppId(id, _displayNames.GetValueOrDefault(id))));
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            Log.Error("Inbox: couldn't list apps from the notification store", ex);
        }
        apps.AddRange(_store.GetInbox(includeDismissed: true).Select(i => new NotificationApp(i.AppKey, i.AppName, false)));
        foreach (var key in new[] { "slack", "teams", "outlook", "clickup" })
        {
            apps.Add(NotificationApp.FromAppId(key));
        }
        return apps.GroupBy(a => a.Key).Select(g => g.First())
            .OrderByDescending(a => a.CollectedByDefault).ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Windows Settings → Privacy → Notifications, where access can be allowed.</summary>
    public static void OpenWindowsSettings() =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:privacy-notifications") { UseShellExecute = true });

    private static async Task<bool> HasAccessAsync()
    {
        try
        {
            var listener = UserNotificationListener.Current;
            var status = listener.GetAccessStatus();
            if (status == UserNotificationListenerAccessStatus.Unspecified)
            {
                status = await listener.RequestAccessAsync();
            }
            return status == UserNotificationListenerAccessStatus.Allowed;
        }
        catch (Exception ex)
        {
            Log.Error("Inbox: couldn't ask Windows for notification access", ex);
            return false;
        }
    }

    private async Task PollAsync()
    {
        if (_polling || !_rules.Enabled)
        {
            return;
        }
        _polling = true;
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _namesReadAt > NameRefresh)
            {
                _namesReadAt = now;
                await RefreshDisplayNamesAsync();
            }
            var raw = _useApi ? await ReadFromApiAsync() : await Task.Run(ReadFromDatabase);
            if (raw is null)
            {
                // The store failed; try the API from now on.
                _useApi = true;
                raw = await ReadFromApiAsync();
            }
            if (raw is null)
            {
                State = InboxState.Failing;
                Changed?.Invoke(this, EventArgs.Empty);
                return;
            }
            State = InboxState.Running;

            var names = new Dictionary<string, string>(_displayNames, StringComparer.OrdinalIgnoreCase);
            var result = raw.Count == 0 ? InboxResult.None : await Task.Run(() => _processor.Process(raw, id => names.GetValueOrDefault(id)));
            if (now - _purgedAt > TimeSpan.FromHours(1))
            {
                _purgedAt = now;
                await Task.Run(() => _store.PurgeInbox(now - InboxRules.KeepFor));
            }
            if (result.Collected > 0)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
            if (result.Created.Count + result.Updated.Count > 0)
            {
                TasksMade?.Invoke(this, result);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Inbox: reading notifications failed", ex);
        }
        finally
        {
            _polling = false;
        }
    }

    /// <summary>New notifications from the store; null if it can't be read.</summary>
    private IReadOnlyList<RawNotification>? ReadFromDatabase()
    {
        try
        {
            if (!_database.Exists)
            {
                return null;
            }
            var last = long.TryParse(_store.GetSetting(LastOrderKey), out var l) ? l : 0;
            var latest = _database.LatestOrder();
            if (latest < last)
            {
                last = 0; // Windows rebuilt its store.
            }
            var notBefore = DateTimeOffset.UtcNow - (last == 0 ? FirstImport : InboxRules.KeepFor);
            var raw = _database.ReadSince(last, notBefore);
            var newLast = raw.Count > 0 ? raw[^1].Order : Math.Max(last, latest);
            if (newLast != last)
            {
                _store.SetSetting(LastOrderKey, newLast.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            return raw;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Error("Inbox: the notification store can't be read; using the notification API", ex);
            return null;
        }
    }

    /// <summary>
    /// New notifications from the official API. It has no links, so Slack items open the Slack app rather than
    /// the message. Null if it fails.
    /// </summary>
    private async Task<IReadOnlyList<RawNotification>?> ReadFromApiAsync()
    {
        try
        {
            var list = await UserNotificationListener.Current.GetNotificationsAsync(NotificationKinds.Toast);
            var cutoff = DateTimeOffset.UtcNow - FirstImport;
            var raw = new List<RawNotification>();
            foreach (var n in list)
            {
                if (!_apiSeen.Add(n.Id) || n.CreationTime < cutoff)
                {
                    continue;
                }
                string appId;
                try
                {
                    appId = n.AppInfo.AppUserModelId;
                    _displayNames[appId] = n.AppInfo.DisplayInfo.DisplayName;
                }
                catch (Exception)
                {
                    continue; // Some system notifications have no app info.
                }
                var texts = n.Notification.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements()
                    .Select(t => t.Text).ToList() ?? [];
                var xml = "<toast><visual><binding template=\"ToastGeneric\">"
                          + string.Concat(texts.Select(t => $"<text>{SecurityElement.Escape(t)}</text>"))
                          + "</binding></visual></toast>";
                raw.Add(new RawNotification(0, n.Id, appId, xml, n.CreationTime));
            }
            return raw;
        }
        catch (Exception ex)
        {
            Log.Error("Inbox: the notification API failed", ex);
            return null;
        }
    }

    /// <summary>Windows' names for apps (e.g. Firefox's id is a hash), from the notifications currently shown.</summary>
    private async Task RefreshDisplayNamesAsync()
    {
        try
        {
            foreach (var n in await UserNotificationListener.Current.GetNotificationsAsync(NotificationKinds.Toast))
            {
                try
                {
                    _displayNames[n.AppInfo.AppUserModelId] = n.AppInfo.DisplayInfo.DisplayName;
                }
                catch (Exception)
                {
                    // No app info for this one.
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Inbox: couldn't read app names", ex);
        }
    }

    public void Dispose() => _timer.Stop();
}
