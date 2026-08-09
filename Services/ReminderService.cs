using System.Text.Json;
using MiyaIsland.Models;

namespace MiyaIsland.Services;

public sealed class ReminderService
{
    private readonly string _dataFile;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    public ReminderService()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MiyaIsland");
        Directory.CreateDirectory(folder);
        _dataFile = Path.Combine(folder, "reminders.json");
    }

    public List<Reminder> Load()
    {
        if (!File.Exists(_dataFile)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<Reminder>>(File.ReadAllText(_dataFile)) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public void Save(IEnumerable<Reminder> reminders) =>
        File.WriteAllText(_dataFile, JsonSerializer.Serialize(reminders, _jsonOptions));
}
