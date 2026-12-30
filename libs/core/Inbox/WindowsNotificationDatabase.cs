using System.Text;
using Microsoft.Data.Sqlite;

namespace SnapDo.Core.Inbox;

/// <summary>A toast notification as Windows stored it.</summary>
/// <param name="Order">Windows' running number for notifications; only goes up.</param>
public sealed record RawNotification(long Order, long Id, string AppId, string Xml, DateTimeOffset ArrivedAt)
{
    /// <summary>Identifies this notification across reads.</summary>
    public string SourceKey => $"wpn:{AppId}:{Id}:{ArrivedAt.UtcTicks}";
}

/// <summary>
/// Reads Windows' notification store (%LocalAppData%\Microsoft\Windows\Notifications\wpndatabase.db), read-only.
/// It holds each toast's full XML, including links the notification API doesn't expose (e.g. Slack's message link).
/// The format isn't documented, so every read is defensive: a failure means "use the API instead".
/// </summary>
public sealed class WindowsNotificationDatabase(string path)
{
    public static string DefaultPath =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Windows", "Notifications", "wpndatabase.db");

    public string Path { get; } = path;

    public bool Exists => File.Exists(Path);

    /// <summary>The newest notification's order number (0 if none).</summary>
    public long LatestOrder()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(MAX(\"Order\"), 0) FROM Notification;";
        return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Toasts with an order number above <paramref name="afterOrder"/> that arrived after <paramref name="notBefore"/>, oldest first.</summary>
    /// <exception cref="SqliteException">The store can't be read (locked, moved or changed format).</exception>
    public IReadOnlyList<RawNotification> ReadSince(long afterOrder, DateTimeOffset notBefore, int limit = 500)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT n."Order", n.Id, h.PrimaryId, n.Payload, n.ArrivalTime
            FROM Notification n JOIN NotificationHandler h ON h.RecordId = n.HandlerId
            WHERE n.Type = 'toast' AND n."Order" > $after AND n.ArrivalTime >= $notBefore
            ORDER BY n."Order"
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$after", afterOrder);
        // FILETIME starts in 1601; anything earlier means "no limit".
        var limitTime = notBefore.UtcDateTime < DateTime.FromFileTimeUtc(0) ? 0L : notBefore.UtcDateTime.ToFileTimeUtc();
        cmd.Parameters.AddWithValue("$notBefore", limitTime);
        cmd.Parameters.AddWithValue("$limit", limit);

        var list = new List<RawNotification>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(3) || reader.IsDBNull(2))
            {
                continue;
            }
            var xml = reader.GetValue(3) switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                string s => s,
                _ => null,
            };
            if (xml is null)
            {
                continue;
            }
            DateTimeOffset arrived;
            try
            {
                arrived = new DateTimeOffset(DateTime.FromFileTimeUtc(reader.GetInt64(4)));
            }
            catch (ArgumentOutOfRangeException)
            {
                arrived = DateTimeOffset.UtcNow;
            }
            list.Add(new RawNotification(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), xml, arrived));
        }
        return list;
    }

    /// <summary>App ids that have toasts in the store, for the Settings app list.</summary>
    public IReadOnlyList<string> AppIds()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT DISTINCT h.PrimaryId FROM Notification n JOIN NotificationHandler h ON h.RecordId = n.HandlerId
            WHERE n.Type = 'toast';
            """;
        var ids = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0))
            {
                ids.Add(reader.GetString(0));
            }
        }
        return ids;
    }

    private SqliteConnection Open()
    {
        // Read-only and never pooled: Windows keeps writing to this file.
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 2,
        }.ToString());
        conn.Open();
        return conn;
    }
}
