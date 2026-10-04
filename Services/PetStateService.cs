using System.Text.Json;
using MiyaIsland.Models;

namespace MiyaIsland.Services;

public sealed class PetStateService
{
    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MiyaIsland");

    private static readonly string StateFile = Path.Combine(SettingsDirectory, "pet.json");

    public PetState Load()
    {
        try
        {
            if (!File.Exists(StateFile)) return new PetState();
            var json = File.ReadAllText(StateFile);
            return JsonSerializer.Deserialize<PetState>(json) ?? new PetState();
        }
        catch
        {
            return new PetState();
        }
    }

    public void Save(PetState state)
    {
        Directory.CreateDirectory(SettingsDirectory);
        var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(StateFile, json);
    }
}
