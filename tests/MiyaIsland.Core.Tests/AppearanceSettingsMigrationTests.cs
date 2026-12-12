using System.Text.Json;
using MiyaIsland.Models;
using MiyaIsland.Services;

namespace MiyaIsland.Core.Tests;

public class AppearanceSettingsMigrationTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void CapturePreferenceIsIndependentOfBlur(bool blur, bool hide)
    {
        var settings = new AppearanceSettings { BackgroundBlur = blur, LiquidRefraction = true, LucentGlass = true };
        settings.SetHiddenFromCapture(!hide);
        settings.SetHiddenFromCapture(hide);
        var saved = AppearanceSettingsMigration.Deserialize(JsonSerializer.Serialize(settings));
        Assert.Equal(hide, saved.IsHiddenFromCapture());
        Assert.Equal(blur, saved.BackgroundBlur);
        Assert.True(saved.LiquidRefraction && saved.LucentGlass);
    }

    [Theory]
    [InlineData(true, "Pill", "Pill")]
    [InlineData(true, "Orb", "Orb")]
    [InlineData(false, "Pill", "Normal")]
    [InlineData(false, "Orb", "Normal")]
    [InlineData(true, "unknown", "Normal")]
    public void LegacySettingsMigrate(bool startCompact, string compactStyle, string expected)
    {
        var json = JsonSerializer.Serialize(new { StartCompact = startCompact, CompactStyle = compactStyle });
        Assert.Equal(expected, AppearanceSettingsMigration.Deserialize(json).RestStyle);
    }

    [Theory]
    [InlineData("Normal")]
    [InlineData("Pill")]
    [InlineData("Orb")]
    public void ExplicitRestStyleWinsOverLegacyFieldsAndSurvivesSave(string style)
    {
        var folder = Path.Combine(Path.GetTempPath(), "MiyaIsland-Settings-" + Guid.NewGuid());
        try
        {
            var service = new AppearanceSettingsService(folder);
            service.Save(new AppearanceSettings { RestStyle = style, StartCompact = true, CompactStyle = "Orb" });
            Assert.Equal(style, service.Load().RestStyle);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"RestStyle\":\"unknown\"}")]
    [InlineData("{\"RestStyle\":null,\"StartCompact\":true,\"CompactStyle\":\"Orb\"}")]
    public void MissingOrInvalidStyleFallsBackToNormal(string json) =>
        Assert.Equal("Normal", AppearanceSettingsMigration.Deserialize(json).RestStyle);

    [Fact]
    public void ExistingFontChoiceSurvivesAndOutlineSettingPersists()
    {
        var old = AppearanceSettingsMigration.Deserialize("""{"FontFamily":"Tahoma"}""");
        Assert.True(old.UseOutlineText);
        old.UseOutlineText = false;
        var saved = AppearanceSettingsMigration.Deserialize(JsonSerializer.Serialize(old));
        Assert.False(saved.UseOutlineText);
        Assert.Equal("Tahoma",saved.FontFamily);
    }

    [Theory]
    [InlineData(false,false,true)]
    [InlineData(false,true,false)]
    [InlineData(true,false,false)]
    [InlineData(true,true,false)]
    public void MotionOverridesRetainUserChoices(bool quiet, bool reduce, bool active)
    {
        var preferences = new AppearanceSettings { QuietMode = quiet, ReduceMotion = reduce, BackgroundBlur=true,
            LiquidRefraction=true, LucentGlass=true, RestStyle="Pill" };
        Assert.Equal(active, preferences.AnimateIndicator());
        Assert.Equal(active, preferences.CanAnimateGlass());
        Assert.True(preferences.GlassMusicWave);
        Assert.True(preferences.BreathingEnabled);
        Assert.Equal("Pill",preferences.RestStyle);
        preferences.BackgroundBlur=false;
        Assert.False(preferences.CanAnimateGlass());
    }

    [Fact]
    public void LegacyHideToTrayDoesNotSuppressAutostart()
    {
        var old = AppearanceSettingsMigration.Deserialize("""{"ShowIsland":false,"ShowLyrics":false}""");
        Assert.True(old.ShouldShowIslandOnStartup(autostart: true));

        var explicitChoice = AppearanceSettingsMigration.Deserialize("""{"ShowIslandOnStartup":false}""");
        Assert.False(explicitChoice.ShouldShowIslandOnStartup(autostart: true));
        Assert.True(explicitChoice.ShouldShowIslandOnStartup(autostart: false));
    }

    [Fact]
    public void UpgradedDefaultUsesEmbeddedFontAndExplicitChoicesArePreserved()
    {
        Assert.Equal(AppearanceSettings.BuiltInFont, AppearanceSettingsMigration.Deserialize("""{"FontFamily":"Segoe UI"}""").FontFamily);
        Assert.Equal(AppearanceSettings.BuiltInFont, AppearanceSettingsMigration.Deserialize("""{"FontFamily":"Miya Sans","ShowIslandOnStartup":true}""").FontFamily);
        Assert.Equal("Tahoma", AppearanceSettingsMigration.Deserialize("""{"FontFamily":"Tahoma"}""").FontFamily);
        var settings = new AppearanceSettings { FontFamily = "Segoe UI" };
        Assert.Equal("Segoe UI", AppearanceSettingsMigration.Deserialize(JsonSerializer.Serialize(settings)).FontFamily);
    }

    [Fact]
    public void UpgradedBlurUsesSoftModeUnlessRefractionWasExplicitlyChosen()
    {
        var upgraded = AppearanceSettingsMigration.Deserialize("""{"BackgroundBlur":true}""");
        Assert.True(upgraded.BackgroundBlur);
        Assert.False(upgraded.LiquidRefraction);
        var chosen = AppearanceSettingsMigration.Deserialize("""{"BackgroundBlur":true,"LiquidRefraction":true}""");
        Assert.True(chosen.LiquidRefraction);
    }
}
