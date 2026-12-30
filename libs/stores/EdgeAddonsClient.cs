using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SnapDo.Stores;

/// <summary>
/// Updates an existing Microsoft Edge Add-ons product through the Add-ons API v1.1
/// (Partner Center → Microsoft Edge → Publish API gives the client ID and API key).
/// The first version of a product can only be submitted by hand in Partner Center.
/// </summary>
public sealed class EdgeAddonsClient
{
    public static readonly Uri DefaultApiBase = new("https://api.addons.microsoftedge.microsoft.com/");

    private readonly HttpClient _http;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly string _clientId;
    private readonly string _apiKey;

    public EdgeAddonsClient(string clientId, string apiKey, HttpMessageHandler? handler = null, Uri? apiBase = null,
        Func<TimeSpan, Task>? delay = null)
    {
        _clientId = clientId;
        _apiKey = apiKey;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = apiBase ?? DefaultApiBase;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SnapDo-release/1.0");
        _delay = delay ?? (t => Task.Delay(t));
    }

    /// <summary>Replaces the product's draft package with the zip and waits until it's processed.</summary>
    public async Task UploadAsync(string productId, byte[] zip, CancellationToken ct = default)
    {
        var content = new ByteArrayContent(zip);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        var operation = await StartAsync($"v1/products/{productId}/submissions/draft/package", content, ct);
        await WaitAsync($"v1/products/{productId}/submissions/draft/package/operations/{operation}", "upload", ct);
    }

    /// <summary>Submits the draft for certification; it's published when that passes.</summary>
    public async Task PublishAsync(string productId, string notes, CancellationToken ct = default)
    {
        var content = new StringContent(JsonSerializer.Serialize(new { notes }), Encoding.UTF8, "application/json");
        var operation = await StartAsync($"v1/products/{productId}/submissions", content, ct);
        await WaitAsync($"v1/products/{productId}/submissions/operations/{operation}", "submission", ct);
    }

    /// <summary>Starts an operation (202 Accepted) and returns its ID, from the Location header.</summary>
    private async Task<string> StartAsync(string path, HttpContent content, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Post, path);
        request.Content = content;
        using var response = await _http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode != HttpStatusCode.Accepted)
        {
            throw new StoreException($"Edge Add-ons: POST {path} failed ({(int)response.StatusCode}): {body}");
        }
        var location = response.Headers.Location?.OriginalString;
        if (string.IsNullOrWhiteSpace(location))
        {
            throw new StoreException($"Edge Add-ons: POST {path} returned no operation ID.");
        }
        return location.TrimEnd('/').Split('/')[^1];
    }

    private async Task WaitAsync(string path, string what, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            using var request = Request(HttpMethod.Get, path);
            using var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new StoreException($"Edge Add-ons: checking the {what} failed ({(int)response.StatusCode}): {body}");
            }
            using var doc = JsonDocument.Parse(body);
            var status = doc.RootElement.TryGetProperty("status", out var s) ? s.GetString() : null;
            switch (status)
            {
                case "Succeeded":
                    return;
                case "InProgress":
                    await _delay(TimeSpan.FromSeconds(5));
                    continue;
                default:
                    throw new StoreException($"Edge Add-ons: the {what} {status?.ToLowerInvariant() ?? "failed"}: {body}");
            }
        }
        throw new StoreException($"Edge Add-ons: the {what} was still in progress after 5 minutes.");
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("ApiKey", _apiKey);
        request.Headers.Add("X-ClientID", _clientId);
        return request;
    }
}
