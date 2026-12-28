using System.Text.Json;

namespace SnapDo.Core.ClickUp;

/// <summary>Encrypts secrets at rest. The app uses Windows DPAPI (current user); tests use a fake.</summary>
public interface ISecretProtector
{
    string Protect(string secret);

    /// <exception cref="System.Security.Cryptography.CryptographicException">It can't be decrypted (another user or PC).</exception>
    string Unprotect(string protectedSecret);
}

/// <summary>A connected ClickUp account. The token is stored separately, encrypted.</summary>
/// <param name="WriteBack">Send changes made in SnapDo (done, name, due date) back to ClickUp.</param>
public sealed record ClickUpAccount(
    string Id,
    long UserId,
    string UserName,
    string? Email,
    IReadOnlyList<ClickUpWorkspace> Workspaces,
    DateTimeOffset? LastSyncAt = null,
    string? LastError = null,
    bool WriteBack = true)
{
    public string Label => Email is null || Email == UserName ? UserName : $"{UserName} ({Email})";
}

/// <summary>The ClickUp accounts, saved in settings; tokens encrypted with <see cref="ISecretProtector"/>.</summary>
public sealed class ClickUpAccounts(TaskStore store, ISecretProtector protector)
{
    private const string AccountsKey = "clickup.accounts";
    private const string TokenPrefix = "clickup.token.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public IReadOnlyList<ClickUpAccount> All()
    {
        var json = store.GetSetting(AccountsKey);
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }
        try
        {
            return JsonSerializer.Deserialize<List<ClickUpAccount>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Adds an account, or replaces the one for the same ClickUp user (a new token for it).</summary>
    public ClickUpAccount Save(ClickUpUser user, IReadOnlyList<ClickUpWorkspace> workspaces, string token)
    {
        var accounts = All().ToList();
        var existing = accounts.FirstOrDefault(a => a.UserId == user.Id);
        var account = new ClickUpAccount(existing?.Id ?? Guid.NewGuid().ToString("N"), user.Id, user.Name, user.Email,
            workspaces, existing?.LastSyncAt, null);
        accounts.RemoveAll(a => a.UserId == user.Id);
        accounts.Add(account);
        store.SetSetting(TokenPrefix + account.Id, protector.Protect(token.Trim()));
        Write(accounts);
        return account;
    }

    public void Update(ClickUpAccount account)
    {
        var accounts = All().ToList();
        var i = accounts.FindIndex(a => a.Id == account.Id);
        if (i >= 0)
        {
            accounts[i] = account;
            Write(accounts);
        }
    }

    /// <summary>Saves what a sync learned (workspaces, time, error) without touching settings changed meanwhile.</summary>
    public void UpdateSyncState(ClickUpAccount account)
    {
        if (All().FirstOrDefault(a => a.Id == account.Id) is { } current)
        {
            Update(account with { WriteBack = current.WriteBack });
        }
    }

    public void Remove(string accountId)
    {
        Write(All().Where(a => a.Id != accountId).ToList());
        store.SetSetting(TokenPrefix + accountId, null);
        store.ForgetClickUpAccount(accountId);
    }

    /// <returns>The token, or null if there is none or it can't be decrypted (e.g. the database came from another PC).</returns>
    public string? TokenFor(string accountId)
    {
        var stored = store.GetSetting(TokenPrefix + accountId);
        if (stored is null)
        {
            return null;
        }
        try
        {
            return protector.Unprotect(stored);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private void Write(List<ClickUpAccount> accounts) =>
        store.SetSetting(AccountsKey, accounts.Count == 0 ? null : JsonSerializer.Serialize(accounts, Json));
}
