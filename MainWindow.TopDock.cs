using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MiyaIsland.Controls;
using MiyaIsland.Services;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Vector = System.Windows.Vector;

namespace MiyaIsland;

public partial class MainWindow
{
    private SnapGuide? _topCenterGuide;
    private SnapGuide? _topEdgeGuide;
    private bool _islandDragging;
    private bool _windowSliding;
    private bool _islandDragMoved;
    private bool _dragWasDocked;
    private bool _dragStartedDocked;
    private bool _dragNearTopSnap;
    private bool _dragStartedFromExpanded;
    private Point _dragScreenOrigin;
    private Point _dragWindowOrigin;
    private DpiScale _dragDpi = new(1, 1);
    private WorkArea _dragWorkArea;
    private double _liquidPullY;
    private long _lastTetherTick;
    private bool _cachedClipDocked;
    private double _cachedClipW = -1, _cachedClipH = -1, _cachedClipR = -1, _cachedClipEar = -1;

    internal bool IsTopDocked => _appearance is not null && _appearance.TopEdgeDock && !_appearance.QuietMode;

    internal void UpdateInteractionPerformancePause()
    {
        bool draggingOrSliding = _islandDragging || _windowSliding || _barResizing;
        if (_backdrop is not null)
            _backdrop.PauseSampling = _morphing || draggingOrSliding;
        IslandVisualizer?.SetInteractionPaused(draggingOrSliding);
        MusicPanelVisualizer?.SetInteractionPaused(draggingOrSliding);
        if (draggingOrSliding) StopLucent();
        else if (IsVisible && IslandHost is { IsMouseOver: true }) WakeLucent();
    }

    private IslandShape RestShapeForCurrentMode()
    {
        if (IsTopDocked)
        {
            double w = TopDockPolicy.ClampWidth(_appearance.TopDockWidth);
            double h = TopDockPolicy.ClampHeight(_appearance.TopDockHeight);
            return new IslandShape(w, h, Math.Min(h * 0.48, 16.0));
        }
        return _compact ? CompactShape : NormalBarShape;
    }

    private TopDockGeometry CurrentNotchGeometry(IslandShape shape)
    {
        if (!IsTopDocked)
            return new TopDockGeometry(shape.Width, shape.Height, 0, shape.Radius);
        double pullRatio = DesktopCompat.Clamp(_liquidPullY / TopDockPolicy.DetachPullThreshold, 0, 1);
        double dockFactor = 1.0 - pullRatio * 0.78;
        return TopDockPolicy.ComputeGeometry(shape.Width, shape.Height, _appearance.TopDockShoulderRadius, shape.Radius, dockFactor);
    }

    private void InitializeMicroInteractions()
    {
        MicroInteractions.AttachPointerBorderGlow(
            IslandHost,
            IslandPointerGlow,
            () => !_islandDragging && !_barResizing && !_morphing && !_windowSliding
                && _appearance.PointerBorderGlowEnabled && _appearance.CanAnimateMicroInteractions()
                && !(MusicPanel.IsVisible && MusicPanelShell.IsMouseOver),
            () => ThemeService.Current.Light);

        MicroInteractions.AttachPointerBorderGlow(
            MusicPanelShell,
            MusicPointerGlow,
            () => !_islandDragging && !_barResizing && !_morphing && !_windowSliding
                && _appearance.PointerBorderGlowEnabled && _appearance.CanAnimateMicroInteractions(),
            () => ThemeService.Current.Light);

        TasksPanel.TaskSparkRequested += (source, warm) => EmitSparkAt(source, warm: warm, count: warm ? 10 : 7);
    }

