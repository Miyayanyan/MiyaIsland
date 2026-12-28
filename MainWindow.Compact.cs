using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MiyaIsland.Services;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace MiyaIsland;

public partial class MainWindow
{
    private bool? _equalizerPlaying;
    private bool _pillHasReminder;
    private void UpdatePillReminderDot() => PillReminderDot.Visibility=_compact && !_expanded && !_greetingVisible && _activeReminder is null && EffectiveRestStyle=="Pill" && _pillHasReminder?Visibility.Visible:Visibility.Collapsed;
    private void HideIsland_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).SetIslandVisible(false);
    private void CompactMode_Click(object sender, RoutedEventArgs e)
    {
        Collapse();
    }
    private void UpdateCompactContent()
    {
        if (EffectiveRestStyle == "Pill" && _compact && !_expanded) UpdatePillSummary();
        Equalizer.Visibility=_lastMediaPlaying?Visibility.Visible:Visibility.Collapsed;
        var clockText = DateTime.Now.ToString("HH:mm");
        CompactClock.Text = clockText;
        TopDockClock.Text = clockText;
        if(_compact && EffectiveRestStyle=="Pill" && !_appearance.AvatarEnabled)StatusIndicator.Visibility=_lastMediaPlaying?Visibility.Hidden:Visibility.Visible;
        var animate = _lastMediaPlaying && !_appearance.ReduceMotion && !_appearance.QuietMode;
        if (_equalizerPlaying == animate) return;
        UpdateAvatarGeometry();
        _equalizerPlaying = animate;
        // ScaleY, never Height: animating Height invalidated layout for the
        // whole island host on every frame while music played, which dragged
        // the breathing light and everything else with it.
        foreach (var (bar, height) in new[] { (Bar1, 5d), (Bar2, 11d), (Bar3, 7d) })
        {
            if (bar.RenderTransform is not ScaleTransform scale)
            {
                scale = new ScaleTransform();
                bar.RenderTransform = scale;
                bar.RenderTransformOrigin = new Point(.5, .5);
                bar.UseLayoutRounding = false;
                bar.SnapsToDevicePixels = false;
            }
            if (animate)
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(4 / height, 1, TimeSpan.FromMilliseconds(450 + height*20)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            else { scale.BeginAnimation(ScaleTransform.ScaleYProperty, null); scale.ScaleY = 1; }
        }
    }
    private void UpdatePillSummary()
    {
        var summary=_scheduler.GetSummary(DateTime.Now);
        var overdue=summary.OverdueCount>0;
        var due=overdue || _reminderQueue.Count>0 || _activeReminder is not null || (summary.Next?.Time is DateTime at && at<=DateTime.Now.AddMinutes(30));
        _pillHasReminder=due;UpdatePillReminderDot();
        PillReminderDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,overdue?"Brush.Overdue":"Brush.Warning");
    }
    private void Compact_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_compact || _activeReminder is not null) return;
        BeginUnifiedDrag(e, fromExpanded: false);
    }
    private void Compact_MouseMove(object sender, MouseEventArgs e)
    {
        if (_islandDragging) { HandleUnifiedDragMove(e); return; }
        HandleBarHoverExpand(e);
    }
    private void Compact_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_islandDragging) return;
        HandleUnifiedDragEnd(e);
    }
    private void RestorePosition()
    {
        var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == _appearance.IslandMonitor);
        if (IsTopDocked)
        {
            var area = WindowPosition.Area(this, screen ?? WindowPosition.Screen(this));
            _horizontalCenter = area.Center;
            Left = _horizontalCenter - Width / 2;
            Top = area.Top - CanvasMargin * GetScale();
            return;
        }
        if (screen is not null && _appearance.IslandLeft is { } left && _appearance.IslandTop is { } top &&
            PositionPolicy.CanRestore(left,top,_currentShape.Width*GetScale(),_currentShape.Height*GetScale(),WindowPosition.Area(this,screen)))
        { _horizontalCenter = _appearance.IslandCenter ?? left + _currentShape.Width*GetScale()/2; Left = _horizontalCenter - Width/2; Top = top - CanvasMargin*GetScale(); }
        else CenterAtTop();
    }
    private void SavePosition()
    {
        _appearance.IslandLeft = _horizontalCenter - _currentShape.Width*GetScale()/2;
        _appearance.IslandCenter = _horizontalCenter;
        _appearance.IslandTop = Top + CanvasMargin*GetScale();
        _appearance.IslandMonitor = WindowPosition.Screen(this).DeviceName;
        try { _appearanceService.Save(_appearance); } catch (Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
    }
    private void SnapAfterDrag()
    {
        var area = WindowPosition.Area(this, WindowPosition.Screen(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        var snapped = PositionPolicy.Snap(_horizontalCenter, Top + CanvasMargin * GetScale(), area, area.Top + 8, Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));
        double targetLeft = snapped.Center - Width / 2;
        double targetTop = snapped.Top - CanvasMargin * GetScale();
        _snapSlide?.Stop();
        _windowSliding = true;
        UpdateInteractionPerformancePause();
        _snapSlide = WindowPosition.Slide(this, targetLeft, targetTop,
            (left, top) => { _horizontalCenter = left + Width / 2; WindowPosition.MoveFast(this, left, top, dpi); },
            () =>
            {
                _windowSliding = false;
                _horizontalCenter = snapped.Center;
                Left = targetLeft;
                Top = targetTop;
                UpdateInteractionPerformancePause();
                SavePosition();
            });
    }
}
