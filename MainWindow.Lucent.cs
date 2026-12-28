using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Point = System.Windows.Point;
using MiyaIsland.Services;

namespace MiyaIsland;

public partial class MainWindow
{
    private LucentProfile? _profile;
    private LiquidGlassEffect? _lucent;
    private bool _lucentRendering, _lucentWired, _lucentLeaving;
    private TimeSpan? _lastLucentFrame;
    private double _volumeSampleAge, _volumeSample;
    private Geometry? _restContour;
    private Geometry? _restEdgeContour;
    private bool _lucentFailed, _animateGlass;
    private double _hover, _peak, _lean, _phase;
    private Point _cursor;
    private Rect _glassBox;
    private double _restEar = -1;
    private bool _restDocked;
    private double _lucentImageHeight = -1;
    private (double R, double D, double H, double S) _lastLucentMaterial = (-1, -1, -1, -1);
    private readonly RadialGradientBrush _shine = new(Colors.White, Colors.Transparent)
        { MappingMode = BrushMappingMode.Absolute, RadiusX = 43, RadiusY = 24 };

    private bool ConfigureLucent(bool enabled, bool animate, double motion)
    {
        if (enabled && !_lucentFailed && _lucent == null)
        {
            try
            {
                _profile = new LucentProfile((int)CanvasWidth);
                _lucent = new LiquidGlassEffect(true, _profile.Brush);
                LucentImage.Effect = _lucent;
                LucentGlint.Stroke = _shine;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
                or BadImageFormatException or InvalidOperationException or ArgumentException
                or System.Runtime.InteropServices.ExternalException)
            {
                Trace.TraceWarning("Lucent unavailable: " + ex.Message);
                _lucentFailed = true;
            }
        }
        enabled &= !_lucentFailed;
        LucentLayer.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        bool docked = IsTopDocked;
        _animateGlass = enabled && animate && _expanded && !docked;
        if (!enabled)
        {
            if (_hover != 0) RestLucent(); else StopLucent();
            return false;
        }

        if (!_lucentWired)
        {
            _lucentWired = true;
            IslandHost.MouseEnter += (_, _) => WakeLucent();
            IslandHost.MouseLeave += (_, _) => LeaveLucent();
            IslandHost.AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler((_, _) => WakeLucent()), true);
            IslandHost.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => WakeLucent()), true);
            IslandHost.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler((_, _) => WakeLucent()), true);
            IsVisibleChanged += (_, _) => { if (IsVisible) WakeLucent(); else RestLucent(); };
        }

        var shape = _currentShape;
        var notchGeo = CurrentNotchGeometry(shape);
        double ear = docked ? notchGeo.EarRadius : 0;
        var nextBox = new Rect((CanvasWidth - shape.Width) / 2, CanvasMargin, shape.Width, shape.Height);
        bool boxChanged = _glassBox != nextBox || _restDocked != docked || Math.Abs(_restEar - ear) > 0.05;
        _glassBox = nextBox;
        // Preserve pixel coordinates and the profile's horizontal UV. Round up in
        // bands to avoid allocating a new effect surface for every morph frame.
        double height = Math.Min(CanvasHeight, 32 * Math.Ceiling((_glassBox.Bottom + 24) / 32));
        if (Math.Abs(_lucentImageHeight - height) > 0.1)
        {
            _lucentImageHeight = height;
            LucentImage.Height = height;
            LucentTexture.Viewbox = new Rect(0, 0, 1, height / CanvasHeight);
        }
        var lensBox = docked
            ? new Rect(_glassBox.Left - ear, _glassBox.Top, notchGeo.TotalWidth, _glassBox.Height)
            : _glassBox;
        _lucent!.SetLens(new Size(CanvasWidth, height), lensBox, shape.Radius, _appearance.BlurStrength, motion);
        var mat = (_appearance.GlassRefraction, _appearance.GlassDispersion, _appearance.GlassHighlight, _appearance.GlassSaturation);
        if (mat != _lastLucentMaterial)
        {
            _lastLucentMaterial = mat;
            _lucent.SetMaterial(mat.Item1, mat.Item2, mat.Item3, mat.Item4);
        }

        if (_restContour == null || boxChanged || (_restContour is RectangleGeometry rg && rg.RadiusX != shape.Radius))
        {
            _restDocked = docked;
            _restEar = ear;
            if (docked)
            {
                _restContour = Controls.MicroInteractions.CreateNotchGeometry(_glassBox.Left - ear, _glassBox.Top, notchGeo);
                _restEdgeContour = Controls.MicroInteractions.CreateNotchRimGeometry(_glassBox.Left - ear, _glassBox.Top, notchGeo);
            }
            else
            {
                var rect = new RectangleGeometry(_glassBox, shape.Radius, shape.Radius);
                rect.Freeze();
                _restContour = rect;
                _restEdgeContour = rect;
            }
            LucentShadow.Data = _restContour;
        }
        // One animation owner at a time. The morph already runs on the WPF clock.
        if (_morphing || _islandDragging || _windowSliding || _barResizing || !_animateGlass || !IslandHost.IsMouseOver || _hover == 0)
            RestLucent();
        WakeLucent();
        return true;
    }

    private void WakeLucent()
    {
        if (IslandHost.IsMouseOver) _lucentLeaving = false;
        if (!_animateGlass || !IsVisible || _morphing || _islandDragging || _windowSliding || _barResizing || !IslandHost.IsMouseOver || _lucentRendering) return;
        _lucentRendering = true;
        CompositionTarget.Rendering += TickLucent;
    }

    // 鼠标离开时不瞬间复位：让水滴、高光和音乐波纹在约 0.3 秒内自然落回去。
    private void LeaveLucent()
    {
        if (_hover == 0 || !_animateGlass || !IsVisible || _morphing || _islandDragging || _windowSliding || _barResizing) { RestLucent(); return; }
        _lucentLeaving = true;
        if (_lucentRendering) return;
        _lucentRendering = true;
        CompositionTarget.Rendering += TickLucent;
    }

    private void StopLucent()
    {
        if (!_lucentRendering) return;
        CompositionTarget.Rendering -= TickLucent;
        _lucentRendering = false;
        _lastLucentFrame = null;
    }

    private void RestLucent()
    {
        StopLucent();
        if (_restContour == null || _profile == null || _lucent == null) return;
        if (_hover != 0 || _peak != 0)
        {
            _profile.Draw(_glassBox, _currentShape.Radius, 0, 0, 0, 0, 0);
            _lucent.SetPointer(default, 0);
        }
        _lucentLeaving = false;
        _hover = _peak = _lean = _volumeSample = 0;
        _volumeSampleAge = 1;
        _cursor = default;
        LucentGlint.Opacity = 0;
        LucentBody.Clip = _restContour;
        LucentEdge.Data = LucentGlint.Data = _restEdgeContour ?? _restContour;
    }

    private void TickLucent(object? sender, EventArgs args)
    {
        if (!_animateGlass || !IsVisible || _morphing || _islandDragging || _windowSliding || _barResizing || _backdrop?.Enabled != true)
        {
            RestLucent();
            return;
        }
        var next = Mouse.GetPosition(IslandCanvas);
        if (!IslandHost.IsMouseOver || _restContour?.FillContains(next) != true) _lucentLeaving = true;

        var now = ((RenderingEventArgs)args).RenderingTime;
        if (_lastLucentFrame == now) return;
        double dt = _lastLucentFrame is TimeSpan last
            ? DesktopCompat.Clamp((now - last).TotalSeconds, .001, .05) : 1d / 60;
        _lastLucentFrame = now;
        double Blend(double rate) => 1 - Math.Exp(-rate * dt);
        if (_lucentLeaving)
        {
            _hover = Lerp(_hover, 0, Blend(10));
            _peak = Lerp(_peak, 0, Blend(8));
            _lean = Lerp(_lean, 0, Blend(10));
            _phase += dt;
            if (_hover < .004) { RestLucent(); return; }
            var fading = _profile!.Draw(_glassBox, _currentShape.Radius, _cursor.X, _hover, _lean, _peak, _phase);
            LucentBody.Clip = LucentEdge.Data = LucentGlint.Data = fading;
            _lucent!.SetPointer(_cursor, _hover);
            LucentGlint.Opacity = Math.Min(1, _hover * .88);
            return;
        }
        double target = Mouse.LeftButton == MouseButtonState.Pressed ? 1.42 : 1;
        if (_hover == 0) _cursor = next;
        var delta = next - _cursor;
        _lean = Lerp(_lean, DesktopCompat.Clamp(delta.X / 24, -1, 1), Blend(16));
        _cursor += delta * Blend(25);
        _hover = Lerp(_hover, target, Blend(16));

        bool music = _appearance.GlassMusicWave && _lastMediaPlaying;
        _volumeSampleAge += dt;
        if (!music) _volumeSample = 0;
        else if (_volumeSampleAge >= .04)
        {
            _volumeSample = Math.Sqrt(DesktopCompat.Clamp(_volume.PlaybackPeak(), 0, 1));
            _volumeSampleAge = 0;
        }
        _peak = Lerp(_peak, _volumeSample, Blend(_volumeSample > _peak ? 35 : 7));
        _phase += dt;
        if (_peak < .004) _peak = 0;
        if (Math.Abs(_hover-target) < .003) _hover = target;
        if (_hover == target && delta.Length < .15 && Math.Abs(_lean) < .01 && _peak == 0)
        {
            _cursor = next;
            _lean = 0;
            if (!music) StopLucent();
        }
        var contour = _profile!.Draw(_glassBox, _currentShape.Radius, _cursor.X, _hover, _lean, _peak, _phase);
        LucentBody.Clip = LucentEdge.Data = LucentGlint.Data = contour;
        _lucent!.SetPointer(_cursor, _hover);
        _shine.Center = _shine.GradientOrigin = new Point(_cursor.X, _glassBox.Top - _profile.LiftAt(_cursor.X));
        LucentGlint.Opacity = Math.Min(1, _hover * .88);
    }
}