    private void ApplyTopDockVisuals(IslandShape shape, bool lucentActive)
    {
        bool docked = IsTopDocked;
        var geo = CurrentNotchGeometry(shape);
        double ear = docked ? geo.EarRadius : 0;
        double targetHostW = docked ? geo.TotalWidth : shape.Width;

        double tol = _morphing ? 0.05 : 1e-4;
        if (Math.Abs(IslandHost.Width - targetHostW) > tol) IslandHost.Width = targetHostW;
        if (Math.Abs(IslandHost.Height - shape.Height) > tol) IslandHost.Height = shape.Height;
        double targetEarMargin = ear > 0.1 ? ear : 0;
        if (Math.Abs(IslandInnerContent.Margin.Left - targetEarMargin) > tol)
            IslandInnerContent.Margin = targetEarMargin > 0 ? new Thickness(targetEarMargin, 0, targetEarMargin, 0) : new Thickness(0);

        bool geometryChanged = _cachedClipDocked != docked
            || Math.Abs(_cachedClipW - shape.Width) > tol
            || Math.Abs(_cachedClipH - shape.Height) > tol
            || Math.Abs(_cachedClipR - shape.Radius) > tol
            || Math.Abs(_cachedClipEar - ear) > tol;

        if (docked)
        {
            if (geometryChanged)
            {
                _cachedClipDocked = true;
                _cachedClipW = shape.Width;
                _cachedClipH = shape.Height;
                _cachedClipR = shape.Radius;
                _cachedClipEar = ear;

                var bottomCorners = new CornerRadius(0, 0, geo.BottomRadius, geo.BottomRadius);
                IslandBorder.CornerRadius = bottomCorners;
                ShadowPlate.CornerRadius = bottomCorners;
                Dispersion.CornerRadius = bottomCorners;

                var notchClip = MicroInteractions.CreateNotchGeometry(0, 0, geo);
                var rimGeo = MicroInteractions.CreateNotchRimGeometry(0, 0, geo);
                IslandBorder.Clip = notchClip;
                NotchShadowPlate.Data = notchClip;
                NotchRimPath.Data = rimGeo;
            }

            if (!lucentActive)
            {
                NotchShadow.BlurRadius = IslandShadow.BlurRadius;
                NotchShadow.ShadowDepth = IslandShadow.ShadowDepth;
                NotchShadow.Opacity = IslandShadow.Opacity;
            }

            ShadowPlate.Visibility = Visibility.Collapsed;
            NotchShadowPlate.Visibility = lucentActive ? Visibility.Collapsed : Visibility.Visible;
            ClassicRimTopLeft.Visibility = Visibility.Collapsed;
            ClassicRimBottomRight.Visibility = Visibility.Collapsed;
            NotchRimPath.Visibility = lucentActive ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            if (geometryChanged)
            {
                _cachedClipDocked = false;
                _cachedClipW = shape.Width;
                _cachedClipH = shape.Height;
                _cachedClipR = shape.Radius;
                _cachedClipEar = 0;

                var radius = new CornerRadius(shape.Radius);
                IslandBorder.CornerRadius = radius;
                ShadowPlate.CornerRadius = radius;
                Dispersion.CornerRadius = radius;
                if (!_morphing || _bodyClock?.Running != true)
                {
                    var rectClip = new RectangleGeometry(new Rect(0, 0, shape.Width, shape.Height), shape.Radius, shape.Radius);
                    rectClip.Freeze();
                    IslandBorder.Clip = rectClip;
                }
            }

            NotchShadowPlate.Visibility = Visibility.Collapsed;
            NotchRimPath.Visibility = Visibility.Collapsed;
            ClassicRimTopLeft.Visibility = Visibility.Visible;
            ClassicRimBottomRight.Visibility = Visibility.Visible;
            ShadowPlate.Visibility = lucentActive ? Visibility.Collapsed : Visibility.Visible;
        }

        // Adapt collapsed top-dock header density (short / standard / wide) strictly from rest shape
        // so HeaderContent and TopDockClock never jump vertically or flash mid-morph.
        bool dockedRest = docked && !_expanded && !_greetingVisible && _activeReminder is null;
        if (dockedRest)
        {
            var rest = RestShapeForCurrentMode();
            int tier = TopDockPolicy.CollapsedDensityTier(rest.Width);
            HeaderContent.Height = rest.Height;
            CompactText.Visibility = tier >= 1 ? Visibility.Visible : Visibility.Collapsed;
            TopDockClock.Text = DateTime.Now.ToString("HH:mm");
            TopDockClock.Visibility = tier >= 2 ? Visibility.Visible : Visibility.Collapsed;
            StatusIndicator.Margin = new Thickness(
                tier == 0 ? 11 : 14,
                Math.Max(4, (rest.Height - StatusIndicator.Height) * 0.5),
                0, 0);
            if (tier == 0)
            {
                // Mini short notch: show subtle equalizer inside right side when playing
                CompactContent.Opacity = _lastMediaPlaying ? 1 : 0;
                CompactClock.Visibility = Visibility.Collapsed;
                CompactContent.HorizontalAlignment = HorizontalAlignment.Right;
                CompactContent.Margin = new Thickness(0, 0, 12, 0);
            }
            else
            {
                CompactContent.Opacity = 0;
                CompactClock.Visibility = Visibility.Visible;
                CompactContent.HorizontalAlignment = HorizontalAlignment.Left;
            }
        }
        else
        {
            CompactText.Visibility = Visibility.Visible;
            TopDockClock.Visibility = Visibility.Collapsed;
            CompactClock.Visibility = Visibility.Visible;
            CompactContent.HorizontalAlignment = HorizontalAlignment.Left;
        }
    }

