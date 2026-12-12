using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Point = System.Windows.Point;
using System.Windows.Threading;
using MiyaIsland.Services;

namespace MiyaIsland;

public partial class MainWindow
{
    private LucentProfile? _profile;
    private LiquidGlassEffect? _lucent;
    private DispatcherTimer? _lucentTimer;
    private bool _lucentFailed, _animateGlass;
    private double _hover, _peak, _lean, _phase;
    private Point _cursor;
    private Rect _glassBox;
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
        _animateGlass = enabled && animate;
        if (!_animateGlass)
        {
            _lucentTimer?.Stop();
            _hover = _peak = _lean = 0;
        }
        if (!enabled) return false;

        if (_lucentTimer == null)
        {
            _lucentTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
                { Interval = TimeSpan.FromMilliseconds(32) };
            _lucentTimer.Tick += (_, _) => TickLucent();
            IslandHost.MouseEnter += (_, _) => WakeLucent();
            IslandHost.MouseLeave += (_, _) => WakeLucent();
            IslandHost.AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler((_, _) => WakeLucent()), true);
            IslandHost.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => WakeLucent()), true);
            IslandHost.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler((_, _) => WakeLucent()), true);
            IsVisibleChanged += (_, _) => { if (IsVisible) WakeLucent(); else _lucentTimer.Stop(); };
        }

        var shape = _currentShape;
        _glassBox = new Rect((CanvasWidth - shape.Width) / 2, CanvasMargin, shape.Width, shape.Height);
        _lucent!.SetLens(new Size(CanvasWidth, CanvasHeight), _glassBox, shape.Radius, _appearance.BlurStrength, motion);
        PaintLucent();
        WakeLucent();
        return true;
    }

    private void WakeLucent()
    {
        if (_animateGlass && IsVisible && _lucentTimer is { IsEnabled: false })
            _lucentTimer.Start();
    }

    private void TickLucent()
    {
        if (!_animateGlass || !IsVisible || _backdrop?.Enabled != true)
        {
            _lucentTimer!.Stop();
            return;
        }
        bool over = IslandHost.IsMouseOver;
        bool music = _appearance.GlassMusicWave && _lastMediaPlaying;
        double target = !over ? 0 : Mouse.LeftButton == MouseButtonState.Pressed ? 1.42 : 1;
        var next = over ? Mouse.GetPosition(IslandCanvas) : _cursor;
        if (_hover <= .001) _cursor = next;
        var delta = next - _cursor;
        _lean = Lerp(_lean, Math.Clamp(delta.X / 24, -1, 1), .4);
        _cursor += delta * .54;
        _hover = Lerp(_hover, target, .36);
        double volume = music ? Math.Sqrt(Math.Clamp(_volume.PlaybackPeak(), 0, 1)) : 0;
        _peak = Lerp(_peak, volume, volume > _peak ? .68 : .20);
        _phase += .032;
        if (_peak < .004) _peak = 0;
        if (Math.Abs(_hover-target) < .003) _hover = target;
        bool settled = _hover == target && delta.Length < .15 && Math.Abs(_lean) < .01 && _peak == 0;
        if (settled)
        {
            _cursor = next;
            _lean = 0;
            if (!music) _lucentTimer!.Stop();
        }
        PaintLucent();
    }

    private void PaintLucent()
    {
        var contour = _profile!.Draw(_glassBox, _currentShape.Radius, _cursor.X, _hover, _lean, _peak, _phase);
        LucentBody.Clip = LucentShadow.Data = LucentEdge.Data = LucentGlint.Data = contour;
        _lucent!.SetPointer(_cursor, _hover);
        _shine.Center = _shine.GradientOrigin = new Point(_cursor.X, _glassBox.Top - _profile.LiftAt(_cursor.X));
        LucentGlint.Opacity = Math.Min(1, _hover * .88);
    }
}
