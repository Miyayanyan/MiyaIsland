namespace MiyaIsland.Models;

public enum VisualizerTheme
{
    Off = 0,
    Ocean = 1,
    Serenity = 2,
    Sunset = 3,
    Ripple = 4,
    Heartbeat = 5,
    Aurora = 6,
    Spectrum = 7,
    Breathe = 8
}

public enum VisualizerSurface
{
    MainIsland = 0,
    MusicPanel = 1,
    FloatingLyrics = 2,
    SettingsPreview = 3
}

public enum VisualizerColorMode
{
    Theme = 0,
    AlbumCover = 1,
    Custom = 2
}

public readonly record struct VisualizerRgb(byte R, byte G, byte B);

public readonly record struct VisualizerPalette(
    VisualizerRgb Primary,
    VisualizerRgb Secondary,
    VisualizerRgb Glow,
    bool IsLightSurface);

public readonly record struct VisualizerRenderOptions(
    bool Enabled,
    VisualizerTheme Theme,
    VisualizerColorMode ColorMode,
    string CustomColor,
    double Amplitude,
    double Speed,
    double Opacity,
    double Smoothing,
    int TargetFps);

public static class VisualizerCatalog
{
    public static readonly string[] ThemeKeys =
    [
        "Off",
        "Ocean",
        "Serenity",
        "Sunset",
        "Ripple",
        "Heartbeat",
        "Aurora",
        "Spectrum",
        "Breathe"
    ];

    public static readonly string[] ThemeLabels =
    [
        "关闭",
        "Ocean · 潮汐",
        "Serenity · 静谧",
        "Sunset · 暮光",
        "Ripple · 水纹",
        "Heartbeat · 脉动",
        "Aurora · 极光",
        "Spectrum · 频谱",
        "Breathe · 呼吸"
    ];

    public static readonly string[] ThemeLabelsEn =
    [
        "Off",
        "Ocean",
        "Serenity",
        "Sunset",
        "Ripple",
        "Heartbeat",
        "Aurora",
        "Spectrum",
        "Breathe"
    ];

    public static readonly string[] ColorModeKeys = ["Theme", "AlbumCover", "Custom"];
    public static readonly string[] ColorModeLabels = ["跟随主题色", "专辑封面取色", "自定义颜色"];
    public static readonly string[] ColorModeLabelsEn = ["Theme Accent", "Album Cover", "Custom Color"];

    public static string[] LocalizedThemeLabels() => Services.L10n.IsEnglish ? ThemeLabelsEn : ThemeLabels;
    public static string[] LocalizedColorModeLabels() => Services.L10n.IsEnglish ? ColorModeLabelsEn : ColorModeLabels;

    public static readonly string[] CustomSwatches =
    [
        "#FF8B7CFF",
        "#FF6DB8F2",
        "#FF5FD1B8",
        "#FFF0A678",
        "#FFE88DB4",
        "#FFA79BFF",
        "#FFE2EAF8"
    ];

    public static VisualizerTheme ParseTheme(string? key, VisualizerTheme fallback = VisualizerTheme.Off) => key switch
    {
        "Off" => VisualizerTheme.Off,
        "Ocean" => VisualizerTheme.Ocean,
        "Serenity" => VisualizerTheme.Serenity,
        "Sunset" => VisualizerTheme.Sunset,
        "Ripple" => VisualizerTheme.Ripple,
        "Heartbeat" => VisualizerTheme.Heartbeat,
        "Aurora" => VisualizerTheme.Aurora,
        "Spectrum" => VisualizerTheme.Spectrum,
        "Breathe" => VisualizerTheme.Breathe,
        _ => fallback
    };

    public static string NormalizeTheme(string? key, string fallback) =>
        Array.IndexOf(ThemeKeys, key ?? "") >= 0 ? key! : fallback;

    public static int ThemeIndex(string? key)
    {
        var idx = Array.IndexOf(ThemeKeys, key ?? "");
        return idx >= 0 ? idx : 0;
    }

    public static VisualizerColorMode ParseColorMode(string? key) => key switch
    {
        "Theme" => VisualizerColorMode.Theme,
        "Custom" => VisualizerColorMode.Custom,
        _ => VisualizerColorMode.AlbumCover
    };

    public static string NormalizeColorMode(string? key) => key switch
    {
        "Theme" or "AlbumCover" or "Custom" => key,
        _ => "AlbumCover"
    };

    public static int ColorModeIndex(string? key) => ParseColorMode(key) switch
    {
        VisualizerColorMode.Theme => 0,
        VisualizerColorMode.Custom => 2,
        _ => 1
    };

    public static bool TryParseHexColor(string? value, out VisualizerRgb rgb)
    {
        rgb = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value!.Trim();
        if (text.Length == 7 && text[0] == '#' &&
            uint.TryParse(text.Substring(1), System.Globalization.NumberStyles.HexNumber, null, out var rgb24))
        {
            rgb = new((byte)(rgb24 >> 16), (byte)(rgb24 >> 8), (byte)rgb24);
            return true;
        }
        if (text.Length == 9 && text[0] == '#' &&
            uint.TryParse(text.Substring(3), System.Globalization.NumberStyles.HexNumber, null, out var argb24))
        {
            rgb = new((byte)(argb24 >> 16), (byte)(argb24 >> 8), (byte)argb24);
            return true;
        }
        return false;
    }

    public static string NormalizeHexColor(string? value, string fallback = "#FF8B7CFF") =>
        TryParseHexColor(value, out var rgb) ? $"#FF{rgb.R:X2}{rgb.G:X2}{rgb.B:X2}" : fallback;
}
