using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using MiyaIsland.Controls;
using MiyaIsland.Models;
using MiyaIsland.Services;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Brushes = System.Windows.Media.Brushes;
using FontFamily = System.Windows.Media.FontFamily;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace MiyaIsland;

public partial class MainWindow : Window
{
    private const double CollapsedWidth = 210;
    private const double CollapsedHeight = 42;
    private const double ExpandedWidth = 430;
    private const double ExpandedHeight = 360;
    private const double ExpandedRadius = 26;
    // 固定画布四周的阴影边距（未缩放的 DIP）
    private const double CanvasMargin = 24;
    private const double CanvasWidth = ExpandedWidth + CanvasMargin * 2;
    private const double CanvasHeight = ExpandedHeight + CanvasMargin * 2;
    private const double ExpandMilliseconds = 340;
    private const double CollapseMilliseconds = 260;

    public static readonly DependencyProperty MorphProgressProperty = DependencyProperty.Register(
        nameof(MorphProgress), typeof(double), typeof(MainWindow),
        new PropertyMetadata(1.0, (d, _) => ((MainWindow)d).ApplyMorph()));

    private readonly record struct IslandShape(double Width, double Height, double Radius);
    private static readonly IslandShape CollapsedShape = new(CollapsedWidth, CollapsedHeight, CollapsedHeight / 2);
    private static readonly IslandShape ExpandedShape = new(ExpandedWidth, ExpandedHeight, ExpandedRadius);
    private readonly IEasingFunction _expandEase = new SpringEase();
    private readonly IEasingFunction _collapseEase = new CubicEase { EasingMode = EasingMode.EaseInOut };
    private IslandShape _shapeFrom = CollapsedShape;
    private IslandShape _shapeTo = CollapsedShape;
    private IslandShape _currentShape = CollapsedShape;
    private bool _morphExpanding;
    private double _morphMilliseconds = ExpandMilliseconds;
    private double _contentOpacityFrom;
    private double _appliedScale = 1;

    private readonly MediaService _media = new();
    private readonly VolumeService _volume = new();
    private readonly ReminderService _reminderService = new();
    private readonly DownloadService _download = new();
    private readonly LyricService _lyrics = new();
    private readonly AppearanceSettingsService _appearanceService = new();
    private readonly PetStateService _petStateService = new();
    private readonly ObservableCollection<Reminder> _reminders = [];
    private readonly DispatcherTimer _mediaTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _reminderTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private bool _expanded;
    private bool _settingVolume = true;
    private bool _refreshingMedia;
    private string _currentTrackKey = string.Empty;
    private string _currentTrackTitle = string.Empty;
    private string _currentTrackArtist = string.Empty;
    private IReadOnlyList<LyricLine> _lyricLines = [];
    private AppearanceSettings _appearance;
    private bool _appearanceReady;
    private FloatingLyricsWindow? _floatingLyricsWindow;
    private string _floatingCurrentText = "播放音乐后显示歌词";
    private string _floatingNextText = string.Empty;
    private readonly PetState _petState;
    private PetWindow? _petWindow;
    private bool _lastMediaPlaying;
    private double _horizontalCenter = double.NaN;

    public MainWindow()
    {
        InitializeComponent();
        _appearance = _appearanceService.Load();
        _petState = _petStateService.Load();
        FontFamilyCombo.ItemsSource = Fonts.SystemFontFamilies.OrderBy(font => font.Source).ToList();
        LoadAppearanceControls();
        ApplyAppearance(resizeWindow: true);
        UpdateIslandLockVisual();
        _appearanceReady = true;
        UpdatePetPanel();

        ReminderList.ItemsSource = _reminders;
        foreach (var reminder in _reminderService.Load().OrderBy(r => r.DueAt))
            _reminders.Add(reminder);

        _mediaTimer.Tick += async (_, _) => await RefreshMediaAsync();
        _reminderTimer.Tick += (_, _) => CheckReminders();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyAppearance(resizeWindow: true);
        CenterAtTop();
        try
        {
            await _media.InitializeAsync();
            await RefreshMediaAsync();
            _mediaTimer.Start();
        }
        catch
        {
            ShowCompact("音乐服务暂不可用");
        }

        _settingVolume = true;
        var volume = _volume.GetVolume() * 100;
        VolumeSlider.Value = volume;
        VolumeText.Text = $"{volume:0}%";
        _settingVolume = false;
        _reminderTimer.Start();
    }

