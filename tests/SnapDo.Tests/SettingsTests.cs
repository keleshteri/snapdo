using SnapDo.Core;

namespace SnapDo.Tests;

public sealed class SettingsTests : IDisposable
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
}
