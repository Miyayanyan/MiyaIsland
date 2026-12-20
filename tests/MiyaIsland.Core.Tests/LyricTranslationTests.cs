using MiyaIsland.Services;
namespace MiyaIsland.Core.Tests;
public class LyricTranslationTests
{
    private static LyricService Service() =>
        new(null, Path.Combine(Path.GetTempPath(), "miya-lyrics-" + Guid.NewGuid().ToString("N")));

    [Fact]
    public void SameTimestampPairBecomesOneBilingualLine()
    {
        var lines = Service().Parse("[00:01.00]Hello\n[00:01.00]你好\n[00:05.00]World\n[00:05.00]世界");
        Assert.Equal(2, lines.Count);
        Assert.Equal("Hello", lines[0].Text); Assert.Equal("你好", lines[0].Translation);
        Assert.Equal("World", lines[1].Text); Assert.Equal("世界", lines[1].Translation);
    }

    [Fact]
    public void UntaggedLineAfterASungLineIsItsTranslationButMetadataIsNot()
    {
        var lines = Service().Parse("[ti:标题]\n[00:01.00]Hello\n你好\n[00:05.00]World\n[ar:某人]");
        Assert.Equal(2, lines.Count);
        Assert.Equal("你好", lines[0].Translation);
        Assert.Null(lines[1].Translation);
    }

    [Fact]
    public void PlainLrcKeepsItsLinesAndCursorCarriesTheTranslation()
    {
        var plain = Service().Parse("[00:01.00]第一句\n[00:05.50]第二句");
        Assert.Equal(["第一句", "第二句"], plain.Select(line => line.Text));
        Assert.All(plain, line => Assert.Null(line.Translation));

        var bilingual = Service().Parse("[00:01.00]Hello\n[00:01.00]你好");
        Assert.Equal("你好", LyricCursor.Locate(bilingual, TimeSpan.FromSeconds(2)).CurrentTranslation);
        Assert.Equal("", LyricCursor.Locate(bilingual, TimeSpan.Zero).CurrentTranslation);
    }

    [Fact]
    public void WidthAndFocusSettingsAreClamped()
    {
        var settings = AppearanceSettingsMigration.Deserialize(
            "{\"FloatingLyricsWidth\":5000,\"FocusMinutes\":7}");
        Assert.Equal(960, settings.FloatingLyricsWidth);
        Assert.Equal(25, settings.FocusMinutes);
        Assert.Equal(560, AppearanceSettingsMigration.Deserialize("{}").FloatingLyricsWidth);
        Assert.True(AppearanceSettingsMigration.Deserialize("{}").LyricShowTranslation);
    }
}
