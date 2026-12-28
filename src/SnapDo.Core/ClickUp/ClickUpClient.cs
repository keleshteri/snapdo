using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapDo.Core.ClickUp;

/// <summary>A ClickUp problem; the message is meant for the user.</summary>
public sealed class ClickUpException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>True if the token was refused (wrong, revoked or expired).</summary>
    public bool Unauthorized { get; init; }
}

public sealed record ClickUpUser(long Id, string Name, string? Email);

public sealed record ClickUpWorkspace(string Id, string Name);

/// <summary>A ClickUp task, as SnapDo needs it.</summary>
public sealed record ClickUpTask(
    string Id,
    string Name,
    string Status,
    bool IsClosed,
    DateTimeOffset? Due,
    bool DueHasTime,
    string? Url,
    string? ListName,
    DateTimeOffset? UpdatedAt);

/// <summary>Talks to the ClickUp API (v2) with a personal API token. Read-only.</summary>
public sealed class ClickUpClient : IDisposable
{
    public static readonly Uri DefaultApiBase = new("https://api.clickup.com/api/v2/");

    /// <summary>ClickUp returns at most this many tasks per page.</summary>
    public const int PageSize = 100;

    private const int MaxPages = 50;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private readonly HttpClient _http;

    public ClickUpClient(string token, HttpMessageHandler? handler = null, Uri? apiBase = null, string? userAgent = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = apiBase ?? DefaultApiBase;
        _http.Timeout = TimeSpan.FromSeconds(30);
        // Personal tokens go in the Authorization header as they are (no "Bearer").
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", token.Trim());
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent ?? "SnapDo");
    }

    /// <summary>True if the text looks like a personal API token (pk_…).</summary>
    public static bool LooksLikeToken(string? token) =>
        token is not null && token.Trim().StartsWith("pk_", StringComparison.Ordinal) && token.Trim().Length > 10
        && !token.Trim().Any(char.IsWhiteSpace);

    public async Task<ClickUpUser> GetUserAsync(CancellationToken ct = default)
    {
        var dto = await GetAsync<UserResponse>("user", ct);
        return dto.User is { } u
            ? new ClickUpUser(u.Id, u.Username ?? u.Email ?? $"User {u.Id}", u.Email)
            : throw new ClickUpException("ClickUp sent an unexpected answer.");
    }

    public async Task<IReadOnlyList<ClickUpWorkspace>> GetWorkspacesAsync(CancellationToken ct = default)
    {
        var dto = await GetAsync<TeamsResponse>("team", ct);
        return (dto.Teams ?? []).Where(t => t.Id is not null).Select(t => new ClickUpWorkspace(t.Id!, t.Name ?? t.Id!)).ToList();
    }

    /// <summary>Tasks assigned to <paramref name="userId"/> in a workspace, every page.</summary>
    /// <param name="updatedAfter">Only tasks changed after this (null: all).</param>
    /// <param name="includeClosed">Also closed/done tasks (needed to notice tasks being finished).</param>
    public async Task<IReadOnlyList<ClickUpTask>> GetAssignedTasksAsync(string workspaceId, long userId,
        DateTimeOffset? updatedAfter, bool includeClosed, CancellationToken ct = default)
    {
        var tasks = new List<ClickUpTask>();
        for (var page = 0; page < MaxPages; page++)
        {
            var url = $"team/{Uri.EscapeDataString(workspaceId)}/task?page={page}&order_by=updated&subtasks=true"
                      + $"&include_closed={(includeClosed ? "true" : "false")}"
                      + $"&assignees%5B%5D={userId.ToString(CultureInfo.InvariantCulture)}"
                      + (updatedAfter is { } after ? $"&date_updated_gt={after.ToUnixTimeMilliseconds()}" : string.Empty);
            var dto = await GetAsync<TasksResponse>(url, ct);
            var batch = dto.Tasks ?? [];
            tasks.AddRange(batch.Where(t => t.Id is not null && t.Name is not null).Select(ToTask));
            if (dto.LastPage == true || batch.Count < PageSize)
            {
                break;
            }
        }
        return tasks;
    }

    private static ClickUpTask ToTask(TaskDto t)
    {
        DateTimeOffset? due = long.TryParse(t.DueDate, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : null;
        DateTimeOffset? updated = long.TryParse(t.DateUpdated, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ums)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ums)
            : null;
        var type = t.Status?.Type?.ToLowerInvariant();
        return new ClickUpTask(t.Id!, t.Name!.Trim(), t.Status?.Status ?? string.Empty, type is "closed" or "done",
            due, DueHasTime(due, t.DueDateTime), t.Url, t.List?.Name, updated);
    }

    /// <summary>
    /// ClickUp says whether a due date has a time (due_date_time) on some answers only. Without it, a date-only due
    /// date shows up at local midnight or 04:00 (ClickUp's own placeholder), anything else has a time.
    /// </summary>
    public static bool DueHasTime(DateTimeOffset? due, bool? dueDateTime)
    {
        if (due is null)
        {
            return false;
        }
        if (dueDateTime is { } explicitValue)
        {
            return explicitValue;
        }
        var local = due.Value.ToLocalTime().TimeOfDay;
        return local != TimeSpan.Zero && local != TimeSpan.FromHours(4);
    }

    private async Task<T> GetAsync<T>(string url, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(url, ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                throw new ClickUpException("ClickUp didn't accept the API token. Check it, or make a new one in ClickUp.")
                {
                    Unauthorized = true,
                };
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new ClickUpException("ClickUp asked SnapDo to slow down. It will try again later.");
            }
            if (!response.IsSuccessStatusCode)
            {
                throw new ClickUpException($"ClickUp answered {(int)response.StatusCode}.");
            }
            return await response.Content.ReadFromJsonAsync<T>(Json, ct)
                   ?? throw new ClickUpException("ClickUp sent an empty answer.");
        }
        catch (HttpRequestException ex)
        {
            throw new ClickUpException("Can't reach ClickUp. Check your internet connection.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ClickUpException("ClickUp didn't respond in time.", ex);
        }
        catch (JsonException ex)
        {
            throw new ClickUpException("ClickUp sent an answer SnapDo couldn't read.", ex);
        }
    }

    public void Dispose() => _http.Dispose();

    private sealed record UserResponse(UserDto? User);
    private sealed record UserDto(long Id, string? Username, string? Email);
    private sealed record TeamsResponse(List<TeamDto>? Teams);
    private sealed record TeamDto(string? Id, string? Name);
    private sealed record TasksResponse(List<TaskDto>? Tasks, bool? LastPage);
    private sealed record TaskDto(string? Id, string? Name, StatusDto? Status, string? DueDate, bool? DueDateTime,
        string? Url, NamedDto? List, string? DateUpdated);
    private sealed record StatusDto(string? Status, string? Type);
    private sealed record NamedDto(string? Name);
}
