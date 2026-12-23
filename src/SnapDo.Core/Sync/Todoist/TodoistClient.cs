using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapDo.Core.Sync.Todoist;

public sealed record TodoistProject(string Id, string Name, bool IsInbox);

public sealed record TodoistUser(string Id, string? FullName);

/// <summary>
/// Client for the Todoist API v1 (https://api.todoist.com/api/v1/).
/// Task changes go through the Sync endpoint as commands: each has a uuid Todoist remembers for
/// at least 14 days, so a retried create never makes a second task, and "@word" in the text is
/// kept as text instead of becoming a label. Pulls use incremental sync (sync_token).
/// </summary>
public sealed class TodoistClient : ITaskSyncProvider, IDisposable
{
    public static readonly Uri DefaultBaseAddress = new("https://api.todoist.com/api/v1/");

    public const int MaxContentLength = 500;
    private const int PageSize = 200;
    private const string CapturedLine = "Captured with SnapDo";

    /// <summary>Process name recorded on tasks that were created in Todoist and imported.</summary>
    public const string ImportedProcessName = "todoist";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private string? _inboxId;

    /// <param name="projectId">Project for new tasks; null means the Inbox.</param>
    /// <param name="addSourceLabel">Label captured tasks with where they came from, e.g. "slack".</param>
    public TodoistClient(string token, string? projectId = null, HttpMessageHandler? handler = null, Uri? baseAddress = null,
        bool addSourceLabel = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ProjectId = projectId;
        AddSourceLabel = addSourceLabel;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = baseAddress ?? DefaultBaseAddress;
        _http.Timeout = TimeSpan.FromSeconds(20);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SnapDo/9");
    }

    public string Name => "Todoist";

    public string? ProjectId { get; }

    public bool AddSourceLabel { get; }

    // ---- Writes (Sync commands) -------------------------------------------

    public async Task<string> CreateTaskAsync(TaskItem task, string createKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(createKey);
        var (content, description) = BuildContent(task);
        var args = new Dictionary<string, object?>
        {
            ["content"] = content,
            ["description"] = description,
            ["auto_parse_labels"] = false,
        };
        if (ProjectId is not null)
        {
            args["project_id"] = ProjectId;
        }
        if (BuildLabels(task) is { } labels)
        {
            args["labels"] = labels;
        }

        // The create key is both the command uuid (Todoist skips a repeat) and the temp id (to learn the real id).
        var response = await RunCommandAsync("item_add", args, createKey, createKey, ct);
        if (response.TempIdMapping?.TryGetValue(createKey, out var id) == true && !string.IsNullOrEmpty(id))
        {
            return id;
        }
        // A repeat of a create that already went through may come back without the id.
        // The next pull finds the task by its text and links it.
        throw new SyncException(SyncFailure.Rejected, "Todoist accepted the task but didn't say its id yet. It is linked at the next sync.");
    }

    public async Task SetCompletedAsync(string remoteId, bool completed, CancellationToken ct = default) =>
        await RunCommandAsync(completed ? "item_close" : "item_uncomplete", new Dictionary<string, object?> { ["id"] = remoteId }, ct: ct);

    /// <summary>Replaces the title and description; labels and project are left as they are.</summary>
    public async Task UpdateTaskAsync(string remoteId, TaskItem task, CancellationToken ct = default)
    {
        var (content, description) = BuildContent(task);
        await RunCommandAsync("item_update", new Dictionary<string, object?>
        {
            ["id"] = remoteId,
            ["content"] = content,
            ["description"] = description,
        }, ct: ct);
    }

    public async Task DeleteTaskAsync(string remoteId, CancellationToken ct = default) =>
        await RunCommandAsync("item_delete", new Dictionary<string, object?> { ["id"] = remoteId }, ct: ct);

    public async Task MoveToSyncProjectAsync(string remoteId, CancellationToken ct = default)
    {
        var projectId = ProjectId ?? await GetInboxIdAsync(ct);
        await RunCommandAsync("item_move", new Dictionary<string, object?> { ["id"] = remoteId, ["project_id"] = projectId }, ct: ct);
    }

    // ---- Reads --------------------------------------------------------------

