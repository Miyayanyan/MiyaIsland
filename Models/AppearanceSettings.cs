namespace MiyaIsland.Models;

public sealed class AppearanceSettings
{
    public bool AutoUpdate { get; set; } = true;
    public string GlassPreset { get; set; } = "Smoke";
    public string? CustomTint { get; set; }
    public double? GlassOpacity { get; set; }
    public bool BackgroundBlur { get; set; }
    public bool LiquidRefraction { get; set; }
    public bool LucentGlass { get; set; }
    public bool GlassMusicWave { get; set; } = true;
    public double BlurStrength { get; set; } = 50;
    // Lucent material editor. 100 reproduces the previous fixed optics exactly.
    public double GlassRefraction { get; set; } = 100;
    public double GlassDispersion { get; set; } = 100;
    public double GlassHighlight { get; set; } = 100;
    public double GlassSaturation { get; set; } = 100;
    // "High" | "Balanced" | "Eco" - backdrop sampling rate and Lucent
    // downsample factor (2/3/4, never the frost itself); the WPF
    // clock (breathing, morph, hover) always runs at display rate.
    public string GlassQuality { get; set; } = "Balanced";
    public int CaptureFps(bool active) => ReduceMotion ? 4 : GlassQuality switch
    {
        "High" => active ? 30 : 15,
        "Eco" => active ? 8 : 4,
        _ => active ? 15 : 8
    };
    public bool HideFromCapture { get; set; }

    public bool IsHiddenFromCapture() => HideFromCapture;
    public void SetHiddenFromCapture(bool hide) => HideFromCapture = hide;
    public bool QuietMode { get; set; }
    public bool ReduceMotion { get; set; }
    public bool UseOutlineText { get; set; } = true;
    // "Outline" | "Grayscale" (text.1 also wrote "Auto"). Migration:
    // "Auto" becomes Outline unconditionally — its small-size grayscale was
    // rejected, so nobody stays in thick text; empty/unknown falls back to
    // the pre-text.1 UseOutlineText flag, preserving an explicit old
    // grayscale choice; explicit "Outline"/"Grayscale" always win.
    public string TextStrokeMode { get; set; } = "";
    public string EffectiveTextStrokeMode => TextStrokeMode switch
    {
        "Grayscale" => "Grayscale",
        "Outline" or "Auto" => "Outline",
        _ => UseOutlineText ? "Outline" : "Grayscale"
    };
    public bool AnimateIndicator() => BreathingEnabled && !ReduceMotion && !QuietMode;
    public bool CanAnimateGlass() => BackgroundBlur && LiquidRefraction && LucentGlass && !ReduceMotion && !QuietMode;
    public bool ExperimentalBlur { get; set; }
    public int LyricFontSize { get; set; } = 18;
    public bool LyricShowNext { get; set; }
    // 双语歌词（双语 LRC / 网易云译文）时在当前句下面显示译文；没有译文的歌不受影响。
    public bool LyricShowTranslation { get; set; } = true;
    // 专注计时的一轮专注分钟数（15 / 25 / 50，休息分别是 3 / 5 / 10）。
    public int FocusMinutes { get; set; } = 25;
    public bool LyricShowClock { get; set; } = true;
    public string LyricAlignment { get; set; } = "Center";
    public bool LyricShowCover { get; set; } = true;
    public string Nickname { get; set; } = "";
    public bool GreetingEnabled { get; set; } = true;
    public GreetingSource GreetingSource { get; set; }
    public List<string> CustomGreetings { get; set; } = [];
    public DateTime? LastGreetingAt { get; set; }
    public List<string> RecentGreetings { get; set; } = [];
    public DateTime? LastLaunchAt { get; set; }
    public bool IsFirstRun { get; set; } = true;
    public bool AvatarEnabled { get; set; }
    public string BreathingStyle { get; set; } = "Ring";
    public double? SettingsLeft { get; set; }
    public double? SettingsTop { get; set; }
    public string DefaultReminderTime { get; set; } = "09:00";
    public int CompletedRetentionDays { get; set; } = 30;
    // Older versions also wrote this when hiding the current window.
    public bool ShowIsland { get; set; } = true;
    public bool ShowIslandOnStartup { get; set; } = true;