    /// <summary>
    /// Lightweight geometry-only shoulder update during liquid tether pull:
    /// skips full SetIslandShape / UpdateBlur / ConfigureLucent churn on every MouseMove.
    /// </summary>
    private void ApplyTopDockTetherEarOnly(IslandShape shape)
    {
        if (!IsTopDocked) return;
        var geo = CurrentNotchGeometry(shape);
        double ear = geo.EarRadius;
        if (Math.Abs(_cachedClipEar - ear) < 0.75) return;

        _cachedClipDocked = true;
        _cachedClipW = shape.Width;
        _cachedClipH = shape.Height;
        _cachedClipR = shape.Radius;
        _cachedClipEar = ear;

        IslandHost.Width = geo.TotalWidth;
        IslandInnerContent.Margin = ear > 0.1 ? new Thickness(ear, 0, ear, 0) : new Thickness(0);

        var notchClip = MicroInteractions.CreateNotchGeometry(0, 0, geo);
        var rimGeo = MicroInteractions.CreateNotchRimGeometry(0, 0, geo);
        IslandBorder.Clip = notchClip;
        NotchShadowPlate.Data = notchClip;
        NotchRimPath.Data = rimGeo;

        if (LucentLayer.Visibility == Visibility.Visible)
        {
            double boxLeft = (CanvasWidth - shape.Width) / 2 - ear;
            var lucentClip = MicroInteractions.CreateNotchGeometry(boxLeft, CanvasMargin, geo);
            var lucentRim = MicroInteractions.CreateNotchRimGeometry(boxLeft, CanvasMargin, geo);
            _restDocked = true;
            _restEar = ear;
            _restContour = lucentClip;
            _restEdgeContour = lucentRim;
            LucentShadow.Data = lucentClip;
            LucentBody.Clip = lucentClip;
            LucentEdge.Data = LucentGlint.Data = lucentRim;
        }
    }

    internal void ApplyTopDockPosition(bool save = false)
    {
        if (!IsTopDocked) return;
        var area = WindowPosition.Area(this, WindowPosition.Screen(this));
        double scale = GetScale();
        _horizontalCenter = area.Center;
        Left = _horizontalCenter - Width / 2;
        Top = area.Top - CanvasMargin * scale;
        if (save && _positionRestored) SavePosition();
    }

    private void BeginUnifiedDrag(MouseButtonEventArgs e, bool fromExpanded)
    {
        if (_activeReminder is not null || _barResizing) return;
        _snapSlide?.Stop();
        _windowSliding = false;
        _islandDragging = true;
        _islandDragMoved = false;
        _dragStartedDocked = _dragWasDocked = IsTopDocked;
        _dragNearTopSnap = false;
        _dragStartedFromExpanded = fromExpanded;
        _liquidPullY = 0;
        _lastTetherTick = 0;
        _dragDpi = VisualTreeHelper.GetDpi(this);
        _dragWorkArea = WindowPosition.Area(this, WindowPosition.Screen(this));
        _dragScreenOrigin = PointToScreen(e.GetPosition(this));
        _dragWindowOrigin = new Point(Left, Top);
        UpdateInteractionPerformancePause();
        IslandHost.CaptureMouse();
        e.Handled = true;
    }