    public async Task<RemoteChanges> GetChangesAsync(string? cursor, CancellationToken ct = default)
    {
        var response = await PostSyncAsync(new Dictionary<string, string>
        {
            ["sync_token"] = string.IsNullOrEmpty(cursor) ? "*" : cursor,
            ["resource_types"] = """["items"]""",
        }, ct);

        var items = response.Items ?? [];
        var target = items.Count > 0 ? ProjectId ?? await GetInboxIdAsync(ct) : null;
        var tasks = items.Select(i => ToRemote(i, target)).ToList();
        return new RemoteChanges(tasks, response.FullSync, response.SyncToken
            ?? throw new SyncException(SyncFailure.Rejected, "Todoist returned no sync token."));
    }

    public async Task<RemoteTask?> GetTaskAsync(string remoteId, CancellationToken ct = default)
    {
        try
        {
            var item = await SendAsync<ItemDto>(HttpMethod.Get, $"tasks/{Uri.EscapeDataString(remoteId)}", null, ct);
            return item is null ? null : ToRemote(item, ProjectId);
        }
        catch (SyncException ex) when (ex.Failure == SyncFailure.NotFound)
        {
            return null;
        }
    }

    /// <summary>The account the token belongs to. Only the id and name are read.</summary>
    public async Task<TodoistUser> GetUserAsync(CancellationToken ct = default)
    {
        var user = await SendAsync<UserDto>(HttpMethod.Get, "user", null, ct);
        return user is null
            ? throw new SyncException(SyncFailure.Rejected, "Todoist returned no user.")
            : new TodoistUser(user.Id, user.FullName);
    }

