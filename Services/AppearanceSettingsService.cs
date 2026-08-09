using System.Text.Json;
using MiyaIsland.Models;

namespace MiyaIsland.Services;

public sealed class AppearanceSettingsService
{
    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MiyaIsland");

    private static readonly string SettingsFile = Path.Combine(SettingsDirectory, "appearance.json");

    public AppearanceSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsFile)) return new AppearanceSettings();
            var json = File.ReadAllText(SettingsFile);
            return JsonSerializer.Deserialize<AppearanceSettings>(json) ?? new AppearanceSettings();
        }
        catch
        {
            return new AppearanceSettings();
        }
    }

    public void Save(AppearanceSettings settings)
    {
        Directory.CreateDirectory(SettingsDirectory);
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(SettingsFile, json);
    }
}
