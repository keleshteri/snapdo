using SnapDo.Core;

namespace SnapDo.Tests;

public class HotkeyGestureTests
{
    [Fact]
    public void Defaults_AreCtrlAltT_AndCtrlAltShiftT()
    {
        Assert.Equal("Ctrl+Alt+T", HotkeyGesture.DefaultAdd.ToString());
        Assert.Equal("Ctrl+Alt+Shift+T", HotkeyGesture.DefaultSave.ToString());
        Assert.Equal(0x0003u, (uint)HotkeyGesture.DefaultAdd.Modifiers); // MOD_ALT | MOD_CONTROL
    }

    [Theory]
    [InlineData("Ctrl+Alt+T", "Ctrl+Alt+T")]
    [InlineData("alt + ctrl + t", "Ctrl+Alt+T")]
    [InlineData("Win+Shift+S", "Shift+Win+S")]
    [InlineData("Ctrl+F12", "Ctrl+F12")]
    [InlineData("F9", "F9")]
    [InlineData("Ctrl+Alt+Space", "Ctrl+Alt+Space")]
    [InlineData("Ctrl+Alt+5", "Ctrl+Alt+5")]
    [InlineData("Control+Alt+/", "Ctrl+Alt+/")]
    public void Parse_RoundTrips(string text, string expected) =>
        Assert.Equal(expected, HotkeyGesture.Parse(text)?.ToString());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("T")]            // plain key would break typing
    [InlineData("Shift+T")]      // so would Shift+key
    [InlineData("Ctrl+Alt")]     // no main key
    [InlineData("Ctrl+Alt+Esc")] // key not allowed
    [InlineData("Hyper+T")]      // unknown modifier
    [InlineData("Ctrl++")]
    public void Parse_RejectsInvalid(string? text) => Assert.Null(HotkeyGesture.Parse(text));

    [Fact]
    public void Problem_ExplainsWhatIsMissing()
    {
        Assert.Contains("Ctrl, Alt or Win", new HotkeyGesture(HotkeyModifiers.Shift, 'A').Problem);
        Assert.Contains("letter, digit", new HotkeyGesture(HotkeyModifiers.Ctrl, 0x1B).Problem); // Esc
        Assert.Null(new HotkeyGesture(HotkeyModifiers.None, 0x78).Problem); // F9 alone is fine
    }

    [Fact]
    public void Load_UsesSavedValue_OrFallsBackToDefault()
    {
        var path = Path.Combine(Path.GetTempPath(), $"snapdo-hotkey-{Guid.NewGuid():N}.db");
        try
        {
            var store = new TaskStore(path);
            store.Initialize();
            Assert.Equal(HotkeyGesture.DefaultAdd, HotkeyGesture.Load(store, HotkeyGesture.AddSettingKey, HotkeyGesture.DefaultAdd));

            store.SetSetting(HotkeyGesture.AddSettingKey, "Ctrl+Shift+Space");
            Assert.Equal("Ctrl+Shift+Space", HotkeyGesture.Load(store, HotkeyGesture.AddSettingKey, HotkeyGesture.DefaultAdd).ToString());

            store.SetSetting(HotkeyGesture.AddSettingKey, "garbage");
            Assert.Equal(HotkeyGesture.DefaultAdd, HotkeyGesture.Load(store, HotkeyGesture.AddSettingKey, HotkeyGesture.DefaultAdd));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}

public class StartupRegistrationTests
{
    private sealed class FakeRunList : IRunList
    {
        public Dictionary<string, string> Entries { get; } = new();
        public string? Get(string name) => Entries.GetValueOrDefault(name);
        public void Set(string name, string commandLine) => Entries[name] = commandLine;
        public void Remove(string name) => Entries.Remove(name);
    }

    private readonly FakeRunList _run = new();

    [Fact]
    public void EnableAndDisable()
    {
        var startup = new StartupRegistration(_run, @"C:\Tools\SnapDo\SnapDo.exe");
        Assert.False(startup.IsEnabled);

        startup.Enable();
        Assert.True(startup.IsEnabled);
        Assert.Equal("\"C:\\Tools\\SnapDo\\SnapDo.exe\" --startup", _run.Entries["SnapDo"]);

        startup.Disable();
        Assert.False(startup.IsEnabled);
        Assert.Empty(_run.Entries);
    }

    [Fact]
    public void Repair_FollowsAMovedExe_ButNeverTurnsItOn()
    {
        Assert.False(new StartupRegistration(_run, @"D:\New\SnapDo.exe").Repair());
        Assert.Empty(_run.Entries);

        new StartupRegistration(_run, @"C:\Old\SnapDo.exe").Enable();
        var moved = new StartupRegistration(_run, @"D:\New\SnapDo.exe");

        Assert.True(moved.Repair());
        Assert.Equal(moved.CommandLine, _run.Entries["SnapDo"]);
        Assert.False(moved.Repair()); // already right
    }
}
