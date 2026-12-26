using System.Net;
using System.Text;

namespace SnapDo.Tests;

/// <summary>Records requests and replies with queued responses.</summary>
internal sealed class RecordingHandler : HttpMessageHandler
{
    public List<(HttpMethod Method, string Url, string? Auth, string? Body)> Requests { get; } = new();
    public Queue<HttpResponseMessage> Responses { get; } = new();

    public void Reply(HttpStatusCode status, string? json = null) =>
        Responses.Enqueue(new HttpResponseMessage(status)
        {
            Content = json is null ? null : new StringContent(json, Encoding.UTF8, "application/json"),
        });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
        return Responses.Dequeue();
    }
}
