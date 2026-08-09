using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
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

    private readonly MediaService _media = new();
    private readonly VolumeService _volume = new();
    private readonly ReminderService _reminderService = new();
    private readonly DownloadService _download = new();
    private readonly LyricService _lyrics = new();
    private readonly AppearanceSettingsService _appearanceService = new();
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

    public MainWindow()
    {
        InitializeComponent();
        _appearance = _appearanceService.Load();
        FontFamilyCombo.ItemsSource = Fonts.SystemFontFamilies.OrderBy(font => font.Source).ToList();
        LoadAppearanceControls();
        ApplyAppearance(resizeWindow: true);
        _appearanceReady = true;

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
            CompactText.Text = "音乐服务暂不可用";
        }

        _settingVolume = true;
        var volume = _volume.GetVolume() * 100;
        VolumeSlider.Value = volume;
        VolumeText.Text = $"{volume:0}%";
        _settingVolume = false;
        _reminderTimer.Start();
    }

    private void CenterAtTop()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + 8;
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e) => Expand();

    private async void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        if (AutoCollapseCheck.IsChecked != true) return;
        await Task.Delay(350);
        if (!IsMouseOver) Collapse();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1)
        {
            if (!_expanded) Expand();
            else if (e.LeftButton == MouseButtonState.Pressed)
                DragMove();
        }
    }

    private void Expand()
    {
        if (_expanded) return;
        _expanded = true;
        AnimateSize(ExpandedWidth, ExpandedHeight);
        ExpandedContent.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
    }

    private void Collapse()
    {
        if (!_expanded) return;
        _expanded = false;
        ExpandedContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
        AnimateSize(CollapsedWidth, CollapsedHeight);
    }

    private void AnimateSize(double width, double height)
    {
        var oldCenter = Left + ActualWidth / 2;
        var scale = GetScale();
        width *= scale;
        height *= scale;
        var duration = TimeSpan.FromMilliseconds(220);
        BeginAnimation(WidthProperty, new DoubleAnimation(width, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        BeginAnimation(HeightProperty, new DoubleAnimation(height, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        Left = oldCenter - width / 2;
    }

    private async Task RefreshMediaAsync()
    {
        if (_refreshingMedia) return;
        _refreshingMedia = true;
        try
        {
            var snapshot = await _media.GetCurrentAsync();
            SongTitle.Text = snapshot.Title;
            SongArtist.Text = snapshot.Artist;
            PlayButton.Content = snapshot.IsPlaying ? "Ⅱ" : "▶";
            PlaybackTimeText.Text = $"{FormatTime(snapshot.Position)} / {FormatTime(snapshot.Duration)}";

            if (!snapshot.HasSession)
            {
                CompactText.Text = _appearance.Title;
                PreviousLyricText.Text = string.Empty;
                CurrentLyricText.Text = "播放音乐后自动匹配歌词";
                NextLyricText.Text = string.Empty;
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
                CompactText.Text = $"♫  {snapshot.Title}";
                try
                {
                    _lyricLines = await _lyrics.GetLyricsAsync(
                        snapshot.Title,
                        snapshot.Artist,
                        snapshot.Duration);
                    if (_lyricLines.Count == 0)
                        CurrentLyricText.Text = "暂未找到同步歌词，可导入 LRC";
                }
                catch
                {
                    CurrentLyricText.Text = "歌词获取失败，可稍后重试或导入 LRC";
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
            if (!_expanded) CompactText.Text = $"♫  {fallbackTitle}";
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
            if (!_expanded) CompactText.Text = $"♫  {fallbackTitle}";
            return;
        }

        PreviousLyricText.Text = index > 0 ? _lyricLines[index - 1].Text : string.Empty;
        CurrentLyricText.Text = _lyricLines[index].Text;
        NextLyricText.Text = index + 1 < _lyricLines.Count ? _lyricLines[index + 1].Text : string.Empty;
        if (!_expanded) CompactText.Text = _lyricLines[index].Text;
    }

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
            CompactText.Text = "歌词导入成功";
        }
        catch (Exception ex)
        {
            CurrentLyricText.Text = $"导入失败：{ex.Message}";
        }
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
        panel.Visibility = Visibility.Visible;
    }

    private void MusicTab_Click(object sender, RoutedEventArgs e) => ShowPanel(MusicPanel);
    private void ReminderTab_Click(object sender, RoutedEventArgs e) => ShowPanel(ReminderPanel);
    private void DownloadTab_Click(object sender, RoutedEventArgs e) => ShowPanel(DownloadPanel);
    private void AiTab_Click(object sender, RoutedEventArgs e) => ShowPanel(AiPanel);
    private void SettingsTab_Click(object sender, RoutedEventArgs e) => ShowPanel(SettingsPanel);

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
        CompactText.Foreground = BrushFromHex(_appearance.TitleColor, Colors.White);
        StatusIndicator.Fill = BrushFromHex(_appearance.IndicatorColor, Color.FromRgb(139, 124, 255));

        var scale = GetScale();
        IslandScaleTransform.ScaleX = scale;
        IslandScaleTransform.ScaleY = scale;
        StartBreathingAnimation();
        UpdateColorButtonPreviews();

        if (!resizeWindow) return;
        var oldCenter = Left + Width / 2;
        BeginAnimation(WidthProperty, null);
        BeginAnimation(HeightProperty, null);
        Width = (_expanded ? ExpandedWidth : CollapsedWidth) * scale;
        Height = (_expanded ? ExpandedHeight : CollapsedHeight) * scale;
        if (IsLoaded) Left = oldCenter - Width / 2;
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
        CompactText.Text = "个性化设置已保存";
    }

    private void ResetAppearance_Click(object sender, RoutedEventArgs e)
    {
        _appearanceReady = false;
        _appearance = new AppearanceSettings();
        LoadAppearanceControls();
        _appearanceReady = true;
        ApplyAndSaveAppearance(resizeWindow: true);
        CompactText.Text = "已恢复默认外观";
    }

    private void AddReminder_Click(object sender, RoutedEventArgs e)
    {
        var title = ReminderTitleInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            CompactText.Text = "先写提醒内容呀";
            return;
        }

        if (!TryParseFriendlyDate(ReminderTimeInput.Text.Trim(), out var dueAt))
        {
            CompactText.Text = "时间格式不对，试试：明天 09:00";
            return;
        }

        _reminders.Add(new Reminder { Title = title, DueAt = dueAt });
        SortAndSaveReminders();
        ReminderTitleInput.Clear();
        CompactText.Text = $"已添加：{title}";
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
        CompactText.Text = "提醒已删除";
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
        CompactText.Text = $"⏰ {due.Title}";
        ShowPanel(ReminderPanel);
        Expand();
        Activate();
    }

    private async void StartDownload_Click(object sender, RoutedEventArgs e)
    {
        if (!Uri.TryCreate(DownloadUrlInput.Text.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            CompactText.Text = "请粘贴 http 或 https 下载链接";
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
            CompactText.Text = $"⇩ {info.FileName} · {info.Status}";
        });

        try
        {
            await _download.DownloadAsync(uri.ToString(), dialog.FileName, progress, CancellationToken.None);
        }
        catch (Exception ex)
        {
            DownloadStatus.Text = $"下载失败：{ex.Message}";
            CompactText.Text = "下载失败";
        }
    }

    private void OpenChatGpt_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://chatgpt.com/") { UseShellExecute = true });

    private void CenterWindow_Click(object sender, RoutedEventArgs e) => CenterAtTop();

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _mediaTimer.Stop();
        _reminderTimer.Stop();
        _volume.Dispose();
        base.OnClosed(e);
    }
}
