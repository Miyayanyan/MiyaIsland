using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using MiyaIsland.Controls;
using MiyaIsland.Models;
using MiyaIsland.Services;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace MiyaIsland;

public partial class SettingsWindow
{
    private MusicVisualizerView? _previewVisualizer;
    private Border? _previewGlass;
    private IslandText? _previewCaption;
    private IslandText? _previewStatus;
    private Button? _previewDemoButton;
    private DispatcherTimer? _previewStatusTimer;
    private VisualizerSurface _previewSurface = VisualizerSurface.MusicPanel;
    private bool _previewDemoMode;

    partial void TeardownVisualizerPreview()
    {
        if (_previewStatusTimer is not null)
        {
            _previewStatusTimer.Stop();
            _previewStatusTimer = null;
        }
        if (_previewVisualizer is not null)
        {
            var off = new VisualizerRenderOptions(false, VisualizerTheme.Off, VisualizerColorMode.Theme, "#FF8B7CFF", 1, 1, 0, 0.72, 0);
            _previewVisualizer.Configure(off, ThemeService.Current, false, false);
            _previewVisualizer = null;
        }
        _previewGlass = null;
        _previewCaption = null;
        _previewStatus = null;
        _previewDemoButton = null;
    }

    partial void BuildVisualizerPage()
    {
        BuildVisualizerPreviewSection(Section("实时预览"));

        var scenePanel = Section("开关与场景");
        Toggle(scenePanel, "启用音乐可视化", _settings.VisualizerEnabled, v =>
        {
            _settings.VisualizerEnabled = v;
            UpdateVisualizerPreview();
            Dispatcher.InvokeAsync(Refresh);
        }, "仅捕获系统播放音频，不使用麦克风，不上传任何音频数据");

        if (_settings.QuietMode || _settings.ReduceMotion)
            scenePanel.Children.Add(Hint(_settings.QuietMode ? "当前处于安静模式，实时可视化已暂停" : "已开启减少动态效果，实时可视化已暂停"));

        Choice(scenePanel, "主岛动效", VisualizerCatalog.ThemeLabels, VisualizerCatalog.ThemeIndex(_settings.VisualizerIslandTheme), i =>
        {
            _settings.VisualizerIslandTheme = VisualizerCatalog.ThemeKeys[i];
            _previewSurface = VisualizerSurface.MainIsland;
            UpdateVisualizerPreview();
        });
        Choice(scenePanel, "展开音乐面板动效", VisualizerCatalog.ThemeLabels, VisualizerCatalog.ThemeIndex(_settings.VisualizerMusicPanelTheme), i =>
        {
            _settings.VisualizerMusicPanelTheme = VisualizerCatalog.ThemeKeys[i];
            _previewSurface = VisualizerSurface.MusicPanel;
            UpdateVisualizerPreview();
        });
        Choice(scenePanel, "悬浮歌词动效", VisualizerCatalog.ThemeLabels, VisualizerCatalog.ThemeIndex(_settings.VisualizerLyricsTheme), i =>
        {
            _settings.VisualizerLyricsTheme = VisualizerCatalog.ThemeKeys[i];
            _previewSurface = VisualizerSurface.FloatingLyrics;
            UpdateVisualizerPreview();
        });

        var colorPanel = Section("色彩");
        Choice(colorPanel, "颜色来源", VisualizerCatalog.ColorModeLabels, VisualizerCatalog.ColorModeIndex(_settings.VisualizerColorMode), i =>
        {
            _settings.VisualizerColorMode = VisualizerCatalog.ColorModeKeys[i];
            UpdateVisualizerPreview();
            Dispatcher.InvokeAsync(Refresh);
        });
        colorPanel.Children.Add(Hint("专辑封面取色会自动适配当前液态玻璃明暗；无封面时自动回落至主题色"));

        if (VisualizerCatalog.ParseColorMode(_settings.VisualizerColorMode) == VisualizerColorMode.Custom)
            BuildVisualizerCustomColor(colorPanel);

        var tunePanel = Section("动效微调");
        VisualizerPercent(tunePanel, "振幅", 20, 200, _settings.VisualizerAmplitude, v => _settings.VisualizerAmplitude = v);
        VisualizerPercent(tunePanel, "速度", 30, 200, _settings.VisualizerSpeed, v => _settings.VisualizerSpeed = v);
        VisualizerPercent(tunePanel, "透明度", 10, 100, _settings.VisualizerOpacity, v => _settings.VisualizerOpacity = v);
        VisualizerPercent(tunePanel, "平滑程度", 10, 95, _settings.VisualizerSmoothing, v => _settings.VisualizerSmoothing = v);
        Row(tunePanel, "默认参数", ActionButton("恢复可视化默认", () =>
        {
            var d = new AppearanceSettings();
            _settings.VisualizerEnabled = d.VisualizerEnabled;
            _settings.VisualizerIslandTheme = d.VisualizerIslandTheme;
            _settings.VisualizerMusicPanelTheme = d.VisualizerMusicPanelTheme;
            _settings.VisualizerLyricsTheme = d.VisualizerLyricsTheme;
            _settings.VisualizerColorMode = d.VisualizerColorMode;
            _settings.VisualizerCustomColor = d.VisualizerCustomColor;
            _settings.VisualizerAmplitude = d.VisualizerAmplitude;
            _settings.VisualizerSpeed = d.VisualizerSpeed;
            _settings.VisualizerOpacity = d.VisualizerOpacity;
            _settings.VisualizerSmoothing = d.VisualizerSmoothing;
            Changed();
            Refresh();
        }, "Button.Ghost"));

        _previewStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _previewStatusTimer.Tick += (_, _) => UpdateVisualizerPreviewStatus();
        _previewStatusTimer.Start();

        UpdateVisualizerPreview();
    }

