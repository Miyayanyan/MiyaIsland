using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MiyaIsland;

/// <summary>
/// 悬浮歌词拖两端改长度：只动宽度（和拖左端时的 Left），Top 和高度一概不碰，
/// 所以单行 / 双行的高度、玻璃裁剪都还是原来那套。窗口是胶囊四周加 16 DIP 阴影边距，
/// 改宽度时窗口、胶囊、背景图三者一起改；BackdropCapture 本来就监听窗口 SizeChanged 重采样。
/// 锁定位置时把手不接鼠标（见 UpdateLockVisual）。
/// </summary>
public partial class FloatingLyricsWindow
{
    private const double MinLyricWidth = 360;
    private const double MaxLyricWidth = 960;
    private const double DefaultLyricWidth = 560;

    private Border? _resizeHandle;      // 正在拖的把手，null = 没在拖
    private Point _resizePress;          // 按下时的屏幕坐标
    private double _resizeStartWidth;
    private double _resizeStartLeft;
    private double _resizeMax = MaxLyricWidth;

    private void ApplyLyricWidth(double width)
    {
        _lyricWidth = DesktopCompat.IsFinite(width) ? DesktopCompat.Clamp(width, MinLyricWidth, MaxLyricWidth) : DefaultLyricWidth;
        Width = _lyricWidth + CanvasMargin * 2;
        LyricHost.Width = _lyricWidth;
        BackdropImage.Width = _lyricWidth + CanvasMargin * 2;
    }

    private void LyricResize_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isLocked || sender is not Border handle) return;
        e.Handled = true;   // 别让胶囊自己的拖动 / 双击展开也收到这一下
        if (e.ClickCount == 2)
        {
            var old = _lyricWidth;
            ApplyLyricWidth(DefaultLyricWidth);
            Left += (old - _lyricWidth) / 2;   // 保持中心不动
            SaveLyricWidth();
            return;
        }
        _snapTimer?.Stop();
        var area = MiyaIsland.Services.WindowPosition.Area(this, MiyaIsland.Services.WindowPosition.Screen(this));
        _resizeMax = Math.Max(MinLyricWidth, Math.Min(MaxLyricWidth, area.Width - CanvasMargin * 2));
        _resizeHandle = handle;
        _resizePress = PointToScreen(e.GetPosition(this));
        _resizeStartWidth = _lyricWidth;
        _resizeStartLeft = Left;
        handle.CaptureMouse();
    }

    private void LyricResize_MouseMove(object sender, MouseEventArgs e)
    {
        if (_resizeHandle is null || !ReferenceEquals(sender, _resizeHandle) || e.LeftButton != MouseButtonState.Pressed) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var dx = (PointToScreen(e.GetPosition(this)) - _resizePress).X / dpi.DpiScaleX;
        var left = ReferenceEquals(_resizeHandle, LyricResizeLeft);
        ApplyLyricWidth(DesktopCompat.Clamp(_resizeStartWidth + (left ? -dx : dx), MinLyricWidth, _resizeMax));
        // 拖左端时右端钉住不动；拖右端时 Left 本来就不动。
        if (left) Left = _resizeStartLeft + _resizeStartWidth - _lyricWidth;
        e.Handled = true;
    }

    private void LyricResize_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_resizeHandle is null) return;
        EndLyricResize();
        e.Handled = true;
    }

    private void LyricResize_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_resizeHandle is not null) EndLyricResize();
    }

    private void EndLyricResize()
    {
        var handle = _resizeHandle;
        _resizeHandle = null;   // 先清状态，ReleaseMouseCapture 触发的 LostMouseCapture 才不会再进来
        if (handle?.IsMouseCaptured == true) handle.ReleaseMouseCapture();
        if (_lyricWidth != _resizeStartWidth) SaveLyricWidth();
    }

    private void SaveLyricWidth()
    {
        _preferences.FloatingLyricsWidth = Math.Round(_lyricWidth);
        ApplyLyricWidth(_preferences.FloatingLyricsWidth);
        // 拖左端 / 双击恢复都会挪 Left，位置一起存，免得下次打开跳回去。
        PositionChangedByUser?.Invoke(Left + CanvasMargin, Top + CanvasMargin);
        PreferencesChanged?.Invoke();   // App 在这里落盘并重新 ApplyPreferences
    }

    private void LyricResize_MouseEnter(object sender, MouseEventArgs e) => ShowResizeGrip(sender, true);
    private void LyricResize_MouseLeave(object sender, MouseEventArgs e) => ShowResizeGrip(sender, false);

    private void ShowResizeGrip(object sender, bool show)
    {
        var grip = ReferenceEquals(sender, LyricResizeLeft) ? LyricResizeLeftGrip : LyricResizeRightGrip;
        grip.BeginAnimation(OpacityProperty,
            new DoubleAnimation(show && !_isLocked ? 1 : 0, TimeSpan.FromMilliseconds(_preferences.ReduceMotion ? 0 : 120)));
    }
}
