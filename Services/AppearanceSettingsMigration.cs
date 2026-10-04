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
        return settings;
    }
}