    public async Task<IReadOnlyList<TodoistProject>> GetProjectsAsync(CancellationToken ct = default)
    {
        var projects = new List<TodoistProject>();
        await foreach (var p in PagesAsync<ProjectDto>("projects", ct))
        {
            if (!p.IsArchived && !p.IsDeleted)
            {
                projects.Add(new TodoistProject(p.Id, p.Name, p.InboxProject));
            }
        }
        return projects.OrderByDescending(p => p.IsInbox).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private async Task<string?> GetInboxIdAsync(CancellationToken ct)
    {
        if (_inboxId is null)
        {
            _inboxId = (await GetProjectsAsync(ct)).FirstOrDefault(p => p.IsInbox)?.Id;
        }
        return _inboxId;
    }

    private static RemoteTask ToRemote(ItemDto item, string? targetProjectId) => new(
        item.Id,
        item.Content ?? string.Empty,
        item.Description,
        item.Checked || item.CompletedAt is not null,
        item.IsDeleted,
        DateTimeOffset.TryParse(item.AddedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var added) ? added : null,
        targetProjectId is not null && item.ProjectId == targetProjectId);

    // ---- Text mapping -------------------------------------------------------

    /// <summary>
    /// Todoist content is the task title, so keep it to the first line (max 500 chars).
    /// The rest of the text and where it came from go into the description.
    /// </summary>
    public static (string Content, string Description) BuildContent(TaskItem task)
    {
        var text = Normalize(task.Text);
        var newline = text.IndexOf('\n');
        var content = newline < 0 ? text : text[..newline].TrimEnd();
        var rest = newline < 0 ? string.Empty : text[(newline + 1)..].Trim();

        if (content.Length > MaxContentLength)
        {
            rest = (content[(MaxContentLength - 1)..] + (rest.Length > 0 ? "\n" + rest : string.Empty)).Trim();
            content = content[..(MaxContentLength - 1)].TrimEnd() + "…";
        }

        var trailer = Trailer(task);
        var description = rest.Length > 0 && trailer.Length > 0 ? rest + "\n\n" + trailer : rest + trailer;
        return (content, description);
    }

    /// <summary>"From …" and "Captured with SnapDo" at the end of the description. Empty for tasks imported from Todoist.</summary>
    private static string Trailer(TaskItem task)
    {
        if (IsImported(task))
        {
            return string.Empty;
        }
        var trailer = new StringBuilder();
        if (task.Source is { } source)
        {
            trailer.Append("From ").Append(source.Label);
            if (source.Url is { } url)
            {
                trailer.Append('\n').Append(url);
            }
            trailer.Append("\n\n");
        }
        return trailer.Append(CapturedLine).ToString();
    }

    public string? MergeRemoteText(TaskItem local, RemoteTask remote)
    {
        var title = Normalize(remote.Title);
        if (title.Length == 0)
        {
            return null;
        }
        var (content, description) = BuildContent(local);
        var notes = Normalize(remote.Notes);
        if (title == content && notes == description)
        {
            return null;
        }
        var firstLine = Normalize(local.Text).Split('\n')[0];
        if (firstLine.Length > MaxContentLength)
        {
            return null; // The title was cut to fit Todoist; merging it back would lose text.
        }

        var body = IsImported(local) ? notes : StripTrailer(notes);
        var merged = body.Length > 0 ? title + "\n" + body : title;
        return merged == Normalize(local.Text) ? null : merged;
    }

    public bool IsCopyOf(TaskItem local, RemoteTask remote)
    {
        var (content, description) = BuildContent(local);
        return Normalize(remote.Title) == content && Normalize(remote.Notes) == description;
    }

    public (string Text, TaskSource Source) ForImport(RemoteTask remote)
    {
        var title = Normalize(remote.Title);
        var notes = Normalize(remote.Notes);
        var text = notes.Length > 0 ? title + "\n" + notes : title;
        var source = new TaskSource("Todoist", ImportedProcessName, null, null,
            $"https://app.todoist.com/app/task/{Uri.EscapeDataString(remote.Id)}");
        return (text, source);
    }

    /// <summary>Created in Todoist and brought into SnapDo.</summary>
    public static bool IsImported(TaskItem task) =>
        task.Source is { ExePath: null } source && source.ProcessName == ImportedProcessName;

    /// <summary>
    /// The user's part of a description SnapDo wrote: drops "Captured with SnapDo" and the "From …"
    /// paragraph before it. Matched loosely so older wording or a changed label still comes off.
    /// </summary>
    private static string StripTrailer(string notes)
    {
        if (!notes.EndsWith(CapturedLine, StringComparison.Ordinal))
        {
            return notes; // Rewritten in Todoist: take it as it is.
        }
        var rest = notes[..^CapturedLine.Length].TrimEnd();
        var lastBreak = rest.LastIndexOf("\n\n", StringComparison.Ordinal);
        var lastParagraph = lastBreak < 0 ? rest : rest[(lastBreak + 2)..];
        if (lastParagraph.StartsWith("From ", StringComparison.Ordinal))
        {
            rest = lastBreak < 0 ? string.Empty : rest[..lastBreak];
        }
        return rest.Trim();
    }

    private static string Normalize(string? text) => (text ?? string.Empty).Replace("\r\n", "\n").Trim();

    /// <summary>The source label for a captured task ("slack", "clickup"…), or null when off, typed by hand or imported.</summary>
    public List<string>? BuildLabels(TaskItem task)
    {
        if (!AddSourceLabel || task.Source is null || task.Source.IsEmpty || IsImported(task))
        {
            return null;
        }
        var tag = SourceTag.For(task.Source);
        return tag.Key == SourceTag.ManualKey ? null : [tag.Key];
    }

    // ---- HTTP ---------------------------------------------------------------

    private async Task<SyncResponse> RunCommandAsync(string type, Dictionary<string, object?> args, string? uuid = null,
        string? tempId = null, CancellationToken ct = default)
    {
        uuid ??= Guid.NewGuid().ToString();
        var command = new Dictionary<string, object?> { ["type"] = type, ["uuid"] = uuid, ["args"] = args };
        if (tempId is not null)
        {
            command["temp_id"] = tempId;
        }

        var response = await PostSyncAsync(new Dictionary<string, string>
        {
            ["commands"] = JsonSerializer.Serialize(new[] { command }, Json),
        }, ct);

        if (response.SyncStatus is null || !response.SyncStatus.TryGetValue(uuid, out var status))
        {
            throw new SyncException(SyncFailure.Unavailable, "Todoist didn't confirm the change. SnapDo will retry.");
        }
        if (status.ValueKind == JsonValueKind.String && status.GetString() == "ok")
        {
            return response;
        }
        throw CommandError(status);
    }

    private static SyncException CommandError(JsonElement status)
    {
        int? http = null;
        string? message = null;
        TimeSpan? retryAfter = null;
        if (status.ValueKind == JsonValueKind.Object)
        {
            if (status.TryGetProperty("http_code", out var h) && h.TryGetInt32(out var code))
            {
                http = code;
            }
            if (status.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
            {
                message = e.GetString();
            }
            retryAfter = ReadRetryAfter(status);
        }

        var notFound = http == 404 || (message?.Contains("not found", StringComparison.OrdinalIgnoreCase) ?? false);
        return http switch
        {
            401 or 403 => new SyncException(SyncFailure.Unauthorized, "Todoist rejected the API token. Reconnect in Settings."),
            429 => new SyncException(SyncFailure.RateLimited, "Todoist rate limit reached. SnapDo will retry later.", retryAfter: retryAfter),
            >= 500 => new SyncException(SyncFailure.Unavailable, $"Todoist is having problems ({http})."),
            _ when notFound => new SyncException(SyncFailure.NotFound, "The task no longer exists in Todoist."),
            _ => new SyncException(SyncFailure.Rejected, $"Todoist rejected the change: {message ?? status.ToString()}"),
        };
    }

    /// <summary>error_extra.retry_after (seconds), if present.</summary>
    private static TimeSpan? ReadRetryAfter(JsonElement error) =>
        error.TryGetProperty("error_extra", out var extra) && extra.ValueKind == JsonValueKind.Object
            && extra.TryGetProperty("retry_after", out var r) && r.TryGetDouble(out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : null;

    private async Task<SyncResponse> PostSyncAsync(Dictionary<string, string> form, CancellationToken ct) =>
        await SendAsync<SyncResponse>(HttpMethod.Post, "sync", new FormUrlEncodedContent(form), ct)
            ?? throw new SyncException(SyncFailure.Unavailable, "Todoist sent an empty reply.");

    private async IAsyncEnumerable<T> PagesAsync<T>(string path, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        string? cursor = null;
        var separator = path.Contains('?') ? '&' : '?';
        do
        {
            var url = $"{path}{separator}limit={PageSize}" + (cursor is null ? string.Empty : $"&cursor={Uri.EscapeDataString(cursor)}");
            var page = await SendAsync<Page<T>>(HttpMethod.Get, url, null, ct);
            foreach (var item in page?.Results ?? [])
            {
                yield return item;
            }
            cursor = page?.NextCursor;
        }
        while (!string.IsNullOrEmpty(cursor));
    }

    private async Task<T?> SendAsync<T>(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new SyncException(SyncFailure.Unavailable, "Can't reach Todoist. Check your internet connection.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new SyncException(SyncFailure.Unavailable, "Todoist didn't respond in time.", ex);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.NoContent || typeof(T) == typeof(object))
                {
                    return default;
                }
                return await response.Content.ReadFromJsonAsync<T>(Json, ct);
            }

            var detail = await SafeReadAsync(response, ct);
            throw response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    new SyncException(SyncFailure.Unauthorized, "Todoist rejected the API token. Reconnect in Settings."),
                HttpStatusCode.NotFound =>
                    new SyncException(SyncFailure.NotFound, "The task no longer exists in Todoist."),
                HttpStatusCode.TooManyRequests =>
                    new SyncException(SyncFailure.RateLimited, "Todoist rate limit reached. SnapDo will retry later.",
                        retryAfter: RetryAfterOf(response, detail)),
                >= HttpStatusCode.InternalServerError =>
                    new SyncException(SyncFailure.Unavailable, $"Todoist is having problems ({(int)response.StatusCode})."),
                _ => new SyncException(SyncFailure.Rejected, $"Todoist rejected the request ({(int)response.StatusCode}): {detail}"),
            };
        }
    }

    /// <summary>The Retry-After header, or error_extra.retry_after in the body.</summary>
    private static TimeSpan? RetryAfterOf(HttpResponseMessage response, string body)
    {
        if (response.Headers.RetryAfter is { } header)
        {
            if (header.Delta is { } delta)
            {
                return delta;
            }
            if (header.Date is { } date && date > DateTimeOffset.UtcNow)
            {
                return date - DateTimeOffset.UtcNow;
            }
        }
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? ReadRetryAfter(doc.RootElement) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<string> SafeReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            return text.Length > 200 ? text[..200] + "…" : text;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    public void Dispose() => _http.Dispose();

    private sealed record SyncResponse(
        string? SyncToken,
        bool FullSync,
        List<ItemDto>? Items,
        Dictionary<string, JsonElement>? SyncStatus,
        Dictionary<string, string>? TempIdMapping);

    private sealed record ItemDto(
        string Id,
        string? ProjectId,
        string? Content,
        string? Description,
        bool Checked,
        bool IsDeleted,
        string? CompletedAt,
        string? AddedAt);

    private sealed record Page<T>(List<T>? Results, string? NextCursor);

    private sealed record UserDto(string Id, string? FullName);

    private sealed record ProjectDto(string Id, string Name, bool InboxProject, bool IsArchived, bool IsDeleted);
}
