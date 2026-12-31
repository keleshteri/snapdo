using System.Net;
using System.Text;

namespace SnapDo.Tests;

/// <summary>Records requests and replies with queued responses.</summary>
internal sealed class RecordingHandler : HttpMessageHandler
{
    public List<(HttpMethod Method, string Url, string? Auth, string? Body)> Requests { get; } = new();

    /// <summary>Each request's headers (content headers included), by name.</summary>
    public List<Dictionary<string, string>> Headers { get; } = new();

    public Queue<HttpResponseMessage> Responses { get; } = new();

    public void Reply(HttpStatusCode status, string? json = null) =>
        Responses.Enqueue(new HttpResponseMessage(status)
        {
            Content = json is null ? null : new StringContent(json, Encoding.UTF8, "application/json"),
        });

    /// <summary>202 Accepted with a Location header, how long-running operations start.</summary>
    public void ReplyAccepted(string location) =>
        Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Accepted)
        {
            Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) },
            Content = new StringContent(""),
        });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
        var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        Headers.Add(headers);
        return Responses.Dequeue();
    }
}
