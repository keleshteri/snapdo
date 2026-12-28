namespace SnapDo.Core.Inbox;

/// <summary>What the Inbox does with one app's notifications.</summary>
public enum InboxMode
{
    /// <summary>Ignored: not even kept in the Inbox.</summary>
    Off,

    /// <summary>Kept in the Inbox, to turn into tasks by hand.</summary>
    Collect,

    /// <summary>Kept, and turned into a task (or used to update one) straight away.</summary>
    AutoTask,
}

/// <summary>Inbox settings: on/off, and a mode per app.</summary>
public sealed class InboxRules(TaskStore store)
{
    public const string EnabledKey = "inbox.enabled";
    private const string AppPrefix = "inbox.app.";

    /// <summary>How long Inbox items are kept.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(7);

    public bool Enabled
    {
        get => store.GetSetting(EnabledKey) == "1";
        set => store.SetSetting(EnabledKey, value ? "1" : null);
    }

    public InboxMode ModeFor(NotificationApp app) =>
        store.GetSetting(AppPrefix + app.Key) switch
        {
            "off" => InboxMode.Off,
            "collect" => InboxMode.Collect,
            "auto" => InboxMode.AutoTask,
            _ => app.CollectedByDefault ? InboxMode.Collect : InboxMode.Off,
        };

    public void SetMode(NotificationApp app, InboxMode mode)
    {
        var defaultMode = app.CollectedByDefault ? InboxMode.Collect : InboxMode.Off;
        store.SetSetting(AppPrefix + app.Key, mode == defaultMode ? null : mode switch
        {
            InboxMode.Off => "off",
            InboxMode.AutoTask => "auto",
            _ => "collect",
        });
    }
}