    public bool ShouldShowIslandOnStartup(bool autostart) =>
        ShowIslandOnStartup || (!autostart && !ShowLyrics);
    public bool ShowLyrics { get; set; }
    public string RestStyle { get; set; } = "Normal";
    // Legacy fields retained for reading older settings only.
    public string CompactStyle { get; set; } = "Pill";
    public bool StartCompact { get; set; }
    public double? IslandLeft { get; set; }
    public double? IslandCenter { get; set; }
    public double? IslandTop { get; set; }
    public string? IslandMonitor { get; set; }
    public string? FloatingLyricsMonitor { get; set; }
    public string Title { get; set; } = "Miya Island";
    public const string BuiltInFont = "Miya Round";
    public string FontFamily { get; set; } = BuiltInFont;
    public bool UseCustomTitleColor { get; set; }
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
    // 悬浮歌词胶囊宽度（拖两端改变，高度不变）；560 是原来的固定宽度。
    public double FloatingLyricsWidth { get; set; } = 560;

    // 顶部居中吸附（刘海模式）：顶边贴齐屏幕最上方并带外倒圆角，收起宽度/高度可自由调节。
    public bool TopEdgeDock { get; set; }
    public double TopDockWidth { get; set; } = 228;
    public double TopDockHeight { get; set; } = 34;
    public double TopDockShoulderRadius { get; set; } = 14;

    // 轻量微交互开关（全部遵循 ReduceMotion 与 QuietMode）。
    public bool LiquidDragEnabled { get; set; } = true;
    public bool PointerBorderGlowEnabled { get; set; } = true;
    public bool ClickSparkEnabled { get; set; } = true;
    public bool SlidingTabSpringEnabled { get; set; } = true;
    // "Blur" | "Decrypt" | "None"
    public string TextRevealMode { get; set; } = "Blur";

    public bool CanAnimateMicroInteractions() => !ReduceMotion && !QuietMode;

    public string EffectiveTextRevealMode => TextRevealMode switch
    {
        "Decrypt" => "Decrypt",
        "None" => "None",
        _ => "Blur"
    };

    // 音乐可视化配置：主岛、展开音乐面板、悬浮歌词各自独立选择主题。
    public bool VisualizerEnabled { get; set; } = true;
    public string VisualizerIslandTheme { get; set; } = "Ocean";
    public string VisualizerMusicPanelTheme { get; set; } = "Aurora";
    public string VisualizerLyricsTheme { get; set; } = "Serenity";
    public string VisualizerColorMode { get; set; } = "AlbumCover";
    public string VisualizerCustomColor { get; set; } = "#FF8B7CFF";
    public double VisualizerAmplitude { get; set; } = 100;
    public double VisualizerSpeed { get; set; } = 100;
    public double VisualizerOpacity { get; set; } = 65;
    public double VisualizerSmoothing { get; set; } = 72;

    public bool CanAnimateVisualizer() => VisualizerEnabled && !ReduceMotion && !QuietMode;

    public VisualizerTheme VisualizerThemeFor(VisualizerSurface surface) => surface switch
    {
        VisualizerSurface.MainIsland => VisualizerCatalog.ParseTheme(VisualizerIslandTheme, VisualizerTheme.Ocean),
        VisualizerSurface.MusicPanel => VisualizerCatalog.ParseTheme(VisualizerMusicPanelTheme, VisualizerTheme.Aurora),
        VisualizerSurface.FloatingLyrics => VisualizerCatalog.ParseTheme(VisualizerLyricsTheme, VisualizerTheme.Serenity),
        _ => VisualizerCatalog.ParseTheme(VisualizerMusicPanelTheme, VisualizerTheme.Aurora)
    };

    public int VisualizerFps() => ReduceMotion ? 0 : GlassQuality switch
    {
        "High" => 60,
        "Eco" => 30,
        _ => 45
    };

    public VisualizerRenderOptions VisualizerOptionsFor(VisualizerSurface surface, VisualizerTheme? themeOverride = null) => new(
        Enabled: CanAnimateVisualizer(),
        Theme: themeOverride ?? VisualizerThemeFor(surface),
        ColorMode: VisualizerCatalog.ParseColorMode(VisualizerColorMode),
        CustomColor: VisualizerCatalog.NormalizeHexColor(VisualizerCustomColor),
        Amplitude: DesktopCompat.Clamp(VisualizerAmplitude, 20, 200) / 100.0,
        Speed: DesktopCompat.Clamp(VisualizerSpeed, 30, 200) / 100.0,
        Opacity: DesktopCompat.Clamp(VisualizerOpacity, 10, 100) / 100.0,
        Smoothing: DesktopCompat.Clamp(VisualizerSmoothing, 10, 95) / 100.0,
        TargetFps: VisualizerFps());
}
