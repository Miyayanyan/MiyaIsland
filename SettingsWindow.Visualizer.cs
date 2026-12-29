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
    private IslandText? _diagSummary;
    private IslandText? _diagLogs;
    private DispatcherTimer? _previewStatusTimer;
    private readonly Dictionary<VisualizerSurface, RadioButton> _previewSurfaceButtons = [];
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
        _previewSurfaceButtons.Clear();
        _previewGlass = null;
        _previewCaption = null;
        _previewStatus = null;
        _previewDemoButton = null;
        _diagSummary = null;
        _diagLogs = null;
    }

    partial void BuildVisualizerPage()
    {
        BuildVisualizerPreviewSection(Section(L10n.T("实时预览", "Live Preview")));

        var scenePanel = Section(L10n.T("开关与场景", "Display"));
        Toggle(scenePanel, L10n.T("启用音乐可视化", "Enable Visualizer"), _settings.VisualizerEnabled, v =>
        {
            _settings.VisualizerEnabled = v;
            UpdateVisualizerPreview();
        }, L10n.T("仅捕获系统播放音频，不使用麦克风，不上传任何音频数据", "Captures system playback audio only. Never uses your microphone or uploads audio."));

        if (_settings.QuietMode || _settings.ReduceMotion)
            scenePanel.Children.Add(Hint(_settings.QuietMode
                ? L10n.T("当前处于安静模式，实时可视化已暂停", "Paused in Quiet Mode.")
                : L10n.T("已开启减少动态效果，实时可视化已暂停", "Paused while Reduce Motion is on.")));

        void SelectPreviewSurface(VisualizerSurface surface)
        {
            _previewSurface = surface;
            if (_previewSurfaceButtons.TryGetValue(surface, out var btn) && btn.IsChecked != true)
                btn.IsChecked = true;
            else
                UpdateVisualizerPreview();
        }

        var themeLabels = VisualizerCatalog.LocalizedThemeLabels();
        Choice(scenePanel, L10n.T("主岛动效", "Island"), themeLabels, VisualizerCatalog.ThemeIndex(_settings.VisualizerIslandTheme), i =>
        {
            _settings.VisualizerIslandTheme = VisualizerCatalog.ThemeKeys[i];
            SelectPreviewSurface(VisualizerSurface.MainIsland);
        });
        Choice(scenePanel, L10n.T("展开音乐面板动效", "Music Panel"), themeLabels, VisualizerCatalog.ThemeIndex(_settings.VisualizerMusicPanelTheme), i =>
        {
            _settings.VisualizerMusicPanelTheme = VisualizerCatalog.ThemeKeys[i];
            SelectPreviewSurface(VisualizerSurface.MusicPanel);
        });
        Choice(scenePanel, L10n.T("悬浮歌词动效", "Floating Lyrics"), themeLabels, VisualizerCatalog.ThemeIndex(_settings.VisualizerLyricsTheme), i =>
        {
            _settings.VisualizerLyricsTheme = VisualizerCatalog.ThemeKeys[i];
            SelectPreviewSurface(VisualizerSurface.FloatingLyrics);
        });

        var colorPanel = Section(L10n.T("色彩", "Color"));
        StackPanel? customColorGroup = null;
        Choice(colorPanel, L10n.T("颜色来源", "Color Source"), VisualizerCatalog.LocalizedColorModeLabels(), VisualizerCatalog.ColorModeIndex(_settings.VisualizerColorMode), i =>
        {
            _settings.VisualizerColorMode = VisualizerCatalog.ColorModeKeys[i];
            UpdateVisualizerPreview();
            if (customColorGroup is not null)
                SetGroupVisible(customColorGroup, VisualizerCatalog.ParseColorMode(_settings.VisualizerColorMode) == VisualizerColorMode.Custom);
        });
        colorPanel.Children.Add(Hint(L10n.T("专辑封面取色会自动适配当前液态玻璃明暗；无封面时自动回落至主题色", "Album art colors adapt to light and dark glass, falling back to theme accent when unavailable.")));

        customColorGroup = ConditionalGroup(colorPanel, VisualizerCatalog.ParseColorMode(_settings.VisualizerColorMode) == VisualizerColorMode.Custom);
        BuildVisualizerCustomColor(customColorGroup);

        var tunePanel = Section(L10n.T("动效微调", "Fine-Tuning"));
        VisualizerPercent(tunePanel, L10n.T("振幅", "Amplitude"), 20, 200, _settings.VisualizerAmplitude, v => _settings.VisualizerAmplitude = v);
        VisualizerPercent(tunePanel, L10n.T("速度", "Speed"), 30, 200, _settings.VisualizerSpeed, v => _settings.VisualizerSpeed = v);
        VisualizerPercent(tunePanel, L10n.T("透明度", "Opacity"), 10, 100, _settings.VisualizerOpacity, v => _settings.VisualizerOpacity = v);
        VisualizerPercent(tunePanel, L10n.T("平滑程度", "Smoothing"), 10, 95, _settings.VisualizerSmoothing, v => _settings.VisualizerSmoothing = v);
        Row(tunePanel, L10n.T("默认参数", "Defaults"), ActionButton(L10n.T("恢复可视化默认", "Reset"), () =>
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

        BuildVisualizerDiagnosticsSection(Section(L10n.T("音频捕获诊断", "Audio Diagnostics")));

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
        var bar = new DockPanel { Margin = new Thickness(0, 2, 0, 4) };
        var segRoot = new Grid { VerticalAlignment = VerticalAlignment.Center };
        MiyaMotion.Host.SetKind(segRoot, "Segments");
        var segments = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _previewSurfaceButtons.Clear();
        var items = new[]
        {
            (L10n.T("主岛", "Island"), VisualizerSurface.MainIsland),
            (L10n.T("音乐面板", "Music"), VisualizerSurface.MusicPanel),
            (L10n.T("悬浮歌词", "Lyrics"), VisualizerSurface.FloatingLyrics)
        };
        var segStyle = (Style)FindResource("TaskSegment");
        for (int idx = 0; idx < items.Length; idx++)
        {
            var (name, surface) = items[idx];
            var radio = new RadioButton
            {
                Content = name,
                Style = segStyle,
                GroupName = "VisualizerPreviewSurface",
                Padding = new Thickness(12, 0, 12, 0),
                MinWidth = 64,
                Margin = idx < items.Length - 1 ? new Thickness(0, 0, 6, 0) : new Thickness(0),
                IsChecked = _previewSurface == surface
            };
            radio.Checked += (_, _) =>
            {
                _previewSurface = surface;
                UpdateVisualizerPreview();
            };
            segments.Children.Add(radio);
            _previewSurfaceButtons[surface] = radio;
        }
        segRoot.Children.Add(segments);
        DockPanel.SetDock(segRoot, Dock.Left);
        bar.Children.Add(segRoot);

        _previewDemoButton = ActionButton(_previewDemoMode ? L10n.T("停止演示", "Stop Demo") : L10n.T("试看演示", "Try Demo"), () =>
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
        panel.Children.Add(Hint(L10n.T("有本机播放音频时自动实时响应；使用 Spotify Connect 等远程播放时保持静止，不会伪造频谱", "Reacts to local playback. Stays still during remote playback (such as Spotify Connect) without faking audio.")));
    }

    private void BuildVisualizerCustomColor(StackPanel panel)
    {
        var colors = new StackPanel { Orientation = Orientation.Horizontal };
        var swatchItems = new List<(string Tint, Border Swatch, Button Button)>();
        void UpdateSwatchSelection()
        {
            var active = VisualizerCatalog.NormalizeHexColor(_settings.VisualizerCustomColor);
            foreach (var item in swatchItems)
            {
                bool isSelected = string.Equals(active, item.Tint, StringComparison.OrdinalIgnoreCase);
                item.Swatch.BorderThickness = new Thickness(isSelected ? 2 : 1);
                item.Swatch.SetResourceReference(Border.BorderBrushProperty, isSelected ? "Brush.Ink" : "Brush.Separator");
                item.Button.ToolTip = isSelected ? L10n.T("当前颜色", "Current Color") : null;
            }
        }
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
                UpdateSwatchSelection();
                Changed();
                UpdateVisualizerPreview();
            });
            button.Content = swatch;
            button.Padding = new Thickness(0);
            button.Width = 28;
            button.ToolTip = selected ? L10n.T("当前颜色", "Current Color") : null;
            swatchItems.Add((tint, swatch, button));
            colors.Children.Add(button);
        }
        colors.Children.Add(ActionButton(L10n.T("自选颜色…", "Pick Color…"), () =>
        {
            using var picker = new System.Windows.Forms.ColorDialog { FullOpen = true };
            var col = (Color)ColorConverter.ConvertFromString(VisualizerCatalog.NormalizeHexColor(_settings.VisualizerCustomColor));
            picker.Color = System.Drawing.Color.FromArgb(col.A, col.R, col.G, col.B);
            if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            _settings.VisualizerCustomColor = $"#FF{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
            UpdateSwatchSelection();
            Changed();
            UpdateVisualizerPreview();
        }));
        Row(panel, L10n.T("自定义颜色", "Custom Color"), colors);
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
                VisualizerSurface.MainIsland => L10n.T("主岛", "Island"),
                VisualizerSurface.FloatingLyrics => L10n.T("悬浮歌词", "Floating Lyrics"),
                _ => L10n.T("展开音乐面板", "Music Panel")
            };
            string themeLabel = VisualizerCatalog.LocalizedThemeLabels()[VisualizerCatalog.ThemeIndex(theme.ToString())];
            _previewCaption.Text = theme == VisualizerTheme.Off
                ? L10n.T($"{surfaceName} · 已关闭可视化", $"{surfaceName} · Visualizer Off")
                : $"{surfaceName} · {themeLabel}";
        }

        if (_previewDemoButton is not null)
        {
            _previewDemoButton.Content = _previewDemoMode ? L10n.T("停止演示", "Stop Demo") : L10n.T("试看演示", "Try Demo");
            _previewDemoButton.SetResourceReference(Control.BackgroundProperty, _previewDemoMode ? "Brush.MediaPlay" : "Brush.Control");
            _previewDemoButton.SetResourceReference(Control.ForegroundProperty, _previewDemoMode ? "Brush.MediaPlayInk" : "Brush.Ink");
        }

        UpdateVisualizerPreviewStatus();
    }

    private void BuildVisualizerDiagnosticsSection(StackPanel panel)
    {
        _diagSummary = Label(L10n.T("正在读取 WASAPI 捕获状态…", "Reading audio capture status…"), "Brush.Ink2");
        _diagSummary.FontSize = 12;
        _diagSummary.TextWrapping = TextWrapping.Wrap;
        _diagSummary.Margin = new Thickness(0, 2, 0, 6);
        panel.Children.Add(_diagSummary);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var restartBtn = ActionButton(L10n.T("重新检测音频设备", "Rescan Audio"), () =>
        {
            AudioVisualizerService.Shared.ForceRestartCapture();
            UpdateVisualizerPreviewStatus();
        }, "Button.Glass");
        restartBtn.Height = 28;
        actions.Children.Add(restartBtn);

        var copyBtn = ActionButton(L10n.T("复制诊断信息", "Copy Diagnostics"), () =>
        {
            try
            {
                var d = AudioVisualizerService.Shared.GetDiagnostics();
                string text = FormatDiagnosticsSummary(d) + L10n.T("\r\n--- 日志 ---\r\n", "\r\n--- Logs ---\r\n") + d.RecentLogs;
                System.Windows.Clipboard.SetText(text);
            }
            catch { }
        }, "Button.Ghost");
        copyBtn.Height = 28;
        copyBtn.Margin = new Thickness(8, 0, 0, 0);
        actions.Children.Add(copyBtn);
        panel.Children.Add(actions);

        _diagLogs = Label("", "Brush.Ink3");
        _diagLogs.FontSize = 11.5;
        _diagLogs.TextWrapping = TextWrapping.Wrap;
        _diagLogs.Margin = new Thickness(0, 2, 0, 0);
        panel.Children.Add(_diagLogs);
    }

    private static string FormatDiagnosticsSummary(VisualizerDiagnostics d)
    {
        string state = d.IsCapturing
            ? (d.HasLocalAudio ? L10n.T("运行中（检测到本机音频）", "Running (local audio detected)") : L10n.T("运行中（当前静音）", "Running (silent)"))
            : L10n.T("未运行", "Stopped");
        string devTag = d.IsUsingDefaultDevice
            ? L10n.T("默认", "Default")
            : L10n.T($"自动切换 · 默认: {d.DefaultDeviceName}", $"Auto-switched · Default: {d.DefaultDeviceName}");
        string cbAge = d.LastCallbackAgeMs < 0 ? L10n.T("尚未收到", "None yet") : L10n.T($"{d.LastCallbackAgeMs} ms 前", $"{d.LastCallbackAgeMs} ms ago");
        double dbfs = d.LatestRms > 1e-6f ? 20.0 * Math.Log10(d.LatestRms) : -120.0;
        string summary = L10n.IsEnglish
            ? $"State: {state} | Active views: {d.ActiveConsumerCount}\n" +
              $"Device: {d.DeviceName} ({devTag}, {d.ActiveRenderDeviceCount} render devices)\n" +
              $"Format: {d.WaveFormatSummary}\n" +
              $"Callbacks: {d.DataCallbacks} (audible {d.AudibleCallbacks}, {d.BytesReceived / 1024.0:F0} KB, last {cbAge})\n" +
              $"Level: RMS {d.LatestRms:F5} ({dbfs:F1} dBFS) | Peak {d.LatestPeak:F4} | Meter {d.DeviceMeterPeak:F4}"
            : $"状态：{state} ｜ 活跃视图：{d.ActiveConsumerCount}\n" +
              $"设备：{d.DeviceName}（{devTag}，共 {d.ActiveRenderDeviceCount} 个播放设备）\n" +
              $"格式：{d.WaveFormatSummary}\n" +
              $"回调：{d.DataCallbacks} 次（有声 {d.AudibleCallbacks}，{d.BytesReceived / 1024.0:F0} KB，最近 {cbAge}）\n" +
              $"电平：RMS {d.LatestRms:F5}（{dbfs:F1} dBFS）｜ 峰值 {d.LatestPeak:F4} ｜ 设备表头 {d.DeviceMeterPeak:F4}";
        if (!string.IsNullOrEmpty(d.LastError))
            summary += L10n.T($"\n最近异常：{d.LastError}", $"\nLast error: {d.LastError}");
        return summary;
    }

    private void UpdateVisualizerPreviewStatus()
    {
        if (_previewStatus is not null)
        {
            bool mediaPlaying = (Application.Current as App)?.IsMediaPlaying == true;
            var theme = _settings.VisualizerThemeFor(_previewSurface);
            _previewStatus.Text = theme == VisualizerTheme.Off
                ? L10n.T("当前场景已关闭", "Off for this surface")
                : AudioVisualizerService.Shared.DescribeStatus(mediaPlaying, _previewDemoMode);
        }

        if (_diagSummary is not null)
        {
            var d = AudioVisualizerService.Shared.GetDiagnostics();
            _diagSummary.Text = FormatDiagnosticsSummary(d);
            if (_diagLogs is not null)
                _diagLogs.Text = string.IsNullOrWhiteSpace(d.RecentLogs) ? L10n.T("暂无采集日志", "No capture logs yet") : d.RecentLogs;
        }
    }
}
