using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SnapDo.Stores;

namespace SnapDo.Tests;

public sealed class StorePublishingTests
{
    private const string Publisher = "e68a0a97-e3de-4372-a80b-adafe85f73fd";
    private const string Item = "abcdefghijklmnopabcdefghijklmnop";
    private static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04, 1, 2, 3];

    private readonly RecordingHandler _handler = new();
    private readonly List<TimeSpan> _waits = new();

    private ChromeWebStoreClient Chrome() =>
        new(_handler, new Uri("https://cws.test/"), t => { _waits.Add(t); return Task.CompletedTask; });

    private EdgeAddonsClient Edge() =>
        new("client-1", "key-1", _handler, new Uri("https://edge.test/"), t => { _waits.Add(t); return Task.CompletedTask; });

    // ---- Chrome Web Store -----------------------------------------------------

    [Fact]
    public void Assertion_IsAJwtSignedWithTheServiceAccountKey()
    {
        using var rsa = RSA.Create(2048);
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

        var jwt = ChromeWebStoreClient.CreateAssertion("bot@p.iam.gserviceaccount.com", rsa.ExportPkcs8PrivateKeyPem(), "https://oauth2.googleapis.com/token", now);

        var parts = jwt.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.True(rsa.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), FromBase64Url(parts[2]),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        using var header = JsonDocument.Parse(FromBase64Url(parts[0]));
        Assert.Equal("RS256", header.RootElement.GetProperty("alg").GetString());
        using var claims = JsonDocument.Parse(FromBase64Url(parts[1]));
        Assert.Equal("bot@p.iam.gserviceaccount.com", claims.RootElement.GetProperty("iss").GetString());
        Assert.Equal(ChromeWebStoreClient.Scope, claims.RootElement.GetProperty("scope").GetString());
        Assert.Equal("https://oauth2.googleapis.com/token", claims.RootElement.GetProperty("aud").GetString());
        Assert.Equal(1_800_000_000, claims.RootElement.GetProperty("iat").GetInt64());
        Assert.True(claims.RootElement.GetProperty("exp").GetInt64() is > 1_800_000_000 and <= 1_800_003_600);
    }

    [Fact]
    public async Task SignIn_ExchangesTheAssertionForAToken()
    {
        using var rsa = RSA.Create(2048);
        var key = JsonSerializer.Serialize(new
        {
            client_email = "bot@p.iam.gserviceaccount.com",
            private_key = rsa.ExportPkcs8PrivateKeyPem(),
            token_uri = "https://oauth.test/token",
        });
        _handler.Reply(HttpStatusCode.OK, """{"access_token":"ya29.token","expires_in":3599}""");

        var token = await Chrome().SignInAsync(key, DateTimeOffset.UtcNow);

        Assert.Equal("ya29.token", token);
        var (method, url, _, body) = Assert.Single(_handler.Requests);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("https://oauth.test/token", url);
        Assert.Contains("grant_type=urn%3Aietf%3Aparams%3Aoauth%3Agrant-type%3Ajwt-bearer", body);
        Assert.Contains("assertion=", body);
    }

    [Fact]
    public async Task SignIn_Failure_SaysWhy()
    {
        using var rsa = RSA.Create(2048);
        var key = JsonSerializer.Serialize(new { client_email = "bot@x", private_key = rsa.ExportPkcs8PrivateKeyPem() });
        _handler.Reply(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");

        var ex = await Assert.ThrowsAsync<StoreException>(() => Chrome().SignInAsync(key, DateTimeOffset.UtcNow));
        Assert.Contains("invalid_grant", ex.Message);
        Assert.Equal("https://oauth2.googleapis.com/token", _handler.Requests[0].Url);
    }

    [Fact]
    public async Task Upload_SendsTheZip_ToTheItem()
    {
        _handler.Reply(HttpStatusCode.OK, $$"""{"name":"publishers/{{Publisher}}/items/{{Item}}","itemId":"{{Item}}","crxVersion":"0.15.0","uploadState":"SUCCEEDED"}""");

        await Chrome().UploadAsync("tok", Publisher, Item, Zip);

        var (method, url, auth, _) = Assert.Single(_handler.Requests);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal($"https://cws.test/upload/v2/publishers/{Publisher}/items/{Item}:upload", url);
        Assert.Equal("Bearer tok", auth);
        Assert.Equal("application/zip", _handler.Headers[0]["Content-Type"]);
        Assert.Empty(_waits);
    }

    [Fact]
    public async Task Upload_InProgress_WaitsForTheStore()
    {
        _handler.Reply(HttpStatusCode.OK, """{"uploadState":"IN_PROGRESS"}""");
        _handler.Reply(HttpStatusCode.OK, """{"lastAsyncUploadState":"IN_PROGRESS"}""");
        _handler.Reply(HttpStatusCode.OK, """{"lastAsyncUploadState":"SUCCEEDED"}""");

        await Chrome().UploadAsync("tok", Publisher, Item, Zip);

        Assert.Equal(3, _handler.Requests.Count);
        Assert.Equal($"https://cws.test/v2/publishers/{Publisher}/items/{Item}:fetchStatus", _handler.Requests[1].Url);
        Assert.Equal(HttpMethod.Get, _handler.Requests[1].Method);
        Assert.Equal(2, _waits.Count);
    }

    [Theory]
    [InlineData("""{"uploadState":"FAILED"}""")]
    [InlineData("""{}""")]
    public async Task Upload_NotAccepted_Throws(string reply)
    {
        _handler.Reply(HttpStatusCode.OK, reply);

        await Assert.ThrowsAsync<StoreException>(() => Chrome().UploadAsync("tok", Publisher, Item, Zip));
    }

    [Fact]
    public async Task Upload_HttpError_IncludesTheStoresMessage()
    {
        _handler.Reply(HttpStatusCode.BadRequest, """{"error":{"message":"Version must be greater"}}""");

        var ex = await Assert.ThrowsAsync<StoreException>(() => Chrome().UploadAsync("tok", Publisher, Item, Zip));
        Assert.Contains("Version must be greater", ex.Message);
    }

    [Fact]
    public async Task Publish_SubmitsForReview()
    {
        _handler.Reply(HttpStatusCode.OK, $$"""{"itemId":"{{Item}}","state":"PENDING_REVIEW"}""");

        var state = await Chrome().PublishAsync("tok", Publisher, Item);

        Assert.Equal("PENDING_REVIEW", state);
        var (method, url, auth, body) = Assert.Single(_handler.Requests);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal($"https://cws.test/v2/publishers/{Publisher}/items/{Item}:publish", url);
        Assert.Equal("Bearer tok", auth);
        Assert.Contains("DEFAULT_PUBLISH", body);
    }

    // ---- Edge Add-ons ---------------------------------------------------------

    [Fact]
    public async Task Edge_Upload_StartsAnOperation_AndWaitsForIt()
    {
        const string product = "11111111-2222-3333-4444-555555555555";
        _handler.ReplyAccepted("op-42");
        _handler.Reply(HttpStatusCode.OK, """{"id":"op-42","status":"InProgress"}""");
        _handler.Reply(HttpStatusCode.OK, """{"id":"op-42","status":"Succeeded"}""");

        await Edge().UploadAsync(product, Zip);

        Assert.Equal(3, _handler.Requests.Count);
        Assert.Equal($"https://edge.test/v1/products/{product}/submissions/draft/package", _handler.Requests[0].Url);
        Assert.Equal(HttpMethod.Post, _handler.Requests[0].Method);
        Assert.Equal("application/zip", _handler.Headers[0]["Content-Type"]);
        Assert.Equal($"https://edge.test/v1/products/{product}/submissions/draft/package/operations/op-42", _handler.Requests[1].Url);
        Assert.All(_handler.Requests, r => Assert.Equal("ApiKey key-1", r.Auth));
        Assert.All(_handler.Headers, h => Assert.Equal("client-1", h["X-ClientID"]));
        Assert.Single(_waits);
    }

    [Fact]
    public async Task Edge_Publish_SubmitsWithNotes_AndFollowsAFullLocationUrl()
    {
        const string product = "11111111-2222-3333-4444-555555555555";
        _handler.ReplyAccepted($"https://edge.test/v1/products/{product}/submissions/operations/op-7");
        _handler.Reply(HttpStatusCode.OK, """{"id":"op-7","status":"Succeeded"}""");

        await Edge().PublishAsync(product, "Automated update");

        Assert.Equal($"https://edge.test/v1/products/{product}/submissions", _handler.Requests[0].Url);
        Assert.Contains("Automated update", _handler.Requests[0].Body);
        Assert.Equal($"https://edge.test/v1/products/{product}/submissions/operations/op-7", _handler.Requests[1].Url);
    }

    [Fact]
    public async Task Edge_FailedOperation_SaysWhy()
    {
        _handler.ReplyAccepted("op-1");
        _handler.Reply(HttpStatusCode.OK, """{"status":"Failed","errorCode":"InProgressSubmission","message":"A submission is in progress."}""");

        var ex = await Assert.ThrowsAsync<StoreException>(() => Edge().PublishAsync("p", "n"));
        Assert.Contains("InProgressSubmission", ex.Message);
    }

    [Fact]
    public async Task Edge_RefusedRequest_Throws()
    {
        _handler.Reply(HttpStatusCode.Unauthorized, """{"message":"Invalid API key"}""");

        var ex = await Assert.ThrowsAsync<StoreException>(() => Edge().UploadAsync("p", Zip));
        Assert.Contains("401", ex.Message);
    }

    private static byte[] FromBase64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
