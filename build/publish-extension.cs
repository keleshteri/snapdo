#:project ../libs/core/SnapDo.Core.csproj
#:project ../libs/stores/SnapDo.Stores.csproj

// Sends a new version of the browser extension to the Chrome Web Store and Microsoft Edge Add-ons:
// uploads the zip from build/pack-extension.cs, then submits it for review (it goes live when that passes).
//   dotnet run build/publish-extension.cs -- <extension zip> [--dry-run]
// Store IDs come from apps/extension/store.json. Credentials come from environment variables
// (the release workflow passes repository secrets):
//   CHROME_SERVICE_ACCOUNT_KEY   the Google Cloud service account's JSON key
//   EDGE_CLIENT_ID, EDGE_API_KEY  from Partner Center → Microsoft Edge → Publish API
// A store without IDs or credentials is skipped. Exit code 1 if a store that was tried failed.

using SnapDo.Core.Browser;
using SnapDo.Stores;

if (args.Length is < 1 or > 2 || (args.Length == 2 && args[1] != "--dry-run"))
{
    Console.Error.WriteLine("Usage: dotnet run build/publish-extension.cs -- <extension zip> [--dry-run]");
    return 2;
}
var zipPath = Path.GetFullPath(args[0]);
var dryRun = args.Length == 2;
var zip = File.ReadAllBytes(zipPath);
var store = ExtensionStore.Current;
var failed = false;
string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

// Chrome Web Store
if (store.ChromePublisherId is null || store.ChromeExtensionId is null)
{
    Console.WriteLine("Chrome Web Store: skipped (no chrome.extensionId in apps/extension/store.json yet).");
}
else if (Env("CHROME_SERVICE_ACCOUNT_KEY") is not { } chromeKey)
{
    Console.WriteLine("Chrome Web Store: skipped (no CHROME_SERVICE_ACCOUNT_KEY).");
}
else if (dryRun)
{
    Console.WriteLine($"Chrome Web Store: would upload {Path.GetFileName(zipPath)} to item {store.ChromeExtensionId} and submit it.");
}
else
{
    try
    {
        var chrome = new ChromeWebStoreClient();
        var token = await chrome.SignInAsync(chromeKey, DateTimeOffset.UtcNow);
        await chrome.UploadAsync(token, store.ChromePublisherId, store.ChromeExtensionId, zip);
        var state = await chrome.PublishAsync(token, store.ChromePublisherId, store.ChromeExtensionId);
        Console.WriteLine($"Chrome Web Store: uploaded and submitted for review ({state ?? "state unknown"}).");
    }
    catch (Exception ex) when (ex is StoreException or HttpRequestException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException or ArgumentException)
    {
        Console.Error.WriteLine($"Chrome Web Store: FAILED: {ex.Message}");
        failed = true;
    }
}

// Microsoft Edge Add-ons
if (store.EdgeProductId is null)
{
    Console.WriteLine("Edge Add-ons: skipped (no edge.productId in apps/extension/store.json yet).");
}
else if (Env("EDGE_CLIENT_ID") is not { } clientId || Env("EDGE_API_KEY") is not { } apiKey)
{
    Console.WriteLine("Edge Add-ons: skipped (no EDGE_CLIENT_ID / EDGE_API_KEY).");
}
else if (dryRun)
{
    Console.WriteLine($"Edge Add-ons: would upload {Path.GetFileName(zipPath)} to product {store.EdgeProductId} and submit it.");
}
else
{
    try
    {
        var edge = new EdgeAddonsClient(clientId, apiKey);
        await edge.UploadAsync(store.EdgeProductId, zip);
        await edge.PublishAsync(store.EdgeProductId, $"Automated update from {Path.GetFileName(zipPath)}. Source: https://github.com/keleshteri/snapdo");
        Console.WriteLine("Edge Add-ons: uploaded and submitted for certification.");
    }
    catch (Exception ex) when (ex is StoreException or HttpRequestException or System.Text.Json.JsonException)
    {
        Console.Error.WriteLine($"Edge Add-ons: FAILED: {ex.Message}");
        failed = true;
    }
}

return failed ? 1 : 0;
