using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SnapDo.Stores;

/// <summary>
/// Uploads and publishes an existing Chrome Web Store item through the Chrome Web Store API v2,
/// signed in as a Google Cloud service account that was added to the publisher's dashboard.
/// The first version of an item can only be uploaded by hand in the developer dashboard.
/// </summary>
public sealed class ChromeWebStoreClient
{
    public const string Scope = "https://www.googleapis.com/auth/chromewebstore";
    public static readonly Uri DefaultApiBase = new("https://chromewebstore.googleapis.com/");

    private readonly HttpClient _http;
    private readonly Func<TimeSpan, Task> _delay;

    public ChromeWebStoreClient(HttpMessageHandler? handler = null, Uri? apiBase = null, Func<TimeSpan, Task>? delay = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = apiBase ?? DefaultApiBase;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SnapDo-release/1.0");
        _delay = delay ?? (t => Task.Delay(t));
    }

    /// <summary>Exchanges a service account key (the JSON file Google Cloud gives) for an access token.</summary>
    public async Task<string> SignInAsync(string serviceAccountJson, DateTimeOffset now, CancellationToken ct = default)
    {
        using var key = JsonDocument.Parse(serviceAccountJson);
        var email = key.RootElement.GetProperty("client_email").GetString()
            ?? throw new StoreException("The service account key has no client_email.");
        var pem = key.RootElement.GetProperty("private_key").GetString()
            ?? throw new StoreException("The service account key has no private_key.");
        var tokenUri = key.RootElement.TryGetProperty("token_uri", out var t) && t.GetString() is { Length: > 0 } uri
            ? uri : "https://oauth2.googleapis.com/token";

        var assertion = CreateAssertion(email, pem, tokenUri, now);
        using var response = await _http.PostAsync(tokenUri, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
            ["assertion"] = assertion,
        }), ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new StoreException($"Google sign-in failed ({(int)response.StatusCode}): {body}");
        }
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("access_token").GetString()
            ?? throw new StoreException("Google sign-in returned no access token.");
    }

    /// <summary>A signed JWT (RS256) asking for the Chrome Web Store scope.</summary>
    public static string CreateAssertion(string email, string privateKeyPem, string audience, DateTimeOffset now)
    {
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
        var claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = email,
            scope = Scope,
            aud = audience,
            iat = now.ToUnixTimeSeconds(),
            exp = now.AddMinutes(30).ToUnixTimeSeconds(),
        }));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        var signature = rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{claims}.{Base64Url(signature)}";
    }

    /// <summary>Uploads the zip as the item's new draft and waits until the store has processed it.</summary>
    public async Task UploadAsync(string token, string publisherId, string extensionId, byte[] zip, CancellationToken ct = default)
    {
        var item = $"publishers/{publisherId}/items/{extensionId}";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"upload/v2/{item}:upload")
        {
            Content = new ByteArrayContent(zip),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        var state = Property(await SendAsync(request, token, ct), "uploadState");

        // Large packages are processed in the background: wait for them.
        for (var attempt = 0; state is "IN_PROGRESS" or "UPLOAD_IN_PROGRESS" && attempt < 30; attempt++)
        {
            await _delay(TimeSpan.FromSeconds(5));
            using var status = new HttpRequestMessage(HttpMethod.Get, $"v2/{item}:fetchStatus");
            state = Property(await SendAsync(status, token, ct), "lastAsyncUploadState");
        }
        if (state != "SUCCEEDED")
        {
            throw new StoreException($"The Chrome Web Store didn't accept the package (upload state: {state ?? "unknown"}).");
        }
    }

    /// <summary>Submits the uploaded draft for review; it's published when the review passes. Returns the item's state.</summary>
    public async Task<string?> PublishAsync(string token, string publisherId, string extensionId, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"v2/publishers/{publisherId}/items/{extensionId}:publish")
        {
            Content = new StringContent("""{"publishType":"DEFAULT_PUBLISH"}""", Encoding.UTF8, "application/json"),
        };
        return Property(await SendAsync(request, token, ct), "state");
    }

    private async Task<string> SendAsync(HttpRequestMessage request, string token, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new StoreException($"Chrome Web Store: {request.Method} {request.RequestUri} failed ({(int)response.StatusCode}): {body}");
        }
        return body;
    }

    private static string? Property(string json, string name)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public sealed class StoreException(string message) : Exception(message);