    private void BuildVisualizerPreviewSection(StackPanel panel)
    {
        var glass = GlassPalette.Resolve(_settings);
        var previewGrid = new Grid { Height = 96 };

        _previewVisualizer = new MusicVisualizerView
        {
            Surface = VisualizerSurface.SettingsPreview,
            IsHitTestVisible = false
        };

        var sheen = ThemeService.Dynamic(new Border { CornerRadius = new CornerRadius(18), IsHitTestVisible = false },
            Border.BackgroundProperty, "Brush.GlassSheen");
        var rimTop = ThemeService.Dynamic(new Border { CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), IsHitTestVisible = false },
            Border.BorderBrushProperty, "Brush.GlassRimTopLeft");

        _previewCaption = Label("", "Brush.Ink");
        _previewCaption.FontSize = 13;
        _previewCaption.HorizontalAlignment = HorizontalAlignment.Center;
        _previewCaption.VerticalAlignment = VerticalAlignment.Center;
        _previewCaption.Opacity = 0.88;

        previewGrid.Children.Add(_previewVisualizer);
        previewGrid.Children.Add(sheen);
        previewGrid.Children.Add(rimTop);
        previewGrid.Children.Add(_previewCaption);

        _previewGlass = new Border
        {
            Height = 96,
            CornerRadius = new CornerRadius(18),
            Margin = new Thickness(0, 6, 0, 8),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromArgb((byte)Math.Round(Math.Max(0.45, glass.Opacity) * 255), glass.R, glass.G, glass.B)),
            Child = previewGrid,
            ClipToBounds = true
        };
        _previewGlass.SetResourceReference(Border.BorderBrushProperty, "Brush.Separator");
        _previewGlass.SizeChanged += (_, _) =>
        {
            if (_previewGlass is null || _previewVisualizer is null) return;
            double w = Math.Max(0, _previewGlass.ActualWidth - 2);
            double h = Math.Max(0, _previewGlass.ActualHeight - 2);
            if (w <= 0 || h <= 0) return;
            var clip = new RectangleGeometry(new Rect(0, 0, w, h), 17, 17);
            clip.Freeze();
            _previewVisualizer.Clip = clip;
        };
        panel.Children.Add(_previewGlass);

        // Surface selector + status badge + demo toggle bar.
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var segments = new UniformGrid { Columns = 3, Width = 216, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (name, surface) in new[]
                 { ("主岛", VisualizerSurface.MainIsland), ("音乐面板", VisualizerSurface.MusicPanel), ("悬浮歌词", VisualizerSurface.FloatingLyrics) })
        {
            var radio = new RadioButton
            {
                Content = name,
                Style = (Style)FindResource("TaskSegment"),
                GroupName = "VisualizerPreviewSurface",
                IsChecked = _previewSurface == surface
            };
            radio.Checked += (_, _) =>
            {
                _previewSurface = surface;
                UpdateVisualizerPreview();
            };
            segments.Children.Add(radio);
        }
        DockPanel.SetDock(segments, Dock.Left);
        bar.Children.Add(segments);

        _previewDemoButton = ActionButton(_previewDemoMode ? "停止演示" : "试看演示", () =>
        {
            _previewDemoMode = !_previewDemoMode;
            UpdateVisualizerPreview();
        }, _previewDemoMode ? "Button.Primary" : "Button.Glass");
        _previewDemoButton.Margin = new Thickness(8, 0, 0, 0);
        _previewDemoButton.Height = 28;
        DockPanel.SetDock(_previewDemoButton, Dock.Right);
        bar.Children.Add(_previewDemoButton);

        _previewStatus = Hint("");
        _previewStatus.HorizontalAlignment = HorizontalAlignment.Right;
        _previewStatus.VerticalAlignment = VerticalAlignment.Center;
        _previewStatus.Margin = new Thickness(8, 0, 0, 0);
        bar.Children.Add(_previewStatus);

        panel.Children.Add(bar);
        panel.Children.Add(Hint("有本机播放音频时自动实时响应；使用 Spotify Connect 等远程播放时保持静止，不会伪造频谱"));
    }

    private void BuildVisualizerCustomColor(StackPanel panel)
    {
        var colors = new StackPanel { Orientation = Orientation.Horizontal };
        var current = VisualizerCatalog.NormalizeHexColor(_settings.VisualizerCustomColor);
        foreach (var tint in VisualizerCatalog.CustomSwatches)
        {
            var selected = string.Equals(current, tint, StringComparison.OrdinalIgnoreCase);
            var swatch = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(7),
                Background = (Brush)new BrushConverter().ConvertFromString(tint)!,
                BorderThickness = new Thickness(selected ? 2 : 1)
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, selected ? "Brush.Ink" : "Brush.Separator");
            var button = ActionButton("●", () =>
            {
                _settings.VisualizerCustomColor = tint;
                Changed();
                UpdateVisualizerPreview();
                Refresh();
            });
            button.Content = swatch;
            button.Padding = new Thickness(0);
            button.Width = 28;
            button.ToolTip = selected ? "当前颜色" : null;
            colors.Children.Add(button);
        }
        colors.Children.Add(ActionButton("自选颜色…", () =>
        {
            using var picker = new System.Windows.Forms.ColorDialog { FullOpen = true };
            var col = (Color)ColorConverter.ConvertFromString(current);
            picker.Color = System.Drawing.Color.FromArgb(col.A, col.R, col.G, col.B);
            if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            _settings.VisualizerCustomColor = $"#FF{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
            Changed();
            UpdateVisualizerPreview();
            Refresh();
        }));
        Row(panel, "自定义颜色", colors);
    }

    private void VisualizerPercent(StackPanel panel, string label, int min, int max, double initial, Action<double> update)
    {
        var value = Label($"{initial:0}%", "Brush.Ink2");
        value.Width = 48;
        value.TextAlignment = TextAlignment.Right;
        var slider = new Slider { Minimum = min, Maximum = max, Value = initial, Width = 136, TickFrequency = 1, IsSnapToTickEnabled = true };
        System.Windows.Automation.AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_, e) =>
        {
            update(e.NewValue);
            value.Text = $"{e.NewValue:0}%";
            UpdateVisualizerPreview();
            Changed();
        };
        Row(panel, label, new StackPanel { Orientation = Orientation.Horizontal, Children = { slider, value } });
    }

    private void UpdateVisualizerPreview()
    {
        if (_previewVisualizer is null) return;
        var glass = GlassPalette.Resolve(_settings);
        var theme = _settings.VisualizerThemeFor(_previewSurface);
        var options = _settings.VisualizerOptionsFor(_previewSurface, theme);

        // Allow demo preview in Settings even if local audio is silent (unless theme itself is Off).
        bool demoActive = _previewDemoMode && theme != VisualizerTheme.Off;
        if (demoActive && !options.Enabled)
            options = options with { Enabled = true, TargetFps = Math.Max(30, options.TargetFps) };

        _previewVisualizer.Surface = _previewSurface;
        _previewVisualizer.Configure(options, glass, isActive: theme != VisualizerTheme.Off, useDemoSignal: demoActive);

        if (_previewCaption is not null)
        {
            string surfaceName = _previewSurface switch
            {
                VisualizerSurface.MainIsland => "主岛",
                VisualizerSurface.FloatingLyrics => "悬浮歌词",
                _ => "展开音乐面板"
            };
            string themeLabel = VisualizerCatalog.ThemeLabels[VisualizerCatalog.ThemeIndex(theme.ToString())];
            _previewCaption.Text = theme == VisualizerTheme.Off
                ? $"{surfaceName} · 已关闭可视化"
                : $"{surfaceName} · {themeLabel}";
        }

        if (_previewDemoButton is not null)
        {
            _previewDemoButton.Content = _previewDemoMode ? "停止演示" : "试看演示";
            _previewDemoButton.Style = (Style)FindResource(_previewDemoMode ? "Button.Primary" : "Button.Glass");
        }

        UpdateVisualizerPreviewStatus();
    }

    private void UpdateVisualizerPreviewStatus()
    {
        if (_previewStatus is null) return;
        bool mediaPlaying = (Application.Current as App)?.IsMediaPlaying == true;
        var theme = _settings.VisualizerThemeFor(_previewSurface);
        if (theme == VisualizerTheme.Off)
        {
            _previewStatus.Text = "当前场景已关闭";
            return;
        }
        _previewStatus.Text = AudioVisualizerService.Shared.DescribeStatus(mediaPlaying, _previewDemoMode);
    }
}
