using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MiyaIsland;

public partial class FloatingLyricsWindow : Window
{
    private const double CollapsedHeight = 48;
    private const double ExpandedHeight = 92;
    private readonly double? _savedLeft;
    private readonly double? _savedTop;
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private bool _expanded;
    private string _currentText = string.Empty;
    private bool _isLocked;

    public event Action<double, double>? PositionChangedByUser;
    public event Action<bool>? LockChangedByUser;

    public FloatingLyricsWindow(double? savedLeft, double? savedTop, bool isLocked)
    {
        InitializeComponent();
        _savedLeft = savedLeft;
        _savedTop = savedTop;
        _isLocked = isLocked;
        _clockTimer.Tick += (_, _) => UpdateClock();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateClock();
        UpdateLockVisual();
        _clockTimer.Start();
        var area = SystemParameters.WorkArea;
        if (_savedLeft is double left && _savedTop is double top &&
            left < area.Right - 80 && left + Width > area.Left + 80 &&
            top < area.Bottom - 30 && top + Height > area.Top + 30)
        {
            Left = left;
            Top = top;
        }
        else
        {
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Bottom - Height - 70;
        }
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
        CurrentLyricText.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1,
            TimeSpan.FromMilliseconds(180)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut } });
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
            DragMove();
            PositionChangedByUser?.Invoke(Left, Top);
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
        ClockText.Cursor = _isLocked ? Cursors.Arrow : Cursors.SizeAll;
    }

    private void ToggleExpanded()
    {
        _expanded = !_expanded;
        NextLyricText.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        CurrentLyricText.TextTrimming = _expanded ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        CurrentLyricText.TextWrapping = _expanded ? TextWrapping.Wrap : TextWrapping.NoWrap;
        ExpandIcon.Data = IconGeometry(_expanded ? "Icon.ChevronUp" : "Icon.ChevronDown");
        ExpandButton.ToolTip = _expanded ? "收起" : "展开下一句";
        BeginAnimation(HeightProperty, new DoubleAnimation(
            _expanded ? ExpandedHeight : CollapsedHeight,
            TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private Geometry IconGeometry(string key) => (Geometry)FindResource(key);

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _clockTimer.Stop();
        base.OnClosed(e);
    }
}
