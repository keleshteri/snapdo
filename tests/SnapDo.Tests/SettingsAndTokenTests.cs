using SnapDo.Core;
using SnapDo.Core.Sync;

namespace SnapDo.Tests;

public sealed class SettingsAndTokenTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"snapdo-settings-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Settings_SetGetOverwriteRemove()
    {
        var store = new TaskStore(Path.Combine(_dir, "tasks.db"));
        store.Initialize();

        Assert.Null(store.GetSetting("k"));
        store.SetSetting("k", "1");
        store.SetSetting("k", "2");
        Assert.Equal("2", store.GetSetting("k"));
        store.SetSetting("k", null);
        Assert.Null(store.GetSetting("k"));
    }

    [Fact]
    public void Token_IsEncryptedOnDisk_AndRoundTrips()
    {
        var path = Path.Combine(_dir, "todoist.token");
        var tokens = new TokenStore(path);

        tokens.Save("  0123456789abcdef  ");

        Assert.True(tokens.HasToken);
        Assert.Equal("0123456789abcdef", tokens.Load());
        Assert.DoesNotContain("0123456789abcdef", File.ReadAllText(path));

        tokens.Delete();
        Assert.False(tokens.HasToken);
        Assert.Null(tokens.Load());
    }
}