    private void HandleUnifiedDragMove(MouseEventArgs e)
    {
        if (!_islandDragging || e.LeftButton != MouseButtonState.Pressed) return;
        var screenNow = PointToScreen(e.GetPosition(this));
        var delta = new Vector(
            (screenNow.X - _dragScreenOrigin.X) / _dragDpi.DpiScaleX,
            (screenNow.Y - _dragScreenOrigin.Y) / _dragDpi.DpiScaleY);

        if (delta.Length > 4) _islandDragMoved = true;
        if (!_islandDragMoved || _appearance.IslandLocked)
        {
            e.Handled = true;
            return;
        }

        ReleaseHeader02();
        double scale = GetScale();
        double rawLeft = _dragWindowOrigin.X + delta.X;
        double rawTop = _dragWindowOrigin.Y + delta.Y;
        double rawCenter = rawLeft + Width / 2;
        double rawIslandTop = rawTop + CanvasMargin * scale;

        // Reuse cached monitor WorkArea; only re-query WinForms Screen when crossing monitor bounds.
        if (rawCenter < _dragWorkArea.Left || rawCenter > _dragWorkArea.Right ||
            rawIslandTop < _dragWorkArea.Top - 80 || rawIslandTop > _dragWorkArea.Bottom)
        {
            _dragDpi = VisualTreeHelper.GetDpi(this);
            _dragWorkArea = WindowPosition.Area(this, WindowPosition.Screen(this));
        }
        var area = _dragWorkArea;

        bool alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        bool liquid = _appearance.LiquidDragEnabled && _appearance.CanAnimateMicroInteractions();
        bool allowTopDockSnap = _dragStartedDocked && !_appearance.QuietMode;

        var result = TopDockPolicy.EvaluateDrag(
            rawCenter, rawIslandTop, area, alt, _dragWasDocked, delta.Y, liquid, allowTopDockSnap);

        if (result.JustDetached)
        {
            _dragWasDocked = false;
            _liquidPullY = 0;
            _appearance.TopEdgeDock = false;
            SparkOverlay.SetLiquidTether(false, 0, 0, 0, 0, 0, ThemeService.Current.Light);
            EmitSparkAtCanvas(new Point(CanvasWidth * 0.5, CanvasMargin + 6), warm: true, count: 11);
            SetIslandShape(_currentShape);
        }

        _liquidPullY = result.IsTethered ? result.PullAmount : 0;
        _dragNearTopSnap = allowTopDockSnap && result.NearSnapZone && result.Docked;

        _horizontalCenter = result.CenterX;
        double targetLeft = _horizontalCenter - Width / 2;
        double targetTop = result.IslandTop - CanvasMargin * scale;
        WindowPosition.MoveFast(this, targetLeft, targetTop, _dragDpi);

        if (result.IsTethered)
        {
            long nowTick = Stopwatch.GetTimestamp();
            if (nowTick - _lastTetherTick >= Stopwatch.Frequency / 120)
            {
                _lastTetherTick = nowTick;
                double pullRatio = result.PullAmount / TopDockPolicy.DetachPullThreshold;
                double tetherTop = Math.Max(0, CanvasMargin - (result.IslandTop - area.Top) / scale);
                SparkOverlay.SetLiquidTether(
                    true,
                    CanvasWidth * 0.5,
                    tetherTop,
                    CanvasMargin + 8,
                    _currentShape.Width,
                    pullRatio,
                    ThemeService.Current.Light);
                ApplyTopDockTetherEarOnly(_currentShape);
            }
        }
        else if (_lastTetherTick != 0)
        {
            _lastTetherTick = 0;
            SparkOverlay.SetLiquidTether(false, 0, 0, 0, 0, 0, ThemeService.Current.Light);
        }

        ShowTopSnapGuides(_dragNearTopSnap, area);
        e.Handled = true;
    }

