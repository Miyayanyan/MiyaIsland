using System.Text.Json;
using MiyaIsland.Models;

namespace MiyaIsland.Services;

public static class AppearanceSettingsMigration
{
    public static AppearanceSettings Deserialize(string json)
    {
        using var document = JsonDocument.Parse(json);
        var settings = JsonSerializer.Deserialize<AppearanceSettings>(json) ?? new();
        if (!document.RootElement.TryGetProperty(nameof(AppearanceSettings.RestStyle), out _))
            settings.RestStyle = settings.StartCompact && settings.CompactStyle is "Pill" or "Orb"
                ? settings.CompactStyle : "Normal";
        if (settings.RestStyle is not ("Normal" or "Pill" or "Orb"))
            settings.RestStyle = "Normal";
        if (string.IsNullOrWhiteSpace(settings.Title)) settings.Title = "Miya Island";
        if (string.IsNullOrWhiteSpace(settings.FontFamily) || settings.FontFamily == "Miya Sans" ||
            (settings.FontFamily == "Segoe UI" && !document.RootElement.TryGetProperty(nameof(AppearanceSettings.ShowIslandOnStartup), out _)))
            settings.FontFamily = AppearanceSettings.BuiltInFont;
        settings.Nickname = (settings.Nickname ?? "").Trim();
        if (settings.Nickname.Length > 12) settings.Nickname = settings.Nickname[..12];
        settings.CustomGreetings = (settings.CustomGreetings ?? []).Where(line => !string.IsNullOrWhiteSpace(line))
            .Take(50).Select(line => line.Length > 40 ? line[..40] : line).ToList();
        settings.RecentGreetings = (settings.RecentGreetings ?? []).Where(line => line is not null).TakeLast(8).ToList();
        if (settings.LyricFontSize is not (16 or 18 or 22)) settings.LyricFontSize = 18;
        if (settings.LyricAlignment is not ("Center" or "Left")) settings.LyricAlignment = "Center";
        settings.FloatingLyricsWidth = DesktopCompat.IsFinite(settings.FloatingLyricsWidth) ? DesktopCompat.Clamp(settings.FloatingLyricsWidth, 360, 960) : 560;
        settings.NormalBarWidth = NormalBarWidthPolicy.Clamp(settings.NormalBarWidth);
        if (settings.FocusMinutes is not (15 or 25 or 50)) settings.FocusMinutes = 25;
        if (settings.BreathingStyle is not ("Ring" or "Badge")) settings.BreathingStyle = "Ring";
        if (!DateTime.TryParseExact(settings.DefaultReminderTime,"HH:mm",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out _)) settings.DefaultReminderTime = "09:00";
        settings.CompletedRetentionDays = DesktopCompat.Clamp(settings.CompletedRetentionDays, 0, 3650);
        if(!document.RootElement.TryGetProperty(nameof(AppearanceSettings.UseCustomTitleColor),out _))settings.UseCustomTitleColor=settings.TitleColor!="#FFFFFFFF";
        settings.ExperimentalBlur = false;
        if (!GlassPalette.Names.Contains(settings.GlassPreset)) settings.GlassPreset = "Midnight";
        if (!GlassPalette.TryTint(settings.CustomTint, out _)) settings.CustomTint = null;
        settings.BlurStrength = DesktopCompat.IsFinite(settings.BlurStrength) ? DesktopCompat.Clamp(settings.BlurStrength,0,100) : 50;
        static double Material(double v) => DesktopCompat.IsFinite(v) ? DesktopCompat.Clamp(v,0,200) : 100;
        settings.GlassRefraction = Material(settings.GlassRefraction);
        settings.GlassDispersion = Material(settings.GlassDispersion);
        settings.GlassHighlight = Material(settings.GlassHighlight);
        settings.GlassSaturation = Material(settings.GlassSaturation);
        if (settings.GlassQuality is not ("High" or "Balanced" or "Eco")) settings.GlassQuality = "Balanced";
        if (settings.GlassOpacity is double opacity) settings.GlassOpacity = DesktopCompat.IsFinite(opacity) ? DesktopCompat.Clamp(opacity,10,95) : null;
        settings.VisualizerIslandTheme = VisualizerCatalog.NormalizeTheme(settings.VisualizerIslandTheme, "Ocean");
        settings.VisualizerMusicPanelTheme = VisualizerCatalog.NormalizeTheme(settings.VisualizerMusicPanelTheme, "Aurora");
        settings.VisualizerLyricsTheme = VisualizerCatalog.NormalizeTheme(settings.VisualizerLyricsTheme, "Serenity");
        settings.VisualizerColorMode = VisualizerCatalog.NormalizeColorMode(settings.VisualizerColorMode);
        settings.VisualizerCustomColor = VisualizerCatalog.NormalizeHexColor(settings.VisualizerCustomColor);
        settings.VisualizerAmplitude = DesktopCompat.IsFinite(settings.VisualizerAmplitude) ? DesktopCompat.Clamp(settings.VisualizerAmplitude, 20, 200) : 100;
        settings.VisualizerSpeed = DesktopCompat.IsFinite(settings.VisualizerSpeed) ? DesktopCompat.Clamp(settings.VisualizerSpeed, 30, 200) : 100;
        settings.VisualizerOpacity = DesktopCompat.IsFinite(settings.VisualizerOpacity) ? DesktopCompat.Clamp(settings.VisualizerOpacity, 10, 100) : 65;
        settings.VisualizerSmoothing = DesktopCompat.IsFinite(settings.VisualizerSmoothing) ? DesktopCompat.Clamp(settings.VisualizerSmoothing, 10, 95) : 72;
        return settings;
    }
}
