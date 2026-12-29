using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MiyaIsland.Services;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace MiyaIsland;

/// <summary>
/// 普通条（Normal Bar）左右边缘横向拖拽调整长度，沿用悬浮歌词的操作习惯：
/// 仅在普通条未锁定且处于收起态时启用；只改横向宽度与水平中心（固定对侧边缘不动），
/// 高度、圆角、字号、图标与内容比例保持不变；双击边缘恢复默认宽度（210 DIP）。
/// </summary>
public partial class MainWindow
{
    private const double BarResizeHandleWidth = 10;

    private Border? _barResizeHandle;
    private bool _barResizing;
    private bool _barEdgeEntered;
    private Point _barResizePress;
    private double _barResizeStartWidth;
    private double _barResizeStartCenter;
    private DpiScale _barResizeDpi = new(1, 1);
    private WorkArea _barResizeWorkArea;

    internal bool CanResizeNormalBar =>
        !_expanded && !_compact && !IsTopDocked && !_appearance.QuietMode
        && EffectiveRestStyle == "Normal"
        && _activeReminder is null && !_greetingVisible
        && !_appearance.IslandLocked;

    private void UpdateBarResizeHandles()
    {
        if (BarResizeLeft is null || BarResizeRight is null) return;
        bool enabled = CanResizeNormalBar;
        var vis = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (BarResizeLeft.Visibility != vis) BarResizeLeft.Visibility = vis;
        if (BarResizeRight.Visibility != vis) BarResizeRight.Visibility = vis;
        BarResizeLeft.IsHitTestVisible = BarResizeRight.IsHitTestVisible = enabled;
        if (!enabled)
        {
            _barEdgeEntered = false;
            if (_barResizing) EndBarResize(save: false);
            BarResizeLeftGrip.BeginAnimation(OpacityProperty, null);
            BarResizeRightGrip.BeginAnimation(OpacityProperty, null);
            BarResizeLeftGrip.Opacity = BarResizeRightGrip.Opacity = 0;
        }
    }

    private bool IsPointerOnBarResizeEdge(MouseEventArgs e)
    {
        if (!CanResizeNormalBar || IslandHost is null) return false;
        if (BarResizeLeft.IsMouseOver || BarResizeRight.IsMouseOver) return true;
        var x = e.GetPosition(IslandHost).X;
        double w = IslandHost.ActualWidth > 0 ? IslandHost.ActualWidth : NormalBarWidth;
        return x <= BarResizeHandleWidth + 1 || x >= w - (BarResizeHandleWidth + 1);
    }

    private void HandleBarHoverExpand(MouseEventArgs e)
    {
        if (!_barEdgeEntered || _islandDragging || _barResizing || _expanded || !CanResizeNormalBar) return;
        if (IslandHost.IsMouseOver && !IsPointerOnBarResizeEdge(e))
        {
            _barEdgeEntered = false;
            Expand();
        }
    }

