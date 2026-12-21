using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using MiyaIsland.Models;
using MiyaIsland.Services;

namespace MiyaIsland.Controls;

/// <summary>
/// Lucent liquid-glass music visualizer surface.
/// Renders 8 refined dynamic themes via retained-minimal WPF DrawingContext calls without
/// per-frame layout invalidation or heavy Effect shaders on text.
/// Automatically sleeps (unhooks CompositionTarget.Rendering) when paused, silent, or hidden.
/// </summary>
public sealed class MusicVisualizerView : FrameworkElement
{
    private const int RipplePoolSize = 6;
    private const int WaveControlPoints = 18;

    private struct RipplePulse
    {
        public bool Active;
        public double X;
        public double Y;
        public double Age;
        public double Duration;
        public double Strength;
        public bool Secondary;
    }

    private readonly AudioVisualizerService _service;
    private readonly VisualizerFrame _frame = new();
    private readonly VisualizerDemoSignal _demo = new();
    private readonly RipplePulse[] _ripples = new RipplePulse[RipplePoolSize];
    private readonly Point[] _wavePoints = new Point[WaveControlPoints];
    private readonly double[] _spectrumSmooth = new double[VisualizerFrame.BandCount];

    private VisualizerRenderOptions _options = new(false, VisualizerTheme.Off, VisualizerColorMode.AlbumCover, "#FF8B7CFF", 1, 1, 0.65, 0.72, 45);
    private GlassPalette _glass = ThemeService.Current;
    private VisualizerPalette _currentPalette;
    private VisualizerPalette _targetPalette;
    private bool _paletteInitialized;
    private bool _colorTransitioning;

    private bool _active;
    private bool _useDemoSignal;
    private bool _acquired;
    private bool _rendering;
    private bool _wakeQueued;
    private bool _manualTestMode;
    private TimeSpan? _lastRenderTime;
    private double _frameAccumulator;
    private double _rippleCooldown;
    private int _nextRippleIndex;
    private float _prevBeat;

    public VisualizerSurface Surface { get; set; } = VisualizerSurface.MainIsland;

    public bool IsRendering => _rendering;
    public bool IsAudioAcquired => _acquired;
    public bool HasActiveAudio => _useDemoSignal || _frame.HasLocalAudio;

    public MusicVisualizerView() : this(AudioVisualizerService.Shared) { }

    public MusicVisualizerView(AudioVisualizerService service)
    {
        _service = service;
        IsHitTestVisible = false;
        UseLayoutRounding = false;
        SnapsToDevicePixels = false;
        ClipToBounds = true;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => ReconcileLifecycle();
    }

    public void Configure(VisualizerRenderOptions options, GlassPalette glass, bool isActive, bool useDemoSignal = false)
    {
        _manualTestMode = false;
        var themeChanged = _options.Theme != options.Theme;
        _options = options;
        _glass = glass;
        _active = isActive;
        _useDemoSignal = useDemoSignal;

        RefreshTargetPalette();

        if (themeChanged)
        {
            ClearThemeState();
            InvalidateVisual();
        }

        ReconcileLifecycle();
    }

    /// <summary>Deterministic snapshot entry point used by automated Windows rendering & benchmark tests.</summary>
    internal void RenderSnapshotForTest(VisualizerFrame frame, VisualizerRenderOptions options, VisualizerPalette palette)
    {
        _manualTestMode = true;
        StopRenderLoop();
        ReleaseAudio();
        _options = options;
        _frame.CopyFrom(frame);
        _currentPalette = _targetPalette = palette;
        _paletteInitialized = true;
        _colorTransitioning = false;

        for (int i = 0; i < VisualizerFrame.BandCount; i++)
            _spectrumSmooth[i] = frame.Bands[i];

        if (options.Theme == VisualizerTheme.Ripple && frame.Activity > 0.05f)
        {
            _ripples[0] = new RipplePulse { Active = true, X = 0.5, Y = 0.52, Age = 0.32, Duration = 1.25, Strength = 0.85, Secondary = false };
            _ripples[1] = new RipplePulse { Active = true, X = 0.35, Y = 0.52, Age = 0.68, Duration = 1.35, Strength = 0.65, Secondary = true };
        }
        InvalidateVisual();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _service.AudioWoke += OnServiceAudioWoke;
        _service.CoverColorsChanged += OnCoverColorsChanged;
        RefreshTargetPalette();
        ReconcileLifecycle();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _service.AudioWoke -= OnServiceAudioWoke;
        _service.CoverColorsChanged -= OnCoverColorsChanged;
        StopRenderLoop();
        ReleaseAudio();
    }

