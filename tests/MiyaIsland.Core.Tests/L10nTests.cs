using MiyaIsland.Models;
using MiyaIsland.Services;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MiyaIsland.Core.Tests;

public class L10nTests : IDisposable
{
    public L10nTests() => L10n.Apply(L10n.ZhCn);
    public void Dispose() => L10n.Apply(L10n.ZhCn);

    [Theory]
    [InlineData(null, "zh-CN")]
    [InlineData("", "zh-CN")]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("ja-JP", "zh-CN")]
    [InlineData("en", "en-US")]
    [InlineData("en-US", "en-US")]
    [InlineData("EN-gb", "en-US")]
    public void NormalizeMapsOnlySupportedTwoLanguages(string? raw, string expected)
    {
        Assert.Equal(expected, L10n.Normalize(raw));
    }

    [Fact]
    public void ApplyTogglesLanguageAndRaisesChangedOnlyOnActualChange()
    {
        int changes = 0;
        void OnChanged() => changes++;
        L10n.Changed += OnChanged;
        try
        {
            Assert.False(L10n.IsEnglish);
            Assert.Equal("设置", L10n.T("设置", "Settings"));
            Assert.Equal(0, L10n.LanguageIndex("zh-CN"));

            L10n.Apply("zh-CN");
            Assert.Equal(0, changes);

            L10n.Apply("en-US");
            Assert.True(L10n.IsEnglish);
            Assert.Equal("Settings", L10n.T("设置", "Settings"));
            Assert.Equal(1, L10n.LanguageIndex("en-US"));
            Assert.Equal(1, changes);

            L10n.Apply("en-US");
            Assert.Equal(1, changes);

            L10n.Apply("zh-CN");
            Assert.False(L10n.IsEnglish);
            Assert.Equal(2, changes);
        }
        finally
        {
            L10n.Changed -= OnChanged;
        }
    }

    [Fact]
    public void AppearanceSettingsAlwaysUsesOutlineStrokeModeAndValidLanguage()
    {
        var defaults = new AppearanceSettings();
        Assert.Equal("Outline", defaults.EffectiveTextStrokeMode);
        Assert.Equal("zh-CN", defaults.EffectiveLanguage);

        var legacyGrayscale = new AppearanceSettings { TextStrokeMode = "Grayscale", UseOutlineText = false, Language = "en-US" };
        Assert.Equal("Outline", legacyGrayscale.EffectiveTextStrokeMode);
        Assert.Equal("en-US", legacyGrayscale.EffectiveLanguage);

        var invalidLang = new AppearanceSettings { Language = "fr-FR" };
        Assert.Equal("zh-CN", invalidLang.EffectiveLanguage);
    }

    [Fact]
    public void VisualizerCatalogLabelsSwitchBetweenChineseAndEnglish()
    {
        L10n.Apply(L10n.ZhCn);
        var zhThemes = VisualizerCatalog.LocalizedThemeLabels();
        var zhColors = VisualizerCatalog.LocalizedColorModeLabels();
        Assert.Equal(VisualizerCatalog.ThemeKeys.Length, zhThemes.Length);
        Assert.Equal(VisualizerCatalog.ColorModeKeys.Length, zhColors.Length);
        Assert.Equal("关闭", zhThemes[0]);
        Assert.Contains("潮汐", zhThemes[1]);
        Assert.Equal("跟随主题色", zhColors[0]);

        L10n.Apply(L10n.EnUs);
        var enThemes = VisualizerCatalog.LocalizedThemeLabels();
        var enColors = VisualizerCatalog.LocalizedColorModeLabels();
        Assert.Equal(VisualizerCatalog.ThemeKeys.Length, enThemes.Length);
        Assert.Equal(VisualizerCatalog.ColorModeKeys.Length, enColors.Length);
        Assert.Equal("Off", enThemes[0]);
        Assert.Equal("Ocean", enThemes[1]);
        Assert.Equal("Theme Accent", enColors[0]);
        Assert.Equal("Album Art", enColors[1]);
    }

    [Fact]
    public void TaskPresentationAndGreetingRespondToEnglishLanguage()
    {
        var task = new TaskItem { Title = "Demo", Remind = new TaskReminder { Date = "2026-10-03", Time = "21:00" } };
        var now = new DateTime(2026, 10, 4, 8, 0, 0);

        L10n.Apply(L10n.ZhCn);
        Assert.Equal("已过期 · 昨天 21:00", TaskPresentation.Label(task, now));
        Assert.Equal("已运行 2 天 3 小时", MiyaIsland.Transfer.VpsText.FormatUptime(2 * 86400 + 3 * 3600));
        Assert.Equal("已过期", MiyaIsland.Transfer.VpsText.FormatExpiry(1, DateTimeOffset.FromUnixTimeSeconds(10)));

        L10n.Apply(L10n.EnUs);
        Assert.Equal("Overdue · Yesterday 21:00", TaskPresentation.Label(task, now));
        Assert.Equal("Up 2d 3h", MiyaIsland.Transfer.VpsText.FormatUptime(2 * 86400 + 3 * 3600));
        Assert.Equal("Expired", MiyaIsland.Transfer.VpsText.FormatExpiry(1, DateTimeOffset.FromUnixTimeSeconds(10)));
        Assert.Equal("3h left", MiyaIsland.Transfer.VpsText.FormatExpiry(10800, DateTimeOffset.FromUnixTimeSeconds(0)));

        var service = new GreetingService(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), random: new Random(1));
        var greeting = service.Pick(new GreetingContext { Now = now, Nickname = "Miya", Enabled = true });
        Assert.False(string.IsNullOrWhiteSpace(greeting.Title));
        Assert.Equal("All clear for today", greeting.Subtitle);

        // Verify singular/plural English greeting templates never contain placeholder "task(s)".
        for (int seed = 0; seed < 30; seed++)
        {
            var g1 = new GreetingService(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), random: new Random(seed))
                .Pick(new GreetingContext
                {
                    Now = now,
                    Nickname = "Miya",
                    Enabled = true,
                    Summary = new GreetingSummary { OverdueCount = 1, TodayCount = 1 }
                });
            Assert.DoesNotContain("task(s)", g1.Title, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("1 overdue tasks", g1.Title, StringComparison.OrdinalIgnoreCase);
        }
    }
}
