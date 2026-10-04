using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MiyaIsland;

public partial class FloatingLyricsWindow : Window
{
    // 胶囊尺寸（单行 / 双行）和画布四周的阴影边距。保存的位置是胶囊本身的位置，与 v0.6.1 兼容。
    private const double LyricWidth = 560;
    private const double CollapsedHeight = 44;
    private const double ExpandedHeight = 76;
    private const double CanvasMargin = 16;
    private readonly double? _savedLeft;
    private readonly double? _savedTop;
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly MiyaIsland.Services.MusicSession _music;
    public event Action? HideRequested;
    private System.Windows.Threading.DispatcherTimer? _snapTimer;
    private readonly string? _savedMonitor;
    private bool _positionRestored;
    private bool _expanded;
    private string _currentText = string.Empty;
    private bool _isLocked;

    public event Action<double, double>? PositionChangedByUser;
    public event Action<bool>? LockChangedByUser;

    public FloatingLyricsWindow(double? savedLeft, double? savedTop, bool isLocked, MiyaIsland.Services.MusicSession music, string? savedMonitor = null)
    {
        InitializeComponent();
        _music = music;
        _music.StateChanged += RenderMusic;
        RenderMusic(_music.State);
        _savedMonitor = savedMonitor;
        _savedLeft = savedLeft;
        _savedTop = savedTop;
        _isLocked = isLocked;
        _clockTimer.Tick += (_, _) => UpdateClock();
        // 按圆角裁剪玻璃层，模糊的边缘光晕不会溢出到四角
        LyricBorder.SizeChanged += (_, _) => UpdateClip();
    }

    private void UpdateClip()
    {
        var radius = LyricBorder.CornerRadius.TopLeft;
        LyricBorder.Clip = new RectangleGeometry(
            new Rect(0, 0, LyricBorder.ActualWidth, LyricBorder.ActualHeight), radius, radius);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateClock();
        UpdateLockVisual();
        _clockTimer.Start();
        if (_positionRestored) return;
        _positionRestored = true;
        var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == _savedMonitor);
        var area = screen is null ? new MiyaIsland.Services.WorkArea(SystemParameters.WorkArea.Left, SystemParameters.WorkArea.Top, SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height) : MiyaIsland.Services.WindowPosition.Area(this, screen);
        if ((_savedMonitor is null || screen is not null) && _savedLeft is double left && _savedTop is double top && MiyaIsland.Services.PositionPolicy.CanRestore(left,top,LyricWidth,CollapsedHeight,area))
        { Left = left - CanvasMargin; Top = top - CanvasMargin; }
        else { Left = area.Center-LyricWidth/2-CanvasMargin; Top = area.Bottom-CollapsedHeight-70-CanvasMargin; }

    }

    // 与小岛收起态使用同一个“标题字体”
    public void SetLyricFont(FontFamily fontFamily)
    {
        CurrentLyricText.FontFamily = fontFamily;
        NextLyricText.FontFamily = fontFamily;
    }

    private void UpdateClock() =>
        ClockText.Text = DateTime.Now.ToString("tt h:mm", CultureInfo.GetCultureInfo("zh-CN"));

    public void UpdateLyrics(string current, string next)
    {
        current = string.IsNullOrWhiteSpace(current) ? "♪" : current;
        if (string.Equals(current, _currentText, StringComparison.Ordinal))
        {
            NextLyricText.Text = next;
            return;
        }

        _currentText = current;
        CurrentLyricText.Text = current;
        NextLyricText.Text = next;
        // 换句：新句从下方 6px 处淡入
        var duration = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        CurrentLyricText.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        CurrentLyricShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, duration) { EasingFunction = ease });
    }

    private void LyricBorder_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindVisualParent<System.Windows.Controls.Button>(e.OriginalSource as DependencyObject) is not null)
            return;

        if (e.ClickCount == 2)
        {
            ToggleExpanded();
            return;
        }

        if (_isLocked || e.LeftButton != MouseButtonState.Pressed) return;
        try
        {
            _snapTimer?.Stop();
            DragMove();
            var area = MiyaIsland.Services.WindowPosition.Area(this, MiyaIsland.Services.WindowPosition.Screen(this));
            var snapped = MiyaIsland.Services.PositionPolicy.Snap(Left+Width/2,Top+CanvasMargin,area,area.Bottom-CollapsedHeight-70,Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));
            _snapTimer = MiyaIsland.Services.WindowPosition.Slide(this,snapped.Center-Width/2,snapped.Top-CanvasMargin,
                (left,top) => { Left=left; Top=top; }, () => PositionChangedByUser?.Invoke(Left+CanvasMargin,Top+CanvasMargin));
        }
        catch
        {
            // 鼠标在拖动结束前被释放时，WPF 偶尔会抛出异常；不影响窗口继续使用。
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

    private void Expand_Click(object sender, RoutedEventArgs e) => ToggleExpanded();

    private void Lock_Click(object sender, RoutedEventArgs e)
    {
        _isLocked = !_isLocked;
        UpdateLockVisual();
        LockChangedByUser?.Invoke(_isLocked);
    }

    private void UpdateLockVisual()
    {
        LockIcon.Data = IconGeometry(_isLocked ? "Icon.Lock" : "Icon.Unlock");
        LockButton.ToolTip = _isLocked ? "解锁歌词窗位置" : "锁定歌词窗位置";
        LyricBorder.Cursor = _isLocked ? Cursors.Arrow : Cursors.SizeAll;
    }

    private void ToggleExpanded()
    {
        _expanded = !_expanded;
        NextLyricText.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        CurrentLyricText.FontSize = (double)FindResource(_expanded ? "FontSize.FloatLyricDouble" : "FontSize.FloatLyric");
        ExpandButton.ToolTip = _expanded ? "只显示当前句" : "显示下一句";

        // 窗口大小不变，只让胶囊变高；圆角 22 → 24，边缘光晕随高度变化（GlassPolicy）
        var height = _expanded ? ExpandedHeight : CollapsedHeight;
        var radius = new CornerRadius(_expanded ? 24 : 22);
        LyricBorder.CornerRadius = radius;
        ShadowPlate.CornerRadius = radius;
        UpdateClip();
        GlassEdgeBlur.Radius = Math.Clamp(height * 0.2, 6, 22);
        LyricHost.BeginAnimation(HeightProperty, new DoubleAnimation(height, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private Geometry IconGeometry(string key) => (Geometry)FindResource(key);

    private void RenderMusic(MiyaIsland.Services.MusicState state)
    {
        var current = !state.HasSession ? "没有正在播放的音乐" : state.CurrentLine switch
        {
            "暂未找到同步歌词，可导入 LRC" => "暂未找到同步歌词",
            "歌词获取失败，可稍后重试或导入 LRC" => "歌词获取失败",
            _ => state.CurrentLine
        };
        var next = !state.HasSession ? "打开 Spotify 后会自动显示歌词" : state.CurrentLine switch
        {
            "正在匹配歌词…" => state.Title,
            "暂未找到同步歌词，可导入 LRC" => "可以在小岛中导入 LRC",
            "歌词获取失败，可稍后重试或导入 LRC" => "可稍后重试或导入 LRC",
            _ => state.NextLine
        };
        UpdateLyrics(current, next);
    }
    private void Close_Click(object sender, RoutedEventArgs e) => HideRequested?.Invoke();
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (System.Windows.Application.Current is App app && !app.IsExiting) { e.Cancel = true; HideRequested?.Invoke(); }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _clockTimer.Stop(); _snapTimer?.Stop();
        _music.StateChanged -= RenderMusic;
        base.OnClosed(e);
    }
}
