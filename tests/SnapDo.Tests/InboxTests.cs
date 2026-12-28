using Microsoft.Data.Sqlite;
using SnapDo.Core;
using SnapDo.Core.Inbox;

namespace SnapDo.Tests;

public sealed class InboxTests : IDisposable
{
    private const string SlackId = "91750D7E.Slack_8she8kybcnzg4!Slack";
    private const string DiaId = "TheBrowserCompany.Dia_ttt1ap7aakyb4!Dia";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"snapdo-inbox-{Guid.NewGuid():N}");
    private readonly TaskStore _store;
    private readonly InboxRules _rules;
    private readonly InboxProcessor _processor;

    public InboxTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new TaskStore(Path.Combine(_dir, "tasks.db"));
        _store.Initialize();
        _rules = new InboxRules(_store) { Enabled = true };
        _processor = new InboxProcessor(_store, _rules);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static string SlackXml(string sender, string text, string message, string? thread = null) =>
        $"""
        <toast activationType="protocol" launch="slack://channel?team=T039A67G6SE&amp;id=C0BQEJDL7DZ&amp;message={message}{(thread is null ? "" : $"&amp;thread_ts={thread}")}&amp;origin=notification">
          <header id="T039A67G6SE|msg|C0BQEJDL7DZ" title="Acme · #design" activationType="protocol" arguments="x"></header>
          <visual><binding template="ToastGeneric">
            <text hint-wrap="true" hint-maxLines="1">{sender}</text>
            <text hint-maxLines="2" hint-style="bodySubtle" hint-wrap="true">{text}</text>
          </binding></visual>
        </toast>
        """;

    private static RawNotification Raw(long order, string appId, string xml, int minutesAgo = 0) =>
        new(order, order + 1000, appId, xml, DateTimeOffset.UtcNow.AddMinutes(-minutesAgo));

    // ---- Parsing --------------------------------------------------------------

    [Fact]
    public void Toast_ParsesLinesHeaderLaunchAndAttribution()
    {
        var toast = ToastContent.Parse("""
            <toast launch="https://example.com/x"><header id="h1" title="Head"/><visual><binding template="ToastGeneric">
            <text>Title</text><text>Line two</text><text> </text><text placement="attribution">example.com</text>
            </binding></visual></toast>
            """)!;

        Assert.Equal(["Title", "Line two"], toast.Lines);
        Assert.Equal("Title", toast.Title);
        Assert.Equal("Line two", toast.Body);
        Assert.Equal("example.com", toast.Attribution);
        Assert.Equal("https://example.com/x", toast.Launch);
        Assert.Equal("h1", toast.HeaderId);
        Assert.Equal("Head", toast.HeaderTitle);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not xml <")]
    [InlineData("<badge value=\"3\"/>")]
    [InlineData("<toast><visual><binding template=\"ToastGeneric\"></binding></visual></toast>")]
    public void Toast_RejectsNonToastsAndEmptyOnes(string? xml) => Assert.Null(ToastContent.Parse(xml));

    [Theory]
    [InlineData(SlackId, "slack", "Slack", false)]
    [InlineData("MSTeams_8wekyb3d8bbwe!MSTeams", "teams", "Teams", false)]
    [InlineData("Microsoft.OutlookForWindows_8wekyb3d8bbwe!Microsoft.OutlookforWindows", "outlook", "Outlook", false)]
    [InlineData("com.squirrel.clickup.ClickUp", "clickup", "ClickUp", false)]
    [InlineData(DiaId, "dia", "Dia", true)]
    [InlineData("Chrome", "chrome", "Google Chrome", true)]
    [InlineData("MSEdge", "edge", "Microsoft Edge", true)]
    [InlineData("Anysphere.Cursor", "cursor", "Cursor", false)]
    [InlineData(@"C:\Tools\Widget.exe", "widget", "Widget", false)]
    public void App_IsRecognisedFromItsId(string appId, string key, string name, bool browser)
    {
        var app = NotificationApp.FromAppId(appId);
        Assert.Equal(key, app.Key);
        Assert.Equal(name, app.DisplayName);
        Assert.Equal(browser, app.IsBrowser);
    }

    [Fact]
    public void App_UsesWindowsNameForUnknownIds()
    {
        Assert.Equal("firefox", NotificationApp.FromAppId("308046B0AF4A39CB", "Firefox").Key);
        var other = NotificationApp.FromAppId("308046B0AF4A39CB", "Contoso Notes");
        Assert.Equal("Contoso Notes", other.DisplayName);
        Assert.Equal("contosonotes", other.Key);
        Assert.True(NotificationApp.IsSnapDo(@"D:\apps\SnapDo.exe"));
    }

    [Fact]
    public void Slack_LinkComesFromLaunch_OrHeader()
    {
        var full = SlackLink.Parse("slack://channel?team=T1&id=C2&message=1712.5&thread_ts=1700.1&origin=n", null)!;
        Assert.Equal("slack:T1:C2:1700.1", full.ThreadKey);
        Assert.Equal("slack://channel?team=T1&id=C2&message=1712.5&thread_ts=1700.1", full.Uri);

        var headerOnly = SlackLink.Parse(null, "T1|msg|C2")!;
        Assert.Equal("slack:T1:C2:channel", headerOnly.ThreadKey);

        Assert.Null(SlackLink.Parse("https://evil.example", "x"));
        Assert.Null(SlackLink.Parse("slack://channel?team=T1&id=C2;rm", null));
        Assert.Null(SlackLink.Parse("slack://channel?team=T1&id=C2&message=1;drop", null)?.Message);
    }

    [Fact]
    public void Item_ForSlack_HasLinkThreadAndWorkspace()
    {
        var item = InboxProcessor.ToItem(Raw(1, SlackId, SlackXml("Sam Lee", "can you review the PR?", "1712.5")))!;

        Assert.Equal("slack", item.AppKey);
        Assert.Equal("Sam Lee", item.Title);
        Assert.Equal("can you review the PR?", item.Body);
        Assert.Equal("Acme · #design", item.Context);
        Assert.Equal("slack://channel?team=T039A67G6SE&id=C0BQEJDL7DZ&message=1712.5", item.Link);
        Assert.Equal("slack:T039A67G6SE:C0BQEJDL7DZ:1712.5", item.ThreadKey);
        Assert.Equal("Sam Lee: can you review the PR?", item.TaskText);
    }

    [Fact]
    public void Item_IgnoresSnapDosOwnNotifications()
    {
        Assert.Null(InboxProcessor.ToItem(Raw(1, @"C:\SnapDo\SnapDo.exe", SlackXml("Saved to SnapDo ✓", "x", "1"))));
    }

    // ---- Rules and processing -------------------------------------------------------

    [Fact]
    public void Process_CollectsDefaultApps_AndSkipsOthers()
    {
        var result = _processor.Process(
        [
            Raw(1, SlackId, SlackXml("Sam", "hi", "1.1")),
            Raw(2, DiaId, "<toast><visual><binding template=\"ToastGeneric\"><text>Site</text><text>Ping</text></binding></visual></toast>"),
        ]);

        Assert.Equal(1, result.Collected);
        Assert.Equal("slack", Assert.Single(_store.GetInbox()).AppKey);
        Assert.Empty(_store.GetAll());

        _rules.SetMode(NotificationApp.FromAppId(DiaId), InboxMode.Collect);
        _processor.Process([Raw(3, DiaId, "<toast><visual><binding template=\"ToastGeneric\"><text>Site</text><text>Ping 2</text></binding></visual></toast>")]);
        Assert.Equal(2, _store.GetInbox().Count);
    }

    [Fact]
    public void Process_SameNotificationTwice_IsKeptOnce()
    {
        var raw = Raw(1, SlackId, SlackXml("Sam", "hi", "1.1"));
        _processor.Process([raw]);
        Assert.Equal(0, _processor.Process([raw]).Collected);
        Assert.Single(_store.GetInbox());
    }

    [Fact]
    public void AutoTask_CreatesThenUpdatesTheSameThread()
    {
        _rules.SetMode(NotificationApp.FromAppId(SlackId), InboxMode.AutoTask);

        var first = _processor.Process([Raw(1, SlackId, SlackXml("Sam", "Can you review the PR?", "1700.1"))]);
        var task = Assert.Single(first.Created);
        Assert.Equal("Sam: Can you review the PR?", task.Text);
        Assert.Equal("slack:T039A67G6SE:C0BQEJDL7DZ:1700.1", task.ExternalKey);
        Assert.Equal("slack://channel?team=T039A67G6SE&id=C0BQEJDL7DZ&message=1700.1", task.Source!.Url);

        // A reply in the same thread updates the task rather than adding one.
        var reply = _processor.Process([Raw(2, SlackId, SlackXml("Sam", "Updated: it's PR #43 now", "1700.9", thread: "1700.1"))]);
        Assert.Empty(reply.Created);
        Assert.Equal("Sam: Updated: it's PR #43 now", Assert.Single(reply.Updated).Text);
        Assert.Single(_store.GetAll());

        // A different message is a new task.
        _processor.Process([Raw(3, SlackId, SlackXml("Alex", "Lunch?", "1800.1"))]);
        Assert.Equal(2, _store.GetAll().Count);
        Assert.All(_store.GetInbox(), i => Assert.Equal(InboxStatus.Tasked, i.Status));
    }

    [Fact]
    public void AutoTask_DoesNotBringBackADeletedTask_UndoDoes()
    {
        _rules.SetMode(NotificationApp.FromAppId(SlackId), InboxMode.AutoTask);
        var task = Assert.Single(_processor.Process([Raw(1, SlackId, SlackXml("Sam", "Review", "1700.1"))]).Created);
        var deleted = _store.Delete(task.Id)!;

        var again = _processor.Process([Raw(2, SlackId, SlackXml("Sam", "Review, please", "1700.2", thread: "1700.1"))]);

        Assert.Empty(again.Created);
        Assert.Empty(_store.GetAll());
        Assert.Equal(InboxStatus.Dismissed, _store.GetInbox(includeDismissed: true).First().Status);

        _store.Restore([deleted]);
        Assert.False(_store.IsExternalKeyIgnored(deleted.ExternalKey!));
    }

    [Fact]
    public void MakeTask_ByHand_MarksTheItem()
    {
        _processor.Process([Raw(1, SlackId, SlackXml("Sam", "Ship it", "1.1"))]);
        var item = Assert.Single(_store.GetInbox());

        var outcome = _processor.MakeTask(item)!;

        Assert.True(outcome.Created);
        var stored = _store.GetInboxItem(item.Id)!;
        Assert.Equal(InboxStatus.Tasked, stored.Status);
        Assert.Equal(outcome.Task.Id, stored.TaskId);
        Assert.Equal(0, _store.CountNewInboxItems());
    }

    [Fact]
    public void Inbox_DismissAll_AndPurge()
    {
        _processor.Process([Raw(1, SlackId, SlackXml("A", "one", "1.1"), minutesAgo: 60 * 24 * 8), Raw(2, SlackId, SlackXml("B", "two", "2.1"))]);
        Assert.Equal(2, _store.CountNewInboxItems());

        Assert.Equal(1, _store.PurgeInbox(DateTimeOffset.UtcNow - InboxRules.KeepFor));
        Assert.Equal(1, _store.DismissAllInbox());
        Assert.Empty(_store.GetInbox());
        Assert.Single(_store.GetInbox(includeDismissed: true));
    }

    [Fact]
    public void Rules_RememberOnlyNonDefaultModes()
    {
        var slack = NotificationApp.FromAppId(SlackId);
        Assert.Equal(InboxMode.Collect, _rules.ModeFor(slack));
        _rules.SetMode(slack, InboxMode.Off);
        Assert.Equal(InboxMode.Off, _rules.ModeFor(slack));
        _rules.SetMode(slack, InboxMode.Collect);
        Assert.Null(_store.GetSetting("inbox.app.slack"));
    }

    // ---- Windows notification store --------------------------------------------------

    [Fact]
    public void Database_ReadsNewToastsInOrder_SkippingOtherKinds()
    {
        var path = Path.Combine(_dir, "wpndatabase.db");
        var now = DateTime.UtcNow;
        using (var conn = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE NotificationHandler (RecordId INTEGER PRIMARY KEY, PrimaryId TEXT, HandlerType TEXT);
                CREATE TABLE Notification ("Order" INTEGER PRIMARY KEY, Id INTEGER, HandlerId INTEGER, Type TEXT,
                                           Payload BLOB, ArrivalTime INT64);
                INSERT INTO NotificationHandler VALUES (1, 'Slack!Slack', 'app:immersive'), (2, 'MSTeams!MSTeams', 'app:immersive');
                """;
            cmd.ExecuteNonQuery();
            void Insert(long order, long handler, string type, string payload, DateTime at)
            {
                using var ins = conn.CreateCommand();
                ins.CommandText = "INSERT INTO Notification VALUES ($o, $id, $h, $t, $p, $a);";
                ins.Parameters.AddWithValue("$o", order);
                ins.Parameters.AddWithValue("$id", order * 10);
                ins.Parameters.AddWithValue("$h", handler);
                ins.Parameters.AddWithValue("$t", type);
                ins.Parameters.AddWithValue("$p", System.Text.Encoding.UTF8.GetBytes(payload));
                ins.Parameters.AddWithValue("$a", at.ToFileTimeUtc());
                ins.ExecuteNonQuery();
            }
            Insert(5, 1, "toast", "<toast>old</toast>", now.AddDays(-3));
            Insert(6, 2, "badge", "<badge/>", now);
            Insert(7, 1, "toast", "<toast>new</toast>", now.AddMinutes(-1));
            Insert(9, 2, "toast", "<toast>teams</toast>", now);
        }

        var db = new WindowsNotificationDatabase(path);

        Assert.Equal(9, db.LatestOrder());
        var all = db.ReadSince(0, DateTimeOffset.UtcNow.AddDays(-1));
        Assert.Equal([7L, 9L], all.Select(n => n.Order));
        Assert.Equal("Slack!Slack", all[0].AppId);
        Assert.Equal("<toast>new</toast>", all[0].Xml);
        Assert.Equal(70, all[0].Id);
        Assert.True((DateTimeOffset.UtcNow - all[0].ArrivedAt).TotalMinutes is > 0.5 and < 2);
        Assert.Equal([9L], db.ReadSince(7, DateTimeOffset.MinValue).Select(n => n.Order));
        Assert.Equal(["MSTeams!MSTeams", "Slack!Slack"], db.AppIds().Order());
    }
}
