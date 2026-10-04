namespace MiyaIsland.Models;

public sealed class AppearanceSettings
{
    public bool ShowIsland { get; set; } = true;
    public bool ShowLyrics { get; set; }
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
