using System.Globalization;
using System.Windows;
using SnapDo.Core.ClickUp;
using SnapDo.Core.Inbox;

namespace SnapDo.App.Inbox;

/// <summary>One app in Settings → Inbox; changing the dropdown saves straight away.</summary>
public sealed class InboxAppRow(NotificationApp app, InboxRules rules)
{
    public string Name => app.DisplayName;

    public int ModeIndex
    {
        get => (int)rules.ModeFor(app);
        set => rules.SetMode(app, (InboxMode)value);
    }
}

/// <summary>One ClickUp account in Settings; ticking "Send my changes" saves straight away.</summary>
public sealed class ClickUpAccountRow(ClickUpAccount account, Action<string, bool> setWriteBack)
{
    public string Id => account.Id;
    public string Label => account.Label;

    public bool WriteBack
    {
        get => account.WriteBack;
        set => setWriteBack(account.Id, value);
    }

    public string Details
    {
        get
        {
            var spaces = account.Workspaces.Count switch
            {
                0 => "No workspaces yet",
                1 => $"Workspace: {account.Workspaces[0].Name}",
                _ => $"Workspaces: {string.Join(", ", account.Workspaces.Select(w => w.Name))}",
            };
            var synced = account.LastSyncAt is { } at
                ? $"last synced {at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}"
                : "not synced yet";
            return $"{spaces}  ·  {synced}";
        }
    }

    public string? Error => account.LastError;
    public Visibility ErrorVisibility => account.LastError is null ? Visibility.Collapsed : Visibility.Visible;
}