    private void OnCoverColorsChanged()
    {
        if (!CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnCoverColorsChanged));
            return;
        }
        RefreshTargetPalette();
        if (ShouldAnimate() && !_frame.IsSettled) StartRenderLoop();
    }

    private void OnServiceAudioWoke()
    {
        if (_manualTestMode || _useDemoSignal || _rendering || _wakeQueued) return;
        if (!ShouldAcquireAudio()) return;
        _wakeQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _wakeQueued = false;
            if (ShouldAcquireAudio() && !_rendering)
                StartRenderLoop();
        }));
    }

    private void RefreshTargetPalette()
    {
        _targetPalette = _service.ResolvePalette(_options, _glass);
        if (!_paletteInitialized)
        {
            _currentPalette = _targetPalette;
            _paletteInitialized = true;
            _colorTransitioning = false;
        }
        else if (_currentPalette != _targetPalette)
        {
            _colorTransitioning = true;
        }
    }

    private bool ShouldAcquireAudio() =>
        !_manualTestMode && IsLoaded && IsVisible && _active && !_useDemoSignal &&
        _options.Enabled && _options.Theme != VisualizerTheme.Off;

    private bool ShouldAnimate() =>
        !_manualTestMode && IsLoaded && IsVisible && _active &&
        (_useDemoSignal || (_options.Enabled && _options.Theme != VisualizerTheme.Off));

    private void ReconcileLifecycle()
    {
        if (_manualTestMode) return;

        if (ShouldAcquireAudio()) AcquireAudio();
        else ReleaseAudio();

        if (!ShouldAnimate())
        {
            StopRenderLoop();
            if (!_frame.IsSettled)
            {
                _frame.ClearToRest();
                ClearThemeState();
                InvalidateVisual();
            }
            return;
        }

        if (_useDemoSignal || _service.HasLocalAudio || !_frame.IsSettled || _colorTransitioning)
            StartRenderLoop();
    }

    private void AcquireAudio()
    {
        if (_acquired) return;
        _acquired = true;
        _service.Acquire(this);
    }

    private void ReleaseAudio()
    {
        if (!_acquired) return;
        _acquired = false;
        _service.Release(this);
    }

    private void StartRenderLoop()
    {
        if (_rendering) return;
        _rendering = true;
        _lastRenderTime = null;
        _frameAccumulator = 1.0; // draw immediately on first tick
        CompositionTarget.Rendering += OnCompositionRendering;
    }

    private void StopRenderLoop()
    {
        if (!_rendering) return;
        CompositionTarget.Rendering -= OnCompositionRendering;
        _rendering = false;
        _lastRenderTime = null;
    }

    private void ClearThemeState()
    {
        Array.Clear(_ripples, 0, _ripples.Length);
        Array.Clear(_spectrumSmooth, 0, _spectrumSmooth.Length);
        _rippleCooldown = 0;
        _prevBeat = 0;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (!ShouldAnimate())
        {
            StopRenderLoop();
            _frame.ClearToRest();
            InvalidateVisual();
            return;
        }

        var now = ((RenderingEventArgs)e).RenderingTime;
        if (_lastRenderTime == now) return;

        double dt = _lastRenderTime is TimeSpan last
            ? DesktopCompat.Clamp((now - last).TotalSeconds, 0.001, 0.06)
            : 1.0 / 60.0;
        _lastRenderTime = now;

        int targetFps = _options.TargetFps > 0 ? _options.TargetFps : 45;
        double minInterval = (1.0 / targetFps) - 0.002;
        _frameAccumulator += dt;
        if (_frameAccumulator < minInterval) return;

        double stepDt = DesktopCompat.Clamp(_frameAccumulator, 0.001, 0.08);
        _frameAccumulator = 0;

        if (_useDemoSignal)
            _demo.Sample(stepDt, _options.Speed, _frame);
        else
            _service.SampleFrame(_options.Smoothing, _options.Speed, _frame);

        UpdateColorTransition(stepDt);
        UpdateThemePhysics(stepDt);
        InvalidateVisual();

        // Sleep with 0% CPU/GPU usage once pause/silence transition has naturally settled.
        if (!_useDemoSignal && _frame.IsSettled && !HasActiveRipples() && !_colorTransitioning)
            StopRenderLoop();
    }

    private void UpdateColorTransition(double dt)
    {
        if (!_colorTransitioning) return;
        double blend = 1.0 - Math.Exp(-4.5 * dt);
        _currentPalette = VisualizerColorResolver.LerpPalette(_currentPalette, _targetPalette, blend);
        if (ColorDistance(_currentPalette.Primary, _targetPalette.Primary) <= 2 &&
            ColorDistance(_currentPalette.Secondary, _targetPalette.Secondary) <= 2)
        {
            _currentPalette = _targetPalette;
            _colorTransitioning = false;
        }
    }

    private void UpdateThemePhysics(double dt)
    {
        // Smooth bar heights for Spectrum theme.
        double barFollow = 1.0 - Math.Exp(-dt * (26.0 - _options.Smoothing * 16.0));
        for (int i = 0; i < VisualizerFrame.BandCount; i++)
        {
            double target = _frame.Bands[i];
            double cur = _spectrumSmooth[i];
            double alpha = target > cur ? Math.Min(1.0, barFollow * 1.8) : barFollow;
            double next = cur + (target - cur) * alpha;
            _spectrumSmooth[i] = next < 0.002 && !_frame.HasLocalAudio ? 0 : next;
        }

        // Advance ripple pulses when Ripple theme is active.
        if (_options.Theme == VisualizerTheme.Ripple)
        {
            _rippleCooldown = Math.Max(0, _rippleCooldown - dt);
            bool beatRising = _frame.Beat > 0.48f && _frame.Beat > _prevBeat + 0.08f;
            bool softSwell = _frame.HasLocalAudio && _frame.Bass > 0.32f && _rippleCooldown <= 0;
            if ((beatRising && _rippleCooldown <= 0.18) || softSwell)
            {
                SpawnRipple(Math.Max(_frame.Beat, _frame.Bass * 0.85f));
                _rippleCooldown = beatRising ? 0.34 / Math.Max(0.6, _options.Speed) : 0.62 / Math.Max(0.6, _options.Speed);
            }
            for (int i = 0; i < _ripples.Length; i++)
            {
                if (!_ripples[i].Active) continue;
                _ripples[i].Age += dt * _options.Speed;
                if (_ripples[i].Age >= _ripples[i].Duration)
                    _ripples[i].Active = false;
            }
        }
        _prevBeat = _frame.Beat;
    }

    private void SpawnRipple(double strength)
    {
        // Alternate gently across balanced focal offsets so capsules feel organic, never mechanical.
        double offset = (_nextRippleIndex % 3) switch
        {
            0 => 0.50,
            1 => 0.38,
            _ => 0.62
        };
        _ripples[_nextRippleIndex] = new RipplePulse
        {
            Active = true,
            X = offset,
            Y = 0.52,
            Age = 0,
            Duration = 1.15 + (1.0 - Math.Min(1.0, strength)) * 0.45,
            Strength = DesktopCompat.Clamp(strength, 0.25, 1.0),
            Secondary = (_nextRippleIndex & 1) == 1
        };
        _nextRippleIndex = (_nextRippleIndex + 1) % _ripples.Length;
    }

    private bool HasActiveRipples()
    {
        if (_options.Theme != VisualizerTheme.Ripple) return false;
        for (int i = 0; i < _ripples.Length; i++)
            if (_ripples[i].Active) return true;
        return false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_options.Theme == VisualizerTheme.Off || (!_options.Enabled && !_useDemoSignal && !_manualTestMode))
            return;

        double width = ActualWidth;
        double height = ActualHeight;
        if (width < 4 || height < 4) return;

        double masterAlpha = DesktopCompat.Clamp(_options.Opacity * _frame.Activity, 0, 1);
        if (masterAlpha <= 0.003 && !HasActiveRipples()) return;

        double amp = DesktopCompat.Clamp(_options.Amplitude, 0.2, 2.0);
        if (!_paletteInitialized) _currentPalette = _service.ResolvePalette(_options, _glass);

        switch (_options.Theme)
        {
            case VisualizerTheme.Ocean:
                DrawOcean(dc, width, height, masterAlpha, amp);
                break;
            case VisualizerTheme.Serenity:
                DrawSerenity(dc, width, height, masterAlpha, amp);
                break;
            case VisualizerTheme.Sunset:
                DrawSunset(dc, width, height, masterAlpha, amp);
                break;
            case VisualizerTheme.Ripple:
                DrawRipple(dc, width, height, Math.Max(masterAlpha, _options.Opacity * 0.45), amp);
                break;
            case VisualizerTheme.Heartbeat:
                DrawHeartbeat(dc, width, height, masterAlpha, amp);
                break;
            case VisualizerTheme.Aurora:
                DrawAurora(dc, width, height, masterAlpha, amp);
                break;
            case VisualizerTheme.Spectrum:
                DrawSpectrum(dc, width, height, masterAlpha, amp);
                break;
            case VisualizerTheme.Breathe:
                DrawBreathe(dc, width, height, masterAlpha, amp);
                break;
        }
    }

    // 1. Ocean: layered frosted liquid swells + delicate specular crest meniscus.
    private void DrawOcean(DrawingContext dc, double w, double h, double alpha, double amp)
    {
        double t = _frame.Phase;
        double bass = _frame.Bass * amp;
        double mid = _frame.Mid * amp;
        double treble = _frame.Treble * amp;

        // Layer 1 (deep back swell)
        DrawLiquidWaveLayer(dc, w, h,
            baseYRatio: 0.70,
            waveAmp: h * (0.10 + 0.16 * Math.Min(1.2, bass)),
            freq: 1.85,
            phase: -t * 0.85,
            bandOffset: 0,
            topColor: ToColor(_currentPalette.Secondary, alpha * 0.34),
            bottomColor: ToColor(_currentPalette.Secondary, alpha * 0.06),
            crestColor: null);

        // Layer 2 (mid current)
        DrawLiquidWaveLayer(dc, w, h,
            baseYRatio: 0.77,
            waveAmp: h * (0.08 + 0.18 * Math.Min(1.3, 0.55 * bass + 0.45 * mid)),
            freq: 2.55,
            phase: t * 1.15 + 1.4,
            bandOffset: 6,
            topColor: ToColor(VisualizerColorResolver.Lerp(_currentPalette.Primary, _currentPalette.Secondary, 0.45), alpha * 0.42),
            bottomColor: ToColor(_currentPalette.Primary, alpha * 0.08),
            crestColor: null);

        // Layer 3 (front Lucent crest with soft specular highlight)
        DrawLiquidWaveLayer(dc, w, h,
            baseYRatio: 0.83,
            waveAmp: h * (0.06 + 0.17 * Math.Min(1.4, 0.4 * mid + 0.6 * treble + 0.35 * _frame.Beat)),
            freq: 3.1,
            phase: -t * 1.55 + 2.8,
            bandOffset: 12,
            topColor: ToColor(_currentPalette.Primary, alpha * 0.50),
            bottomColor: ToColor(_currentPalette.Primary, alpha * 0.12),
            crestColor: ToColor(_currentPalette.Glow, alpha * (0.48 + 0.28 * _frame.Beat)));
    }

    private void DrawLiquidWaveLayer(
        DrawingContext dc, double w, double h,
        double baseYRatio, double waveAmp, double freq, double phase, int bandOffset,
        Color topColor, Color bottomColor, Color? crestColor)
    {
        double baseY = h * baseYRatio;
        for (int i = 0; i < WaveControlPoints; i++)
        {
            double u = (double)i / (WaveControlPoints - 1);
            int bIdx = DesktopCompat.Clamp(bandOffset + (int)(u * 14), 0, VisualizerFrame.BandCount - 1);
            double bandLift = _frame.Bands[bIdx] * waveAmp * 0.55;
            double envelope = 0.38 + 0.62 * Math.Sin(u * Math.PI);
            double swell = Math.Sin(u * Math.PI * freq + phase) * waveAmp * 0.52
                         + Math.Sin(u * Math.PI * (freq * 1.9) - phase * 0.72) * waveAmp * 0.24;
            double y = DesktopCompat.Clamp(baseY - (swell + bandLift) * envelope, h * 0.12, h * 0.96);
            _wavePoints[i] = new Point(u * w, y);
        }

        var fillGeo = BuildSmoothClosedArea(_wavePoints, w, h);
        var fillBrush = new LinearGradientBrush(topColor, bottomColor, 90);
        fillBrush.Freeze();
        dc.DrawGeometry(fillBrush, null, fillGeo);

        if (crestColor is { } rim)
        {
            var crestGeo = BuildSmoothCurve(_wavePoints);
            var pen = new Pen(FrozenBrush(rim), 1.15) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, crestGeo);
        }
    }

    // 2. Serenity: slow drifting pearlescent light pools + silky whisper ribbons.
    private void DrawSerenity(DrawingContext dc, double w, double h, double alpha, double amp)
    {
        double t = _frame.Phase * 0.65;
        double energy = DesktopCompat.Clamp((_frame.Mid * 0.6 + _frame.Volume * 0.4) * amp, 0, 1.4);

        // Two drifting frosted light pools.
        double cx1 = w * (0.30 + 0.18 * Math.Sin(t * 0.75));
        double cy1 = h * (0.48 + 0.14 * Math.Cos(t * 0.55));
        DrawSoftHalo(dc, cx1, cy1, w * (0.30 + 0.08 * energy), h * (0.58 + 0.14 * energy),
            _currentPalette.Primary, alpha * (0.30 + 0.16 * energy));

        double cx2 = w * (0.72 + 0.16 * Math.Cos(t * 0.62 + 1.2));
        double cy2 = h * (0.54 + 0.12 * Math.Sin(t * 0.48 + 0.8));
        DrawSoftHalo(dc, cx2, cy2, w * (0.28 + 0.08 * _frame.Treble * amp), h * (0.52 + 0.14 * energy),
            _currentPalette.Secondary, alpha * (0.26 + 0.14 * energy));

        // Two delicate floating silk ribbons.
        for (int r = 0; r < 2; r++)
        {
            double midY = h * (r == 0 ? 0.52 : 0.60);
            double sway = h * (0.10 + 0.14 * energy) * (r == 0 ? 1.0 : 0.72);
            for (int i = 0; i < WaveControlPoints; i++)
            {
                double u = (double)i / (WaveControlPoints - 1);
                double fade = Math.Sin(u * Math.PI);
                int b = DesktopCompat.Clamp((int)(u * 18) + r * 5, 0, VisualizerFrame.BandCount - 1);
                double y = midY + (Math.Sin(u * Math.PI * (1.6 + r * 0.5) + t * (1.0 - r * 0.3) + r * 2.1) * sway
                                   - _frame.Bands[b] * sway * 0.45) * fade;
                _wavePoints[i] = new Point(u * w, DesktopCompat.Clamp(y, h * 0.14, h * 0.88));
            }

            var curve = BuildSmoothCurve(_wavePoints);
            var col = r == 0 ? _currentPalette.Glow : _currentPalette.Secondary;
            var ribbonBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5),
                EndPoint = new Point(1, 0.5)
            };
            ribbonBrush.GradientStops.Add(new GradientStop(ToColor(col, 0), 0));
            ribbonBrush.GradientStops.Add(new GradientStop(ToColor(col, alpha * (r == 0 ? 0.48 : 0.34)), 0.32));
            ribbonBrush.GradientStops.Add(new GradientStop(ToColor(col, alpha * (r == 0 ? 0.56 : 0.38)), 0.68));
            ribbonBrush.GradientStops.Add(new GradientStop(ToColor(col, 0), 1));
            ribbonBrush.Freeze();

            var pen = new Pen(ribbonBrush, r == 0 ? 1.6 : 1.1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, curve);
        }
    }

    // 3. Sunset: warm dusk horizon wash, soft twilight clouds, and rhythm-blooming bokeh motes.
    private void DrawSunset(DrawingContext dc, double w, double h, double alpha, double amp)
    {
        double t = _frame.Phase * 0.8;
        // Blend user palette delicately toward warm rose-amber dusk without violating chosen color identity.
        var warmAmber = VisualizerColorResolver.HarmonizeForGlass(
            VisualizerColorResolver.Lerp(_currentPalette.Primary, new VisualizerRgb(244, 168, 128), 0.45),
            _currentPalette.IsLightSurface, 0.66);
        var twilightRose = VisualizerColorResolver.HarmonizeForGlass(
            VisualizerColorResolver.Lerp(_currentPalette.Secondary, new VisualizerRgb(218, 126, 168), 0.42),
            _currentPalette.IsLightSurface, 0.62);

        double swell = DesktopCompat.Clamp((_frame.Volume * 0.7 + _frame.Bass * 0.5) * amp, 0, 1.4);

        // Warm horizon atmospheric wash.
        var wash = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        wash.GradientStops.Add(new GradientStop(ToColor(twilightRose, alpha * 0.04), 0.0));
        wash.GradientStops.Add(new GradientStop(ToColor(twilightRose, alpha * (0.18 + 0.12 * swell)), 0.52));
        wash.GradientStops.Add(new GradientStop(ToColor(warmAmber, alpha * (0.34 + 0.18 * swell)), 1.0));
        wash.Freeze();
        dc.DrawRectangle(wash, null, new Rect(0, 0, w, h));

        // Soft glowing sun-disk bloom resting near the horizon.
        double sunR = Math.Min(w * 0.36, h * (0.72 + 0.25 * swell));
        DrawSoftHalo(dc, w * (0.5 + 0.08 * Math.Sin(t * 0.45)), h * 0.92, sunR * 1.45, sunR,
            warmAmber, alpha * (0.42 + 0.22 * _frame.Beat));

        // Layered twilight cloud wave.
        DrawLiquidWaveLayer(dc, w, h,
            baseYRatio: 0.78,
            waveAmp: h * (0.08 + 0.14 * swell),
            freq: 1.65,
            phase: t * 0.65,
            bandOffset: 4,
            topColor: ToColor(twilightRose, alpha * 0.36),
            bottomColor: ToColor(warmAmber, alpha * 0.14),
            crestColor: ToColor(_currentPalette.Glow, alpha * (0.36 + 0.2 * _frame.Beat)));

        // Gentle translucent bokeh motes drifting on treble & beat.
        int motes = w < 150 ? 3 : 5;
        for (int i = 0; i < motes; i++)
        {
            double seed = i * 1.73 + 0.4;
            double mx = w * (0.14 + 0.72 * ((0.5 + 0.5 * Math.Sin(seed + t * (0.28 + i * 0.06)))));
            double rise = (t * (0.14 + i * 0.03) + i * 0.21) % 1.0;
            double my = h * (0.92 - rise * 0.72);
            double bandEnergy = _frame.Bands[DesktopCompat.Clamp(14 + i * 3, 0, VisualizerFrame.BandCount - 1)] * amp;
            double radius = Math.Max(3.0, Math.Min(w, h) * (0.07 + 0.06 * bandEnergy + 0.04 * _frame.Beat));
            double moteAlpha = alpha * Math.Sin(rise * Math.PI) * (0.26 + 0.32 * bandEnergy);
            DrawSoftHalo(dc, mx, my, radius, radius, i % 2 == 0 ? _currentPalette.Glow : warmAmber, moteAlpha);
        }
    }

    // 4. Ripple: concentric liquid glass refraction rings expanding from beats.
    private void DrawRipple(DrawingContext dc, double w, double h, double alpha, double amp)
    {
        double ambient = DesktopCompat.Clamp((_frame.Volume * 0.7 + _frame.Bass * 0.5) * amp, 0, 1.3);
        if (_frame.Activity > 0.01f)
        {
            DrawSoftHalo(dc, w * 0.5, h * 0.52,
                w * (0.26 + 0.16 * ambient), h * (0.48 + 0.22 * ambient),
                _currentPalette.Primary, alpha * _frame.Activity * (0.24 + 0.18 * _frame.Beat));
        }

        double maxRx = w * 0.56;
        double maxRy = Math.Max(h * 0.62, Math.Min(w, h) * 0.52);

        for (int i = 0; i < _ripples.Length; i++)
        {
            var r = _ripples[i];
            if (!r.Active) continue;

            double p = DesktopCompat.Clamp(r.Age / r.Duration, 0, 1);
            // Fast initial expansion, calm water damping at the edge.
            double eased = 1.0 - Math.Pow(1.0 - p, 2.3);
            double fade = Math.Pow(1.0 - p, 1.65) * Math.Min(1.0, p * 7.0);
            double rx = Math.Max(4.0, maxRx * (0.08 + eased * (0.72 + 0.24 * amp * r.Strength)));
            double ry = Math.Max(4.0, maxRy * (0.14 + eased * (0.76 + 0.22 * amp * r.Strength)));
            var center = new Point(w * r.X, h * r.Y);

            var tint = r.Secondary ? _currentPalette.Secondary : _currentPalette.Primary;
            double ringAlpha = alpha * fade * (0.38 + 0.42 * r.Strength);
            if (ringAlpha <= 0.005) continue;

            // Soft wide refraction halo ring.
            var softPen = new Pen(FrozenBrush(ToColor(tint, ringAlpha * 0.55)), Math.Max(2.2, 5.2 * (1.0 - p * 0.55)));
            softPen.Freeze();
            dc.DrawEllipse(null, softPen, center, rx, ry);

            // Crisp Fresnel specular edge.
            var rimPen = new Pen(FrozenBrush(ToColor(_currentPalette.Glow, ringAlpha * 0.85)), 1.05);
            rimPen.Freeze();
            dc.DrawEllipse(null, rimPen, center, rx, ry);
        }
    }

    // 5. Heartbeat: centered liquid beat bloom + organic translucent cardiac pulse filament.
    private void DrawHeartbeat(DrawingContext dc, double w, double h, double alpha, double amp)
    {
        double beat = DesktopCompat.Clamp(_frame.Beat * amp, 0, 1.4);
        double bass = DesktopCompat.Clamp(_frame.Bass * amp, 0, 1.3);
        double t = _frame.Phase;

        // Soft core glow blooming on every beat.
        double coreScale = 0.22 + 0.22 * beat + 0.10 * bass;
        DrawSoftHalo(dc, w * 0.5, h * 0.52, w * coreScale * 1.35, h * (0.42 + 0.34 * beat),
            _currentPalette.Primary, alpha * (0.28 + 0.34 * beat));
        DrawSoftHalo(dc, w * 0.5, h * 0.52, w * coreScale * 0.72, h * (0.26 + 0.22 * beat),
            _currentPalette.Glow, alpha * (0.16 + 0.24 * beat));

        // Organic cardiac pulse curve (Gaussian-windowed dual peak + smooth audio waveform).
        double centerY = h * 0.54;
        double maxLift = h * DesktopCompat.Clamp(0.26 * amp * (0.35 + 0.65 * Math.Max(beat, bass)), 0.04, 0.42);
        double pulsePos = 0.5 + 0.08 * Math.Sin(t * 1.4);

        for (int i = 0; i < WaveControlPoints; i++)
        {
            double u = (double)i / (WaveControlPoints - 1);
            double edgeFade = Math.Sin(u * Math.PI);
            double dx = (u - pulsePos) * 8.5;
            // Smooth organic double-beat silhouette (systolic peak + subtle diastolic echo).
            double systolic = Math.Exp(-dx * dx * 1.6) * (0.45 + 0.85 * beat);
            double dip = -0.34 * Math.Exp(-Math.Pow(dx - 0.85, 2) * 3.0) * (0.4 + 0.6 * beat);
            double diastolic = 0.36 * Math.Exp(-Math.Pow(dx - 1.75, 2) * 1.9) * (0.35 + 0.65 * bass);
            int wIdx = DesktopCompat.Clamp((int)(u * (VisualizerFrame.WaveformCount - 1)), 0, VisualizerFrame.WaveformCount - 1);
            double waveRipple = _frame.Waveform[wIdx] * 0.24 * (0.4 + 0.6 * _frame.Mid);

            double y = centerY - (systolic + dip + diastolic + waveRipple) * maxLift * edgeFade;
            _wavePoints[i] = new Point(u * w, DesktopCompat.Clamp(y, h * 0.12, h * 0.88));
        }

        // Translucent veil beneath pulse line.
        var areaGeo = BuildSmoothClosedArea(_wavePoints, w, h);
        var areaBrush = new LinearGradientBrush(
            ToColor(_currentPalette.Primary, alpha * (0.26 + 0.22 * beat)),
            ToColor(_currentPalette.Secondary, 0), 90);
        areaBrush.Freeze();
        dc.DrawGeometry(areaBrush, null, areaGeo);

        // Luminous cardiac filament with soft outer aura.
        var curve = BuildSmoothCurve(_wavePoints);
        var glowPen = new Pen(FrozenBrush(ToColor(_currentPalette.Primary, alpha * (0.34 + 0.26 * beat))), 3.4)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        glowPen.Freeze();
        dc.DrawGeometry(null, glowPen, curve);

        var filamentBrush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        filamentBrush.GradientStops.Add(new GradientStop(ToColor(_currentPalette.Glow, 0), 0));
        filamentBrush.GradientStops.Add(new GradientStop(ToColor(_currentPalette.Glow, alpha * (0.62 + 0.28 * beat)), 0.30));
        filamentBrush.GradientStops.Add(new GradientStop(ToColor(_currentPalette.Glow, alpha * (0.78 + 0.20 * beat)), 0.50));
        filamentBrush.GradientStops.Add(new GradientStop(ToColor(_currentPalette.Glow, alpha * (0.62 + 0.28 * beat)), 0.70));
        filamentBrush.GradientStops.Add(new GradientStop(ToColor(_currentPalette.Glow, 0), 1));
        filamentBrush.Freeze();

        var corePen = new Pen(filamentBrush, 1.35) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        corePen.Freeze();
        dc.DrawGeometry(null, corePen, curve);
    }

    // 6. Aurora: drifting frosted translucent vertical curtains harmonized with the chosen palette.
    private void DrawAurora(DrawingContext dc, double w, double h, double alpha, double amp)
    {
        double t = _frame.Phase * 0.75;
        var accentShift = VisualizerColorResolver.HarmonizeForGlass(
            VisualizerColorResolver.ShiftHue(_currentPalette.Secondary, 28, 0.03),
            _currentPalette.IsLightSurface, 0.58);

        int curtains = w < 140 ? 4 : 6;
        for (int c = 0; c < curtains; c++)
        {
            double frac = (c + 0.5) / curtains;
            int bIdx = DesktopCompat.Clamp((int)(frac * 24), 0, VisualizerFrame.BandCount - 1);
            double band = DesktopCompat.Clamp(_frame.Bands[bIdx] * amp, 0, 1.4);

            double sway = Math.Sin(t * (0.65 + c * 0.11) + c * 1.4) * w * 0.07;
            double cx = w * frac + sway;
            double curtainW = w * (0.24 + 0.10 * band);
            double topY = h * DesktopCompat.Clamp(0.46 - 0.34 * band - 0.08 * _frame.Beat, 0.04, 0.55);
            double slant = Math.Cos(t * 0.52 + c * 0.9) * curtainW * 0.18;

            var color = (c % 3) switch
            {
                0 => _currentPalette.Primary,
                1 => _currentPalette.Secondary,
                _ => accentShift
            };

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(cx - curtainW * 0.5, h), true, true);
                ctx.QuadraticBezierTo(
                    new Point(cx - curtainW * 0.36 + slant * 0.5, (h + topY) * 0.5),
                    new Point(cx - curtainW * 0.22 + slant, topY), true, true);
                ctx.QuadraticBezierTo(
                    new Point(cx + slant, topY - h * (0.04 + 0.05 * band)),
                    new Point(cx + curtainW * 0.22 + slant, topY), true, true);
                ctx.QuadraticBezierTo(
                    new Point(cx + curtainW * 0.36 + slant * 0.5, (h + topY) * 0.5),
                    new Point(cx + curtainW * 0.5, h), true, true);
            }
            geo.Freeze();

            double cAlpha = alpha * (0.18 + 0.30 * band);
            var brush = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
            brush.GradientStops.Add(new GradientStop(ToColor(_currentPalette.Glow, 0), 0.0));
            brush.GradientStops.Add(new GradientStop(ToColor(_currentPalette.Glow, cAlpha * 0.72), 0.16));
            brush.GradientStops.Add(new GradientStop(ToColor(color, cAlpha), 0.50));
            brush.GradientStops.Add(new GradientStop(ToColor(color, cAlpha * 0.18), 0.88));
            brush.GradientStops.Add(new GradientStop(ToColor(color, 0), 1.0));
            brush.Freeze();

            dc.DrawGeometry(brush, null, geo);
        }
    }

    // 7. Spectrum: architectural frosted glass micro-pills with delicate top specular glints.
    private void DrawSpectrum(DrawingContext dc, double w, double h, double alpha, double amp)
    {
        int barCount = w < 120 ? 12 : w < 250 ? 20 : 28;
        double padX = Math.Min(20, w * 0.06);
        double usableW = Math.Max(10, w - padX * 2);
        double slot = usableW / barCount;
        double barW = DesktopCompat.Clamp(slot * 0.52, 2.2, 6.5);
        double radius = barW * 0.5;
        bool tallPanel = h >= 110;
        double baseline = tallPanel ? h * 0.78 : h * 0.86;
        double maxBarH = tallPanel ? h * 0.52 : h * 0.64;

        for (int i = 0; i < barCount; i++)
        {
            double u = (double)i / Math.Max(1, barCount - 1);
            // Symmetric tasteful mapping across perceptual frequency range.
            int bandIdx = DesktopCompat.Clamp((int)(u * (VisualizerFrame.BandCount - 4)), 0, VisualizerFrame.BandCount - 1);
            double value = DesktopCompat.Clamp(_spectrumSmooth[bandIdx] * amp, 0, 1.35);
            double barH = Math.Max(2.5, Math.Min(maxBarH, value * maxBarH * 0.88 + 2.5 * _frame.Activity));
            double x = padX + i * slot + (slot - barW) * 0.5;
            double y = baseline - barH;

            var barTint = VisualizerColorResolver.Lerp(_currentPalette.Primary, _currentPalette.Secondary, u);
            double barAlpha = alpha * (0.28 + 0.54 * Math.Min(1.0, value));
            var barBrush = new LinearGradientBrush(
                ToColor(_currentPalette.Glow, barAlpha * 0.92),
                ToColor(barTint, barAlpha * 0.42), 90);
            barBrush.Freeze();

            dc.DrawRoundedRectangle(barBrush, null, new Rect(x, y, barW, barH), radius, radius);

            // Delicate top specular meniscus glint.
            if (barH > 5)
            {
                var capBrush = FrozenBrush(ToColor(_currentPalette.Glow, Math.Min(1.0, barAlpha * 1.15)));
                dc.DrawRoundedRectangle(capBrush, null, new Rect(x, y, barW, Math.Min(2.4, barW)), radius, radius);
            }

            // Subtle mirrored glass reflection on taller surfaces (Expanded Music Panel / Settings Preview).
            if (tallPanel && barH > 4)
            {
                double reflH = Math.Min(h - baseline - 3, barH * 0.28);
                if (reflH > 1.5)
                {
                    var reflBrush = new LinearGradientBrush(
                        ToColor(barTint, barAlpha * 0.24),
                        ToColor(barTint, 0), 90);
                    reflBrush.Freeze();
                    dc.DrawRoundedRectangle(reflBrush, null, new Rect(x, baseline + 2, barW, reflH), radius, radius);
                }
            }
        }
    }

    // 8. Breathe: minimalist frosted radial aura expanding gently with volume and beat warmth.
    private void DrawBreathe(DrawingContext dc, double w, double h, double alpha, double amp)
    {
        double t = _frame.Phase * 0.55;
        double energy = DesktopCompat.Clamp((_frame.Volume * 0.65 + _frame.Bass * 0.35 + _frame.Beat * 0.25) * amp, 0, 1.4);

        double driftX = Math.Sin(t * 0.6) * w * 0.06;
        double driftY = Math.Cos(t * 0.45) * h * 0.05;

        // Outer ambient halo.
        DrawSoftHalo(dc, w * 0.5 + driftX, h * 0.52 + driftY,
            w * (0.36 + 0.22 * energy), h * (0.56 + 0.32 * energy),
            _currentPalette.Primary, alpha * (0.28 + 0.26 * energy));

        // Inner warm frosted core.
        DrawSoftHalo(dc, w * 0.5 - driftX * 0.7, h * 0.48 - driftY * 0.6,
            w * (0.22 + 0.16 * energy + 0.06 * _frame.Beat), h * (0.36 + 0.24 * energy),
            _currentPalette.Secondary, alpha * (0.22 + 0.22 * energy));

        // Subtle upper liquid glass rim shimmer on swells.
        var sheen = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        sheen.GradientStops.Add(new GradientStop(ToColor(_currentPalette.Glow, alpha * (0.14 + 0.18 * energy)), 0));
        sheen.GradientStops.Add(new GradientStop(ToColor(_currentPalette.Glow, 0), 0.45));
        sheen.Freeze();
        dc.DrawRectangle(sheen, null, new Rect(0, 0, w, h * 0.5));
    }

    private static void DrawSoftHalo(DrawingContext dc, double cx, double cy, double rx, double ry, VisualizerRgb rgb, double alpha)
    {
        if (alpha <= 0.004 || rx <= 1 || ry <= 1) return;
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop(ToColor(rgb, alpha), 0.0));
        brush.GradientStops.Add(new GradientStop(ToColor(rgb, alpha * 0.46), 0.48));
        brush.GradientStops.Add(new GradientStop(ToColor(rgb, 0), 1.0));
        brush.Freeze();
        dc.DrawEllipse(brush, null, new Point(cx, cy), rx, ry);
    }

    private static StreamGeometry BuildSmoothCurve(Point[] pts)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(pts[0], false, false);
            for (int i = 0; i < pts.Length - 1; i++)
            {
                var p0 = pts[i];
                var p1 = pts[i + 1];
                var mid = new Point((p0.X + p1.X) * 0.5, (p0.Y + p1.Y) * 0.5);
                ctx.QuadraticBezierTo(p0, mid, true, true);
            }
            ctx.LineTo(pts[pts.Length - 1], true, true);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildSmoothClosedArea(Point[] pts, double width, double height)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0, height), true, true);
            ctx.LineTo(pts[0], false, false);
            for (int i = 0; i < pts.Length - 1; i++)
            {
                var p0 = pts[i];
                var p1 = pts[i + 1];
                var mid = new Point((p0.X + p1.X) * 0.5, (p0.Y + p1.Y) * 0.5);
                ctx.QuadraticBezierTo(p0, mid, false, false);
            }
            ctx.LineTo(pts[pts.Length - 1], false, false);
            ctx.LineTo(new Point(width, height), false, false);
        }
        geo.Freeze();
        return geo;
    }

    private static Color ToColor(VisualizerRgb rgb, double alpha) =>
        Color.FromArgb((byte)DesktopCompat.Clamp((int)Math.Round(alpha * 255.0), 0, 255), rgb.R, rgb.G, rgb.B);

    private static SolidColorBrush FrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private static int ColorDistance(VisualizerRgb a, VisualizerRgb b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
}