    public double MorphProgress
    {
        get => (double)GetValue(MorphProgressProperty);
        set => SetValue(MorphProgressProperty, value);
    }

    private void CenterAtTop()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Width) / 2;
        // 画布顶部有阴影边距，让岛本身仍然距离屏幕顶部 8 DIP
        Top = area.Top + 8 - CanvasMargin * GetScale();
        _horizontalCenter = Left + Width / 2;
    }

    private void Island_MouseEnter(object sender, MouseEventArgs e) => Expand();

    private async void Island_MouseLeave(object sender, MouseEventArgs e)
    {
        if (AutoCollapseCheck.IsChecked != true) return;
        await Task.Delay(350);
        if (!IslandHost.IsMouseOver) Collapse();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindVisualParent<System.Windows.Controls.Button>(e.OriginalSource as DependencyObject) is not null)
            return;

        if (e.ClickCount == 1)
        {
            if (!_expanded) Expand();
            else if (!_appearance.IslandLocked && e.LeftButton == MouseButtonState.Pressed)
            {
                DragMove();
                _horizontalCenter = Left + Width / 2;
            }
        }
    }

    private static T? FindVisualParent<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null)
        {
            if (element is T match) return match;
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    private void IslandLock_Click(object sender, RoutedEventArgs e)
    {
        _appearance.IslandLocked = !_appearance.IslandLocked;
        UpdateIslandLockVisual();
        try { _appearanceService.Save(_appearance); } catch { }
        ShowCompact(_appearance.IslandLocked ? "灵动岛位置已锁定" : "灵动岛位置已解锁");
    }

    private void UpdateIslandLockVisual()
    {
        if (IslandLockButton is null) return;
        IslandLockIcon.Data = IconGeometry(_appearance.IslandLocked ? "Icon.Lock" : "Icon.Unlock");
        IslandLockButton.ToolTip = _appearance.IslandLocked ? "解锁灵动岛位置" : "锁定灵动岛位置";
    }

    private void Expand()
    {
        if (_expanded) return;
        _expanded = true;
        MorphTo(ExpandedShape, expanding: true);
    }

    private void Collapse()
    {
        if (!_expanded) return;
        _expanded = false;
        MorphTo(CollapsedShape, expanding: false);
    }

    // 窗口大小不变，只让岛变形。一个进度值同时驱动尺寸、圆角、阴影和内容透明度，
    // 打断时从当前形状继续，不会跳。
    private void MorphTo(IslandShape target, bool expanding)
    {
        _shapeFrom = _currentShape;
        _shapeTo = target;
        _morphExpanding = expanding;
        _morphMilliseconds = expanding ? ExpandMilliseconds : CollapseMilliseconds;
        _contentOpacityFrom = ExpandedContent.Opacity;
        BeginAnimation(MorphProgressProperty, null);
        MorphProgress = 0;
        BeginAnimation(MorphProgressProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(_morphMilliseconds)));
    }

    private void ApplyMorph()
    {
        if (IslandHost is null) return;
        var progress = MorphProgress;
        var eased = (_morphExpanding ? _expandEase : _collapseEase).Ease(progress);
        SetIslandShape(new IslandShape(
            Lerp(_shapeFrom.Width, _shapeTo.Width, eased),
            Lerp(_shapeFrom.Height, _shapeTo.Height, eased),
            Lerp(_shapeFrom.Radius, _shapeTo.Radius, eased)));

        // 展开：120ms 后用 180ms 淡入并上移 4px；收起：前 100ms 淡出
        var elapsed = progress * _morphMilliseconds;
        double opacity;
        if (_morphExpanding)
        {
            var t = Math.Clamp((elapsed - 120) / 180, 0, 1);
            opacity = Lerp(_contentOpacityFrom, 1, t);
            ExpandedContentShift.Y = Math.Round((1 - t) * 4);
        }
        else
        {
            opacity = Lerp(_contentOpacityFrom, 0, Math.Clamp(elapsed / 100, 0, 1));
            ExpandedContentShift.Y = 0;
        }
        ExpandedContent.Opacity = opacity;
        ExpandedContent.IsHitTestVisible = _morphExpanding;
    }

    private void SetIslandShape(IslandShape shape)
    {
        _currentShape = shape;
        IslandHost.Width = shape.Width;
        IslandHost.Height = shape.Height;
        var radius = new CornerRadius(shape.Radius);
        IslandBorder.CornerRadius = radius;
        ShadowPlate.CornerRadius = radius;
        IslandBorder.Clip = new RectangleGeometry(new Rect(0, 0, shape.Width, shape.Height), shape.Radius, shape.Radius);

        // 阴影从 E2（收起）过渡到 E3（展开）
        var expandedness = Math.Clamp((shape.Height - CollapsedHeight) / (ExpandedHeight - CollapsedHeight), 0, 1);
        IslandShadow.BlurRadius = Lerp(18, 34, expandedness);
        IslandShadow.ShadowDepth = Lerp(4, 10, expandedness);
        IslandShadow.Opacity = Lerp(0.38, 0.45, expandedness);

        // GlassPolicy：边缘带 = clamp(0.2h, 6, 22)
        var band = Math.Clamp(shape.Height * 0.2, 6, 22);
        GlassEdge.BorderThickness = new Thickness(Math.Max(2, band * 0.3));
        GlassEdgeBlur.Radius = band;
    }

    private void SnapIslandShape()
    {
        BeginAnimation(MorphProgressProperty, null);
        SetIslandShape(_expanded ? ExpandedShape : CollapsedShape);
        ExpandedContent.Opacity = _expanded ? 1 : 0;
        ExpandedContentShift.Y = 0;
        ExpandedContent.IsHitTestVisible = _expanded;
    }

    private static double Lerp(double from, double to, double t) => from + (to - from) * t;

    private async Task RefreshMediaAsync()
    {
        if (_refreshingMedia) return;
        _refreshingMedia = true;
        try
        {
            var snapshot = await _media.GetCurrentAsync();
            _lastMediaPlaying = snapshot.IsPlaying;
            _petWindow?.SetMusicPlaying(snapshot.IsPlaying);
            SongTitle.Text = snapshot.Title;
            SongArtist.Text = snapshot.Artist;
            PlayIcon.Data = IconGeometry(snapshot.IsPlaying ? "Icon.Pause" : "Icon.Play");
            PlaybackTimeText.Text = $"{FormatTime(snapshot.Position)} / {FormatTime(snapshot.Duration)}";

            if (!snapshot.HasSession)
            {
                ShowCompact(_appearance.Title);
                PreviousLyricText.Text = string.Empty;
                CurrentLyricText.Text = "播放音乐后自动匹配歌词";
                NextLyricText.Text = string.Empty;
                UpdateFloatingLyrics("没有正在播放的音乐", "打开 Spotify 后会自动显示歌词");
                _currentTrackKey = string.Empty;
                _lyricLines = [];
                return;
            }

            var trackKey = _lyrics.MakeTrackKey(snapshot.Title, snapshot.Artist);
            if (!string.Equals(trackKey, _currentTrackKey, StringComparison.Ordinal))
            {
                _currentTrackKey = trackKey;
                _currentTrackTitle = snapshot.Title;
                _currentTrackArtist = snapshot.Artist;
                _lyricLines = [];
                PreviousLyricText.Text = string.Empty;
                CurrentLyricText.Text = "正在匹配歌词…";
                NextLyricText.Text = string.Empty;
                SetCompactMusicDisplay($"♫  {snapshot.Title}");
                UpdateFloatingLyrics("正在匹配歌词…", snapshot.Title);
                try
                {
                    _lyricLines = await _lyrics.GetLyricsAsync(
                        snapshot.Title,
                        snapshot.Artist,
                        snapshot.Duration);
                    if (_lyricLines.Count == 0)
                    {
                        CurrentLyricText.Text = "暂未找到同步歌词，可导入 LRC";
                        UpdateFloatingLyrics("暂未找到同步歌词", "可以在小岛中导入 LRC");
                    }
                }
                catch
                {
                    CurrentLyricText.Text = "歌词获取失败，可稍后重试或导入 LRC";
                    UpdateFloatingLyrics("歌词获取失败", "可稍后重试或导入 LRC");
                }
            }

            UpdateLyrics(snapshot.Position, snapshot.Title);
        }
        finally
        {
            _refreshingMedia = false;
        }
    }

    private void UpdateLyrics(TimeSpan position, string fallbackTitle)
    {
        if (_lyricLines.Count == 0)
        {
            SetCompactMusicDisplay($"♫  {fallbackTitle}");
            UpdateFloatingLyrics(CurrentLyricText.Text, string.Empty);
            return;
        }

        var index = -1;
        for (var i = 0; i < _lyricLines.Count; i++)
        {
            if (_lyricLines[i].Time > position) break;
            index = i;
        }

        if (index < 0)
        {
            PreviousLyricText.Text = string.Empty;
            CurrentLyricText.Text = "♪";
            NextLyricText.Text = _lyricLines[0].Text;
            SetCompactMusicDisplay($"♫  {fallbackTitle}");
            UpdateFloatingLyrics("♪", _lyricLines[0].Text);
            return;
        }

        PreviousLyricText.Text = index > 0 ? _lyricLines[index - 1].Text : string.Empty;
        CurrentLyricText.Text = _lyricLines[index].Text;
        NextLyricText.Text = index + 1 < _lyricLines.Count ? _lyricLines[index + 1].Text : string.Empty;
        SetCompactMusicDisplay(_lyricLines[index].Text);
        UpdateFloatingLyrics(CurrentLyricText.Text, NextLyricText.Text);
    }

    private void SetCompactMusicDisplay(string musicText)
    {
        if (_floatingLyricsWindow is not null)
            ShowCompact(_appearance.Title);
        else if (!_expanded)
            ShowCompact(musicText);
    }

    private void RestoreCompactMusicDisplay()
    {
        if (string.IsNullOrWhiteSpace(_currentTrackKey))
        {
            ShowCompact(_appearance.Title);
            return;
        }

        ShowCompact(_lyricLines.Count > 0 && !string.IsNullOrWhiteSpace(_floatingCurrentText)
            ? _floatingCurrentText
            : $"♫  {_currentTrackTitle}");
    }

    private void UpdateFloatingLyrics(string current, string next)
    {
        _floatingCurrentText = current;
        _floatingNextText = next;
        _floatingLyricsWindow?.UpdateLyrics(current, next);
    }

    private Geometry IconGeometry(string key) => (Geometry)FindResource(key);

    // 收起态文字左侧的独立图标位。旧代码在文字前拼 ♫ / ⏰ / ⇩ 字符，
    // 这里把它们换成矢量图标，调用处的文字保持不变。
    private void ShowCompact(string text)
    {
        string? iconKey = null;
        foreach (var (prefix, key) in CompactPrefixes)
        {
            if (!text.StartsWith(prefix, StringComparison.Ordinal)) continue;
            iconKey = key;
            text = text[prefix.Length..].TrimStart();
            break;
        }

        CompactText.Text = text;
        if (iconKey is null)
        {
            CompactIcon.Visibility = Visibility.Collapsed;
            return;
        }
        CompactIcon.Data = IconGeometry(iconKey);
        CompactIcon.Visibility = Visibility.Visible;
    }

    private static readonly (string Prefix, string IconKey)[] CompactPrefixes =
    [
        ("♫", "Icon.Music"),
        ("⏰", "Icon.Bell"),
        ("⇩", "Icon.Download")
    ];

    private static string FormatTime(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    private async void Previous_Click(object sender, RoutedEventArgs e) { await _media.PreviousAsync(); await RefreshMediaAsync(); }
    private async void Play_Click(object sender, RoutedEventArgs e) { await _media.ToggleAsync(); await RefreshMediaAsync(); }
    private async void Next_Click(object sender, RoutedEventArgs e) { await _media.NextAsync(); await RefreshMediaAsync(); }

    private async void ImportLyrics_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_currentTrackKey))
        {
            CurrentLyricText.Text = "请先播放一首歌再导入歌词";
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "选择同步歌词文件",
            Filter = "LRC 同步歌词 (*.lrc)|*.lrc|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var imported = await _lyrics.ImportAsync(
                _currentTrackTitle,
                _currentTrackArtist,
                dialog.FileName);
            if (imported.Count == 0)
            {
                CurrentLyricText.Text = "文件里没有识别到时间标签";
                return;
            }

            _lyricLines = imported;
            CurrentLyricText.Text = $"已导入 {_lyricLines.Count} 行同步歌词";
            ShowCompact("歌词导入成功");
        }
        catch (Exception ex)
        {
            CurrentLyricText.Text = $"导入失败：{ex.Message}";
        }
    }

    private void FloatingLyrics_Click(object sender, RoutedEventArgs e)
    {
        if (_floatingLyricsWindow is not null)
        {
            _floatingLyricsWindow.Close();
            return;
        }

        var window = new FloatingLyricsWindow(
            _appearance.FloatingLyricsLeft,
            _appearance.FloatingLyricsTop,
            _appearance.FloatingLyricsLocked)
        {
            Owner = this
        };
        window.PositionChangedByUser += (left, top) =>
        {
            _appearance.FloatingLyricsLeft = left;
            _appearance.FloatingLyricsTop = top;
            try { _appearanceService.Save(_appearance); } catch { }
        };
        window.LockChangedByUser += isLocked =>
        {
            _appearance.FloatingLyricsLocked = isLocked;
            try { _appearanceService.Save(_appearance); } catch { }
        };
        window.Closed += (_, _) =>
        {
            _floatingLyricsWindow = null;
            FloatingLyricsButton.Content = "悬浮歌词";
            RestoreCompactMusicDisplay();
        };

        _floatingLyricsWindow = window;
        FloatingLyricsButton.Content = "关闭悬浮";
        ShowCompact(_appearance.Title);
        window.SetLyricFont(CompactText.FontFamily);
        window.UpdateLyrics(_floatingCurrentText, _floatingNextText);
        window.Show();
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolumeText is null) return;
        VolumeText.Text = $"{e.NewValue:0}%";
        if (!_settingVolume) _volume.SetVolume((float)(e.NewValue / 100));
    }

    private void ShowPanel(UIElement panel)
    {
        MusicPanel.Visibility = Visibility.Collapsed;
        ReminderPanel.Visibility = Visibility.Collapsed;
        DownloadPanel.Visibility = Visibility.Collapsed;
        AiPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Collapsed;
        PetPanel.Visibility = Visibility.Collapsed;
        panel.Visibility = Visibility.Visible;
    }

    private void MusicTab_Click(object sender, RoutedEventArgs e) => ShowPanel(MusicPanel);
    private void ReminderTab_Click(object sender, RoutedEventArgs e) => ShowPanel(ReminderPanel);
    private void DownloadTab_Click(object sender, RoutedEventArgs e) => ShowPanel(DownloadPanel);
    private void AiTab_Click(object sender, RoutedEventArgs e) => ShowPanel(AiPanel);
    private void PetTab_Click(object sender, RoutedEventArgs e)
    {
        UpdatePetPanel();
        ShowPanel(PetPanel);
    }
    private void SettingsTab_Click(object sender, RoutedEventArgs e) => ShowPanel(SettingsPanel);

    private void PetToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_petWindow is not null)
        {
            _petWindow.Close();
            return;
        }

        ShowPet();
    }

    private void ShowPet()
    {
        var window = new PetWindow(_petState, _petStateService);
        window.StateChanged += UpdatePetPanel;
        window.Closed += (_, _) =>
        {
            _petWindow = null;
            UpdatePetPanel();
        };
        _petWindow = window;
        window.Show();
        window.SetMusicPlaying(_lastMediaPlaying);
        UpdatePetPanel();
    }

    private void PetRecall_Click(object sender, RoutedEventArgs e)
    {
        if (_petWindow is null)
        {
            ShowPet();
        }

        var scale = GetScale();
        _petWindow?.RecallToIsland(
            Left + (Width - IslandHost.ActualWidth * scale) / 2,
            Top + CanvasMargin * scale,
            IslandHost.ActualWidth * scale);
        ShowCompact("小公主回来啦");
    }

    private void UpdatePetPanel()
    {
        if (PetPersonalityText is null) return;
        PetPersonalityText.Text = $"{_petState.Name} · {_petState.Personality}";
        PetAffectionBar.Value = _petState.Affection;
        PetAffectionText.Text = _petState.Affection.ToString(CultureInfo.InvariantCulture);
        PetEnergyBar.Value = _petState.Energy;
        PetEnergyText.Text = _petState.Energy.ToString(CultureInfo.InvariantCulture);
        PetToggleButton.Content = _petWindow is null ? "召唤到桌面" : "收回桌宠";
        PetRecallButton.IsEnabled = _petWindow is not null;
    }

    private void LoadAppearanceControls()
    {
        TitleInput.Text = string.IsNullOrWhiteSpace(_appearance.Title) ? "Miya Island" : _appearance.Title;

        var selectedFont = FontFamilyCombo.Items
            .OfType<FontFamily>()
            .FirstOrDefault(font => string.Equals(font.Source, _appearance.FontFamily, StringComparison.OrdinalIgnoreCase));
        FontFamilyCombo.SelectedItem = selectedFont ?? FontFamilyCombo.Items.OfType<FontFamily>().FirstOrDefault();

        BreathingCheck.IsChecked = _appearance.BreathingEnabled;
        BreathingSpeedCombo.SelectedIndex = _appearance.BreathingSpeed switch
        {
            "慢速" => 0,
            "快速" => 2,
            _ => 1
        };
        ScaleSlider.Value = Math.Clamp(_appearance.ScalePercent, 70, 160);
        ScaleValueText.Text = $"{ScaleSlider.Value:0}%";
        AutoCollapseCheck.IsChecked = _appearance.AutoCollapse;
        UpdateColorButtonPreviews();
    }

    private void ReadAppearanceControls()
    {
        _appearance.Title = string.IsNullOrWhiteSpace(TitleInput.Text) ? "Miya Island" : TitleInput.Text.Trim();
        if (FontFamilyCombo.SelectedItem is FontFamily font)
            _appearance.FontFamily = font.Source;

        _appearance.BreathingEnabled = BreathingCheck.IsChecked == true;
        _appearance.BreathingSpeed = (BreathingSpeedCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "正常";
        _appearance.ScalePercent = Math.Clamp(ScaleSlider.Value, 70, 160);
        _appearance.AutoCollapse = AutoCollapseCheck.IsChecked == true;
    }

    private void ApplyAppearance(bool resizeWindow)
    {
        var fontName = string.IsNullOrWhiteSpace(_appearance.FontFamily) ? "Segoe UI" : _appearance.FontFamily;
        CompactText.FontFamily = new FontFamily(fontName);
        _floatingLyricsWindow?.SetLyricFont(CompactText.FontFamily);
        CompactText.Foreground = BrushFromHex(_appearance.TitleColor, Colors.White);
        if (_floatingLyricsWindow is not null)
            ShowCompact(_appearance.Title);
        StatusIndicator.Fill = BrushFromHex(_appearance.IndicatorColor, Color.FromRgb(139, 124, 255));

        var scale = GetScale();
        IslandScaleTransform.ScaleX = scale;
        IslandScaleTransform.ScaleY = scale;
        StartBreathingAnimation();
        UpdateColorButtonPreviews();

        if (!resizeWindow) return;
        if (IsLoaded && double.IsNaN(_horizontalCenter))
            _horizontalCenter = Left + Width / 2;
        // 缩放变化时，保持岛的顶部和水平中心不动
        var islandTop = Top + CanvasMargin * _appliedScale;
        Width = CanvasWidth * scale;
        Height = CanvasHeight * scale;
        _appliedScale = scale;
        SnapIslandShape();
        if (IsLoaded)
        {
            Left = _horizontalCenter - Width / 2;
            Top = islandTop - CanvasMargin * scale;
        }
    }

    private double GetScale() => Math.Clamp(_appearance.ScalePercent, 70, 160) / 100.0;

    private void StartBreathingAnimation()
    {
        StatusIndicator.BeginAnimation(OpacityProperty, null);
        IndicatorScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        IndicatorScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        StatusIndicator.Opacity = 1;
        IndicatorScaleTransform.ScaleX = 1;
        IndicatorScaleTransform.ScaleY = 1;

        if (!_appearance.BreathingEnabled) return;

        var seconds = _appearance.BreathingSpeed switch
        {
            "慢速" => 2.4,
            "快速" => 1.0,
            _ => 1.7
        };
        var duration = TimeSpan.FromSeconds(seconds);
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        var opacityAnimation = new DoubleAnimation(0.42, 1, duration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = ease
        };
        var scaleAnimation = new DoubleAnimation(0.92, 1.18, duration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = ease
        };
        StatusIndicator.BeginAnimation(OpacityProperty, opacityAnimation);
        IndicatorScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnimation);
        IndicatorScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnimation.Clone());
    }

    private static SolidColorBrush BrushFromHex(string value, Color fallback)
    {
        try
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        }
        catch
        {
            return new SolidColorBrush(fallback);
        }
    }

    private void UpdateColorButtonPreviews()
    {
        if (TitleColorButton is null || IndicatorColorButton is null) return;
        TitleColorButton.Background = BrushFromHex(_appearance.TitleColor, Colors.White);
        TitleColorButton.Foreground = ContrastBrush(((SolidColorBrush)TitleColorButton.Background).Color);
        IndicatorColorButton.Background = BrushFromHex(_appearance.IndicatorColor, Color.FromRgb(139, 124, 255));
        IndicatorColorButton.Foreground = ContrastBrush(((SolidColorBrush)IndicatorColorButton.Background).Color);
    }

    private static SolidColorBrush ContrastBrush(Color color)
    {
        var brightness = (color.R * 299 + color.G * 587 + color.B * 114) / 1000;
        return brightness >= 150 ? Brushes.Black : Brushes.White;
    }

    private static string ToHex(System.Drawing.Color color) =>
        $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    private static System.Drawing.Color ToDrawingColor(SolidColorBrush brush) =>
        System.Drawing.Color.FromArgb(brush.Color.A, brush.Color.R, brush.Color.G, brush.Color.B);

    private void ChooseTitleColor_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = ToDrawingColor(BrushFromHex(_appearance.TitleColor, Colors.White))
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        _appearance.TitleColor = ToHex(dialog.Color);
        ApplyAndSaveAppearance(resizeWindow: false);
    }

    private void ChooseIndicatorColor_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = ToDrawingColor(BrushFromHex(_appearance.IndicatorColor, Color.FromRgb(139, 124, 255)))
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        _appearance.IndicatorColor = ToHex(dialog.Color);
        ApplyAndSaveAppearance(resizeWindow: false);
    }

    private void AppearanceControl_Changed(object sender, RoutedEventArgs e)
    {
        if (!_appearanceReady) return;
        ReadAppearanceControls();
        ApplyAndSaveAppearance(resizeWindow: false);
    }

    private void ScaleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ScaleValueText is null) return;
        ScaleValueText.Text = $"{e.NewValue:0}%";
        if (!_appearanceReady) return;
        ReadAppearanceControls();
        ApplyAndSaveAppearance(resizeWindow: true);
    }

    private void ApplyAndSaveAppearance(bool resizeWindow)
    {
        ApplyAppearance(resizeWindow);
        try { _appearanceService.Save(_appearance); } catch { }
    }

    private void SaveAppearance_Click(object sender, RoutedEventArgs e)
    {
        ReadAppearanceControls();
        ApplyAndSaveAppearance(resizeWindow: true);
        ShowCompact("个性化设置已保存");
    }

    private void ResetAppearance_Click(object sender, RoutedEventArgs e)
    {
        _appearanceReady = false;
        _appearance = new AppearanceSettings();
        LoadAppearanceControls();
        UpdateIslandLockVisual();
        _appearanceReady = true;
        ApplyAndSaveAppearance(resizeWindow: true);
        ShowCompact("已恢复默认外观");
    }

    private void AddReminder_Click(object sender, RoutedEventArgs e)
    {
        var title = ReminderTitleInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            ShowCompact("先写提醒内容呀");
            return;
        }

        if (!TryParseFriendlyDate(ReminderTimeInput.Text.Trim(), out var dueAt))
        {
            ShowCompact("时间格式不对，试试：明天 09:00");
            return;
        }

        _reminders.Add(new Reminder { Title = title, DueAt = dueAt });
        SortAndSaveReminders();
        ReminderTitleInput.Clear();
        ShowCompact($"已添加：{title}");
    }

    private static bool TryParseFriendlyDate(string value, out DateTime result)
    {
        value = value.Trim();
        if (value.StartsWith("明天", StringComparison.Ordinal))
        {
            var timeText = value[2..].Trim();
            if (TimeSpan.TryParse(timeText, CultureInfo.CurrentCulture, out var time))
            {
                result = DateTime.Today.AddDays(1).Add(time);
                return true;
            }
        }
        if (value.StartsWith("今天", StringComparison.Ordinal))
        {
            var timeText = value[2..].Trim();
            if (TimeSpan.TryParse(timeText, CultureInfo.CurrentCulture, out var time))
            {
                result = DateTime.Today.Add(time);
                return true;
            }
        }
        return DateTime.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out result);
    }

    private void ReminderList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ReminderList.SelectedItem is not Reminder reminder) return;
        _reminders.Remove(reminder);
        _reminderService.Save(_reminders);
        ShowCompact("提醒已删除");
    }

    private void SortAndSaveReminders()
    {
        var sorted = _reminders.OrderBy(r => r.DueAt).ToList();
        _reminders.Clear();
        foreach (var reminder in sorted) _reminders.Add(reminder);
        _reminderService.Save(_reminders);
    }

    private void CheckReminders()
    {
        var due = _reminders.FirstOrDefault(r => !r.Completed && !r.Notified && r.DueAt <= DateTime.Now);
        if (due is null) return;
        due.Notified = true;
        _reminderService.Save(_reminders);
        ShowCompact($"⏰ {due.Title}");
        ShowPanel(ReminderPanel);
        Expand();
        Activate();
    }

    private async void StartDownload_Click(object sender, RoutedEventArgs e)
    {
        if (!Uri.TryCreate(DownloadUrlInput.Text.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ShowCompact("请粘贴 http 或 https 下载链接");
            return;
        }

        var suggestedName = Path.GetFileName(uri.LocalPath);
        if (string.IsNullOrWhiteSpace(suggestedName)) suggestedName = "download.bin";
        var dialog = new SaveFileDialog { FileName = suggestedName, Title = "选择保存位置" };
        if (dialog.ShowDialog(this) != true) return;

        var progress = new Progress<DownloadProgressInfo>(info =>
        {
            DownloadProgress.Value = info.Percent;
            DownloadStatus.Text = $"{info.FileName} · {info.Status}";
            ShowCompact($"⇩ {info.FileName} · {info.Status}");
        });

        try
        {
            await _download.DownloadAsync(uri.ToString(), dialog.FileName, progress, CancellationToken.None);
        }
        catch (Exception ex)
        {
            DownloadStatus.Text = $"下载失败：{ex.Message}";
            ShowCompact("下载失败");
        }
    }

    private void OpenJSpace_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://j-space-for-two.liumengyao441.chatgpt.site") { UseShellExecute = true });

    private void CenterWindow_Click(object sender, RoutedEventArgs e) => CenterAtTop();

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _mediaTimer.Stop();
        _reminderTimer.Stop();
        _floatingLyricsWindow?.Close();
        _petWindow?.Close();
        _volume.Dispose();
        base.OnClosed(e);
    }
}
