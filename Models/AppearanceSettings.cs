namespace MiyaIsland.Models;

public sealed class AppearanceSettings
{
    public bool ShowIsland { get; set; } = true;
    public bool ShowLyrics { get; set; }
    public string CompactStyle { get; set; } = "Pill";
    public bool StartCompact { get; set; }
    public double? IslandLeft { get; set; }
    public double? IslandCenter { get; set; }
    public double? IslandTop { get; set; }
    public string? IslandMonitor { get; set; }
    public string? FloatingLyricsMonitor { get; set; }
    public string Nickname { get; set; } = "Miya";
    public bool StartupGreetingEnabled { get; set; } = true;
    public DateTime? LastGreetingAt { get; set; }
    public string Title { get; set; } = "Miya Island";
    public string FontFamily { get; set; } = "Segoe UI";
    public string TitleColor { get; set; } = "#FFFFFFFF";
    public string IndicatorColor { get; set; } = "#FF8B7CFF";
    public bool BreathingEnabled { get; set; } = true;
    public string BreathingSpeed { get; set; } = "正常";
    public double ScalePercent { get; set; } = 100;
    public bool AutoCollapse { get; set; } = true;
    public bool IslandLocked { get; set; }
    public bool FloatingLyricsLocked { get; set; }
    public double? FloatingLyricsLeft { get; set; }
    public double? FloatingLyricsTop { get; set; }
}
