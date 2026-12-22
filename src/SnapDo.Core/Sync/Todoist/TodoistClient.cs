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
/// Minimal client for the Todoist API v1 (https://api.todoist.com/api/v1/).
/// Only what SnapDo needs: create, update, delete, close/reopen, list open tasks by id, list projects.
/// </summary>
public sealed class TodoistClient : ITaskSyncProvider, IDisposable
{
    public static readonly Uri DefaultBaseAddress = new("https://api.todoist.com/api/v1/");

    public const int MaxContentLength = 500;
    private const int IdsPerRequest = 100;
    private const int PageSize = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    /// <param name="projectId">Project for new tasks; null means the Inbox.</param>
    /// <param name="addSourceLabel">Label captured tasks with where they came from, e.g. "slack".</param>
    public TodoistClient(string token, string? projectId = null, HttpMessageHandler? handler = null, Uri? baseAddress = null,
        bool addSourceLabel = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ProjectId = projectId;
        AddSourceLabel = addSourceLabel;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _ownsHttp = true;
        _http.BaseAddress = baseAddress ?? DefaultBaseAddress;
        _http.Timeout = TimeSpan.FromSeconds(20);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SnapDo/5");
    }

    public string Name => "Todoist";

    public string? ProjectId { get; }

    public bool AddSourceLabel { get; }

    public async Task<string> CreateTaskAsync(TaskItem task, CancellationToken ct = default)
    {
        var (content, description) = BuildContent(task);
        var body = new CreateTaskRequest(content, description, ProjectId, BuildLabels(task));
        var created = await SendAsync<IdOnly>(HttpMethod.Post, "tasks", body, ct);
        return created?.Id ?? throw new SyncException(SyncFailure.Rejected, "Todoist returned no task id.");
    }

    public async Task SetCompletedAsync(string remoteId, bool completed, CancellationToken ct = default)
    {
        var path = $"tasks/{Uri.EscapeDataString(remoteId)}/{(completed ? "close" : "reopen")}";
        await SendAsync<object>(HttpMethod.Post, path, null, ct);
    }

    /// <summary>Replaces the title and description; labels and project are left as they are.</summary>
    public async Task UpdateTaskAsync(string remoteId, TaskItem task, CancellationToken ct = default)
    {
        var (content, description) = BuildContent(task);
        await SendAsync<object>(HttpMethod.Post, $"tasks/{Uri.EscapeDataString(remoteId)}",
            new UpdateTaskRequest(content, description), ct);
    }

    public async Task DeleteTaskAsync(string remoteId, CancellationToken ct = default)
    {
        await SendAsync<object>(HttpMethod.Delete, $"tasks/{Uri.EscapeDataString(remoteId)}", null, ct);
    }

    public async Task<IReadOnlySet<string>> GetOpenIdsAsync(IReadOnlyCollection<string> remoteIds, CancellationToken ct = default)
    {
        var open = new HashSet<string>(StringComparer.Ordinal);
        foreach (var batch in remoteIds.Distinct().Chunk(IdsPerRequest))
        {
            var ids = Uri.EscapeDataString(string.Join(',', batch));
            await foreach (var task in PagesAsync<IdOnly>($"tasks?ids={ids}", ct))
            {
                open.Add(task.Id);
            }
        }
        return open;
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

    /// <summary>
    /// Todoist content is the task title, so keep it to the first line (max 500 chars).
    /// The rest of the text and where it came from go into the description.
    /// </summary>
    public static (string Content, string? Description) BuildContent(TaskItem task)
    {
        var text = task.Text.Replace("\r\n", "\n").Trim();
        var newline = text.IndexOf('\n');
        var content = newline < 0 ? text : text[..newline].TrimEnd();
        var rest = newline < 0 ? string.Empty : text[(newline + 1)..].Trim();

        if (content.Length > MaxContentLength)
        {
            rest = (content[(MaxContentLength - 1)..] + (rest.Length > 0 ? "\n" + rest : string.Empty)).Trim();
            content = content[..(MaxContentLength - 1)].TrimEnd() + "…";
        }

        var description = new StringBuilder(rest);
        if (task.Source is { } source)
        {
            if (description.Length > 0)
            {
                description.Append("\n\n");
            }
            description.Append("From ").Append(source.Label);
            if (source.Url is { } url)
            {
                description.Append('\n').Append(url);
            }
        }
        if (description.Length > 0)
        {
            description.Append("\n\n");
        }
        description.Append("Captured with SnapDo");
        return (content, description.ToString());
    }

    /// <summary>The source label for a captured task ("slack", "clickup"…), or null when off or typed by hand.</summary>
    public List<string>? BuildLabels(TaskItem task)
    {
        if (!AddSourceLabel || task.Source is null || task.Source.IsEmpty)
        {
            return null;
        }
        var tag = SourceTag.For(task.Source);
        return tag.Key == SourceTag.ManualKey ? null : [tag.Key];
    }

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

    private async Task<T?> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        }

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
                    new SyncException(SyncFailure.RateLimited, "Todoist rate limit reached. SnapDo will retry later."),
                >= HttpStatusCode.InternalServerError =>
                    new SyncException(SyncFailure.Unavailable, $"Todoist is having problems ({(int)response.StatusCode})."),
                _ => new SyncException(SyncFailure.Rejected, $"Todoist rejected the request ({(int)response.StatusCode}): {detail}"),
            };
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

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    private sealed record CreateTaskRequest(string Content, string? Description, string? ProjectId, List<string>? Labels);

    private sealed record UpdateTaskRequest(string Content, string? Description);

    private sealed record IdOnly(string Id);

    private sealed record Page<T>(List<T>? Results, string? NextCursor);

    private sealed record UserDto(string Id, string? FullName);

    private sealed record ProjectDto(string Id, string Name, bool InboxProject, bool IsArchived, bool IsDeleted);
}
