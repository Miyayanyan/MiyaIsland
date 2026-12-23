using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MiyaIsland.Services;

/// <summary>Applies optics to the existing desktop image and observes the surface's mouse input.</summary>
internal sealed class LiquidGlassBackdrop
{
    private readonly FrameworkElement _surface;
    private readonly Image _image;
    private readonly BackdropCapture _capture;
    private LiquidGlassEffect? _effect;
    private bool _shaderFailed;
    private bool _pointerEnabled;
    private Rect _lens;
    private Point _point;
    private double _intensity;
    private bool _fading;
    private TimeSpan? _lastFrame;

    public LiquidGlassBackdrop(FrameworkElement surface, Image image, BackdropCapture capture)
    {
        _surface = surface;
        _image = image;
        _capture = capture;
        surface.AddHandler(UIElement.PreviewMouseMoveEvent, new MouseEventHandler(PointerMoved), true);
        surface.AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler(PointerMoved), true);
        surface.AddHandler(UIElement.PreviewMouseUpEvent, new MouseButtonEventHandler(PointerMoved), true);
        surface.MouseEnter += PointerMoved;
        surface.MouseLeave += (_, _) => FadePointer();
        surface.IsVisibleChanged += (_, _) =>
        {
            if (!surface.IsVisible) _effect?.SetPointer(default, 0);
        };
    }

    public void Update(Rect lens, double radius, double blurStrength, bool refract, bool pointerEnabled, double motion = 0, bool lucent = false, Models.AppearanceSettings? material = null)
    {
        _capture.SetRadius(lens.Height, blurStrength);
        if (!refract || !_capture.Enabled || _shaderFailed || lens.Width <= 0 || lens.Height <= 0)
        {
            _pointerEnabled = false;
            _effect?.SetPointer(default, 0);
            _capture.RestoreBlurEffect();
            return;
        }

        try
        {
            if (_effect is null || _effect.IsLucent != lucent)
                _effect = new LiquidGlassEffect(lucent);
            if (_image.Effect != _effect) _image.Effect = _effect;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException or InvalidOperationException or ArgumentException
            or System.Runtime.InteropServices.ExternalException)
        {
            _shaderFailed = true;
            _capture.RestoreBlurEffect();
            Trace.TraceWarning("Liquid Glass shader unavailable: " + ex.Message);
            return;
        }

        _lens = lens;
        _pointerEnabled = pointerEnabled;
        _effect.SetLens(new Size(_image.Width, _image.Height), lens, radius, blurStrength, motion);
        if (material != null) _effect.SetMaterial(material.GlassRefraction, material.GlassDispersion, material.GlassHighlight, material.GlassSaturation);
        UpdatePointer(Mouse.GetPosition(_surface), Mouse.LeftButton);
    }

    private long _lastMoveTick;
    private Point _lastLocalPoint = new(double.NaN, double.NaN);

    private void PointerMoved(object sender, MouseEventArgs e)
    {
        if (!_pointerEnabled) return;
        long now = Stopwatch.GetTimestamp();
        var pt = e.GetPosition(_surface);
        if (_intensity > 0 && now - _lastMoveTick < Math.Max(1, Stopwatch.Frequency / 80))
        {
            double dx = pt.X - _lastLocalPoint.X;
            double dy = pt.Y - _lastLocalPoint.Y;
            if ((dx * dx + dy * dy) < 4.0) return;
        }
        _lastMoveTick = now;
        _lastLocalPoint = pt;
        UpdatePointer(pt, e.LeftButton);
    }

    private void UpdatePointer(Point point, MouseButtonState leftButton)
    {
        var intensity = _pointerEnabled && _surface.IsMouseOver
            ? leftButton == MouseButtonState.Pressed ? 1.45 : 1
            : 0;
        if (intensity == 0) { FadePointer(); return; }
        StopFade();
        _point = new Point(point.X + _lens.X, point.Y + _lens.Y);
        _intensity = intensity;
        _effect?.SetPointer(_point, _intensity);
    }
        // 和 Lucent 一样：离开时折射焦点渐隐，而不是一帧消失。
    private void FadePointer()
    {
        if (_effect == null || _intensity <= 0) { _effect?.SetPointer(default, 0); return; }
        if (_fading) return;
        _fading = true; _lastFrame = null;
        CompositionTarget.Rendering += FadeTick;
    }
    private void StopFade()
    {
        if (!_fading) return;
        _fading = false; _lastFrame = null;
        CompositionTarget.Rendering -= FadeTick;
    }
    private void FadeTick(object? sender, EventArgs args)
    {
        var now = ((RenderingEventArgs)args).RenderingTime;
        double dt = _lastFrame is TimeSpan last ? DesktopCompat.Clamp((now - last).TotalSeconds, .001, .05) : 1d / 60;
        _lastFrame = now;
        _intensity *= Math.Exp(-10 * dt);
        if (_intensity < .004 || _surface.IsMouseOver)
        {
            StopFade();
            if (!_surface.IsMouseOver) { _intensity = 0; _effect?.SetPointer(default, 0); }
            return;
        }
        _effect?.SetPointer(_point, _intensity);
    }
}