    private void BarResize_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!CanResizeNormalBar || sender is not Border handle) return;
        _barEdgeEntered = false;
        e.Handled = true;

        if (e.ClickCount == 2)
        {
            ResetNormalBarWidth();
            return;
        }

        _snapSlide?.Stop();
        _windowSliding = false;
        StopMotion02();
        _barResizeDpi = VisualTreeHelper.GetDpi(this);
        _barResizeWorkArea = WindowPosition.Area(this, WindowPosition.Screen(this));
        _barResizeHandle = handle;
        _barResizing = true;
        _barResizePress = PointToScreen(e.GetPosition(this));
        _barResizeStartWidth = NormalBarWidth;
        if (double.IsNaN(_horizontalCenter)) _horizontalCenter = Left + Width / 2;
        _barResizeStartCenter = _horizontalCenter;
        UpdateInteractionPerformancePause();
        handle.CaptureMouse();
    }

    private void BarResize_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_barResizing || _barResizeHandle is null || !ReferenceEquals(sender, _barResizeHandle) ||
            e.LeftButton != MouseButtonState.Pressed)
            return;

        double dx = (PointToScreen(e.GetPosition(this)) - _barResizePress).X / _barResizeDpi.DpiScaleX;
        bool fromLeft = ReferenceEquals(_barResizeHandle, BarResizeLeft);
        var res = NormalBarWidthPolicy.ComputeResize(
            _barResizeStartWidth, _barResizeStartCenter, dx, fromLeft, _barResizeWorkArea, GetScale());

        ApplyLiveNormalBarResize(res.Width, res.CenterX, moveFast: true);
        e.Handled = true;
    }

    private void BarResize_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_barResizing) return;
        EndBarResize(save: true);
        e.Handled = true;
    }

    private void BarResize_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_barResizing) EndBarResize(save: true);
    }

    internal void ApplyLiveNormalBarResize(double width, double centerX, bool moveFast)
    {
        double clamped = NormalBarWidthPolicy.Clamp(width);
        _appearance.NormalBarWidth = clamped;
        _horizontalCenter = centerX;
        double targetLeft = _horizontalCenter - Width / 2;
        if (moveFast) WindowPosition.MoveFast(this, targetLeft, Top, _barResizeDpi);
        else Left = targetLeft;
        SetIslandShape(NormalBarShape);
    }

    private void ResetNormalBarWidth()
    {
        var area = WindowPosition.Area(this, WindowPosition.Screen(this));
        if (double.IsNaN(_horizontalCenter)) _horizontalCenter = Left + Width / 2;
        double center = NormalBarWidthPolicy.ClampCenterForWidth(
            _horizontalCenter, NormalBarWidthPolicy.DefaultWidth, area, GetScale());
        ApplyLiveNormalBarResize(NormalBarWidthPolicy.DefaultWidth, center, moveFast: false);
        SaveNormalBarWidth();
    }

    private void EndBarResize(bool save)
    {
        var handle = _barResizeHandle;
        _barResizeHandle = null;
        _barResizing = false;
        if (handle?.IsMouseCaptured == true) handle.ReleaseMouseCapture();

        double finalWidth = Math.Round(NormalBarWidthPolicy.Clamp(_appearance.NormalBarWidth));
        _appearance.NormalBarWidth = finalWidth;
        if (!double.IsNaN(_horizontalCenter)) Left = _horizontalCenter - Width / 2;
        if (CanResizeNormalBar) SetIslandShape(NormalBarShape);
        UpdateInteractionPerformancePause();
        UpdateBlur();

        if (save && Math.Abs(finalWidth - _barResizeStartWidth) >= 0.5)
            SaveNormalBarWidth();
    }

    private void SaveNormalBarWidth()
    {
        _appearance.NormalBarWidth = Math.Round(NormalBarWidthPolicy.Clamp(_appearance.NormalBarWidth));
        SavePosition();
        try { ((App)Application.Current).SettingsChangedFromIsland(); } catch { }
    }

    private void BarResize_MouseEnter(object sender, MouseEventArgs e) => ShowBarResizeGrip(sender, true);

    private void BarResize_MouseLeave(object sender, MouseEventArgs e)
    {
        ShowBarResizeGrip(sender, false);
        if (_barEdgeEntered && !_barResizing && CanResizeNormalBar && IslandHost.IsMouseOver && !IsPointerOnBarResizeEdge(e))
        {
            _barEdgeEntered = false;
            Expand();
        }
    }

    private void ShowBarResizeGrip(object sender, bool show)
    {
        var grip = ReferenceEquals(sender, BarResizeLeft) ? BarResizeLeftGrip : BarResizeRightGrip;
        grip.BeginAnimation(OpacityProperty,
            new DoubleAnimation(show && CanResizeNormalBar ? 1 : 0,
                TimeSpan.FromMilliseconds(_appearance.ReduceMotion ? 0 : 120)));
    }
}
