using SnapDo.Core;
using SnapDo.Core.Voice;
using Xunit;

namespace SnapDo.Tests;

public class VoicePolishTests
{
    private const char Z = PersianText.HalfSpace;

    // ---- Persian clean-up -----------------------------------------------

    [Fact]
    public void Persian_ArabicLettersBecomePersian()
    {
        Assert.Equal("یک کتاب کوچک", PersianText.Clean("يك كتاب كوچك"));
        Assert.Equal("مصطفی", PersianText.Clean("مصطفى"));
    }

    [Theory]
    [InlineData("می خواهم بروم", "می‌خواهم بروم")]
    [InlineData("فردا نمی آیم", "فردا نمی‌آیم")]
    [InlineData("کتاب ها را بیاور", "کتاب‌ها را بیاور")]
    [InlineData("دوست هایم آمدند", "دوست‌هایم آمدند")]
    [InlineData("این بزرگ تر است", "این بزرگ‌تر است")]
    [InlineData("بهترین روز", "بهترین روز")]          // already one word
    [InlineData("خانه ای بزرگ", "خانه‌ای بزرگ")]
    [InlineData("که ای کاش", "که ای کاش")]             // «که» is a word of its own
    [InlineData("گزارش ماهانه را بفرست", "گزارش ماهانه را بفرست")] // nothing to do
    public void Persian_HalfSpaces(string spoken, string expected)
    {
        Assert.Equal(expected, PersianText.Clean(spoken));
    }

    [Fact]
    public void Persian_AlreadyCorrectTextIsLeftAlone()
    {
        var text = $"می{Z}خواهم کتاب{Z}ها را بخوانم.";
        Assert.Equal(text, PersianText.Clean(text));
    }

    // ---- Word fixes -------------------------------------------------------

    [Fact]
    public void Fixes_ParseAndApply()
    {
        var fixes = VoiceReplacements.Parse("snap do → SnapDo\nclick up => ClickUp\n\nno arrow here\n kaleshteri -> Keleshteri ");
        Assert.Equal(3, fixes.Count);
        Assert.Equal("Add SnapDo task to ClickUp for Keleshteri", fixes.Apply("Add snap do task to Click Up for kaleshteri"));
    }

    [Fact]
    public void Fixes_WholeWordsOnly()
    {
        var fixes = VoiceReplacements.Parse("cat → dog");
        Assert.Equal("dog catalog concat dog.", fixes.Apply("cat catalog concat Cat."));
    }

    [Fact]
    public void Fixes_LongestFirstAndFlexibleSpaces()
    {
        var fixes = VoiceReplacements.Parse("snap do → SnapDo\nsnap do app → the SnapDo app");
        Assert.Equal("open the SnapDo app and SnapDo", fixes.Apply("open snap   do app and snap do"));
    }

    [Fact]
    public void Fixes_WorkInPersianAndCanDelete()
    {
        var fixes = VoiceReplacements.Parse("اسنپ دو → SnapDo\num → ");
        Assert.Equal("به SnapDo بگو", fixes.Apply("به اسنپ دو بگو"));
        Assert.Equal("call the dentist", fixes.Apply("call um the dentist"));
    }

    [Fact]
    public void Fixes_DollarSignsAreLiteral()
    {
        Assert.Equal("costs $5", VoiceReplacements.Parse("five dollars → $5").Apply("costs five dollars"));
    }

    [Fact]
    public void Fixes_RoundTripThroughSettings()
    {
        var store = NewStore(out var dir);
        try
        {
            VoiceReplacements.Parse("b → B\na -> A").Save(store);
            Assert.Equal("a → A\nb → B", VoiceReplacements.Load(store).ToString());
            VoiceReplacements.None.Save(store);
            Assert.Null(store.GetSetting(VoiceReplacements.SettingKey));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Tidy_PersianCleanupOnlyForPersian()
    {
        var fixes = VoiceReplacements.None;
        var on = VoiceSettings.Default;
        Assert.Equal($"می{Z}روم", on.Tidy("می روم", VoiceLanguage.Persian, fixes));
        Assert.Equal("يك", on.Tidy("يك", VoiceLanguage.Arabic, fixes)); // Arabic keeps its letters
        Assert.Equal("می روم", (on with { PersianCleanup = false }).Tidy("می روم", VoiceLanguage.Persian, fixes));
    }

    [Fact]
    public void Settings_NewOptionsDefaultAndRoundTrip()
    {
        var store = NewStore(out var dir);
        try
        {
            var loaded = VoiceSettings.Load(store);
            Assert.True(loaded.PersianCleanup);
            Assert.False(loaded.QuietMedia);
            (loaded with { PersianCleanup = false, QuietMedia = true }).Save(store);
            loaded = VoiceSettings.Load(store);
            Assert.False(loaded.PersianCleanup);
            Assert.True(loaded.QuietMedia);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(VoiceMouseButton.None, true)]
    [InlineData(VoiceMouseButton.Back, true)]
    [InlineData(VoiceMouseButton.Forward, false)]
    [InlineData(VoiceMouseButton.Middle, false)]
    public void Settings_MouseButtonRoundTrip(VoiceMouseButton button, bool types)
    {
        var store = NewStore(out var dir);
        try
        {
            Assert.Equal(VoiceMouseButton.None, VoiceSettings.Load(store).MouseButton); // off unless chosen
            Assert.True(VoiceSettings.Load(store).MouseTypes);
            (VoiceSettings.Default with { MouseButton = button, MouseTypes = types }).Save(store);
            var loaded = VoiceSettings.Load(store);
            Assert.Equal(button, loaded.MouseButton);
            Assert.Equal(types, loaded.MouseTypes);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---- Recent dictations -----------------------------------------------

    [Fact]
    public void Recent_KeepsTheLastFiveNewestFirst()
    {
        var recent = new RecentDictations();
        foreach (var text in new[] { "one", "two", "three", "four", "five", "six", " " })
        {
            recent.Add(text);
        }
        Assert.Equal(["six", "five", "four", "three", "two"], recent.Items);
        recent.Add("four");
        Assert.Equal(["four", "six", "five", "three", "two"], recent.Items);
    }

    [Fact]
    public void Recent_Preview()
    {
        Assert.Equal("a b", RecentDictations.Preview("a\r\nb"));
        Assert.Equal("123456789…", RecentDictations.Preview("1234567890123", 10));
    }

    private static TaskStore NewStore(out string dir)
    {
        dir = Path.Combine(Path.GetTempPath(), "snapdo-polish-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = new TaskStore(Path.Combine(dir, "tasks.db"));
        store.Initialize();
        return store;
    }
}