    private void HandleUnifiedDragEnd(MouseButtonEventArgs e)
    {
        if (!_islandDragging) return;
        ReleaseHeader02(carry: !_islandDragMoved);
        _islandDragging = false;
        IslandHost.ReleaseMouseCapture();
        HideTopSnapGuides();
        SparkOverlay.SetLiquidTether(false, 0, 0, 0, 0, 0, ThemeService.Current.Light);
        _lastTetherTick = 0;

        bool wasMoved = _islandDragMoved;
        bool wasTethered = _liquidPullY > 0;
        bool snapToTop = _dragNearTopSnap;
        bool startedDocked = _dragStartedDocked;
        bool fromExpanded = _dragStartedFromExpanded;
        _islandDragMoved = false;
        _liquidPullY = 0;
        _dragNearTopSnap = false;
        _dragStartedDocked = false;

        if (!wasMoved)
        {
            UpdateInteractionPerformancePause();
            if (!fromExpanded && !_expanded)
            {
                EmitSparkAt(IslandHost, e, warm: false, count: 7);
                Expand();
            }
            e.Handled = true;
            return;
        }

        if (_appearance.IslandLocked)
        {
            UpdateInteractionPerformancePause();
            e.Handled = true;
            return;
        }

        if ((wasTethered || snapToTop) && startedDocked && !_appearance.QuietMode)
        {
            bool newlyDocked = !_appearance.TopEdgeDock;
            _appearance.TopEdgeDock = true;
            var area = WindowPosition.Area(this, WindowPosition.Screen(this));
            var dpi = VisualTreeHelper.GetDpi(this);
            double scale = GetScale();
            double targetLeft = area.Center - Width / 2;
            double targetTop = area.Top - CanvasMargin * scale;
            _snapSlide?.Stop();
            _windowSliding = true;
            UpdateInteractionPerformancePause();
            _snapSlide = WindowPosition.Slide(
                this,
                targetLeft,
                targetTop,
                (left, top) => { _horizontalCenter = left + Width / 2; WindowPosition.MoveFast(this, left, top, dpi); },
                () =>
                {
                    _windowSliding = false;
                    _horizontalCenter = area.Center;
                    Left = targetLeft;
                    Top = targetTop;
                    UpdateInteractionPerformancePause();
                    if (!_expanded && _activeReminder is null && !_greetingVisible)
                        MorphTo(RestShapeForCurrentMode(), expanding: false);
                    else
                        SetIslandShape(_currentShape);
                    if (newlyDocked)
                        EmitSparkAtCanvas(new Point(CanvasWidth * 0.5, CanvasMargin + 8), warm: true, count: 10);
                    SavePosition();
                    try { ((App)Application.Current).SettingsChangedFromIsland(); } catch { }
                });
        }
        else
        {
            bool wasDockedBefore = startedDocked || _appearance.TopEdgeDock;
            _appearance.TopEdgeDock = false;
            if (wasDockedBefore)
            {
                if (!_expanded && _activeReminder is null && !_greetingVisible)
                {
                    _compact = EffectiveRestStyle != "Normal";
                    MorphTo(RestShapeForCurrentMode(), expanding: false);
                }
                else
                {
                    SetIslandShape(_currentShape);
                }
                try { ((App)Application.Current).SettingsChangedFromIsland(); } catch { }
            }
            SnapAfterDrag();
        }

        e.Handled = true;
    }

    private void ShowTopSnapGuides(bool visible, WorkArea area)
    {
        if (!visible)
        {
            HideTopSnapGuides();
            return;
        }
        _topCenterGuide ??= new SnapGuide(this);
        _topEdgeGuide ??= new SnapGuide(this);
        _topCenterGuide.ShowAt(new Rect(area.Center - 0.5, area.Top, 1, 108));
        double bandW = Math.Min(area.Width - 40, (_expanded ? ExpandedWidth : TopDockPolicy.ClampWidth(_appearance.TopDockWidth)) * GetScale() + 44);
        _topEdgeGuide.ShowAt(new Rect(area.Center - bandW * 0.5, area.Top, bandW, 3));
    }

    private void HideTopSnapGuides()
    {
        if (_topCenterGuide is { IsVisible: true }) _topCenterGuide.Hide();
        if (_topEdgeGuide is { IsVisible: true }) _topEdgeGuide.Hide();
    }

    private void CloseTopSnapGuides()
    {
        _topCenterGuide?.Close();
        _topEdgeGuide?.Close();
        _topCenterGuide = _topEdgeGuide = null;
    }

    internal void EmitSparkAt(UIElement? source, MouseEventArgs? ev = null, bool warm = false, int count = 9)
    {
        if (!_appearance.ClickSparkEnabled || !_appearance.CanAnimateMicroInteractions() || SparkOverlay is null)
            return;

        Point pt;
        if (ev is not null)
        {
            pt = ev.GetPosition(IslandCanvas);
        }
        else if (source is FrameworkElement fe && fe.IsVisible && fe.ActualWidth > 0 && fe.ActualHeight > 0)
        {
            try
            {
                pt = fe.TranslatePoint(new Point(fe.ActualWidth * 0.5, fe.ActualHeight * 0.5), IslandCanvas);
            }
            catch (InvalidOperationException)
            {
                return;
            }
        }
        else
        {
            return;
        }

        EmitSparkAtCanvas(pt, warm, count);
    }

    private void EmitSparkAtCanvas(Point canvasPoint, bool warm = false, int count = 9)
    {
        if (!_appearance.ClickSparkEnabled || !_appearance.CanAnimateMicroInteractions() || SparkOverlay is null)
            return;
        SparkOverlay.Emit(canvasPoint, count, warm, ThemeService.Current.Light);
    }
}
