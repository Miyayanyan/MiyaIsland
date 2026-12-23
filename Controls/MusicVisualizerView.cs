using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using MiyaIsland.Models;
using MiyaIsland.Services;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Brush = System.Windows.Media.Brush;

namespace MiyaIsland.Controls;

/// <summary>
/// Lucent liquid-glass music visualizer surface.
/// Renders 8 physical liquid themes across three hardware-accelerated native WPF Visual layers:
///   1) Soft volume layer (DrawingVisual + GPU BlurEffect) for translucent glass-interior colour flow;
///   2) Edge bevel refraction layer (expanded soft drawing clipped to an EvenOdd annular rim);
///   3) Crisp detail layer (meniscus highlights, bubbles, 2D wave-equation refraction bitmap,
///      scanning liquid-glass ECG filament, aurora rays, elastic liquid spectrum silhouette + flinging droplets, inner glow).
/// Reuses pooled brushes/pens/buffers and unhooks CompositionTarget.Rendering once settled or hidden.
/// </summary>
public sealed class MusicVisualizerView : FrameworkElement
{
    private static readonly VisualizerRgb WhiteRgb = new(255, 255, 255);
    private static readonly VisualizerRgb LightMuteRgb = new(40, 30, 80);
    private static readonly VisualizerRgb SunsetWarmA = new(255, 140, 100);
    private static readonly VisualizerRgb SunsetWarmB = new(255, 198, 120);
    private static readonly VisualizerRgb SunsetWarmC = new(205, 90, 160);

    private readonly AudioVisualizerService _service;
    private readonly VisualizerFrame _frame = new();
    private readonly VisualizerDemoSignal _demo = new();
    private readonly VisualizerLiquidEngine _engine = new();
    private readonly DrawPool _pool = new();
    private readonly VisualizerLiquidEngine.Vec2[] _ecgRunBuf = new VisualizerLiquidEngine.Vec2[64];

    private readonly VisualCollection _visuals;
    private readonly ContainerVisual _rootVisual = new();
    private readonly DrawingVisual _softVisual = new();
    private readonly DrawingVisual _bevelVisual = new();
    private readonly DrawingVisual _crispVisual = new();
    private readonly BlurEffect _softBlur = new() { Radius = 7.0, RenderingBias = RenderingBias.Performance };
    private readonly BlurEffect _bevelBlur = new() { Radius = 3.5, RenderingBias = RenderingBias.Performance };
    private readonly ScaleTransform _bevelTransform = new(1, 1);

    private double _cachedWidth;
    private double _cachedHeight;
    private double _cachedRadius;
    private VisualizerSurface _cachedSurface = (VisualizerSurface)(-1);
    private WriteableBitmap? _rippleBitmap;
    private byte[]? _ripplePixels;
    private int _rippleBmpW;
    private int _rippleBmpH;

    private VisualizerRenderOptions _options = new(false, VisualizerTheme.Off, VisualizerColorMode.AlbumCover, "#FF8B7CFF", 1, 1, 0.65, 0.72, 45);
    private GlassPalette _glass = ThemeService.Current;
    private VisualizerPalette _currentPalette;
    private VisualizerPalette _targetPalette;
    private bool _paletteInitialized;
    private bool _colorTransitioning;

    private bool _active;
    private bool _interactionPaused;
    private bool _useDemoSignal;
    private bool _acquired;
    private volatile bool _rendering;
    private volatile bool _canWakeFromAudio;
    private int _wakePending;
    private bool _manualTestMode;
    private bool _snapshotPending;
    private bool _hasDrawnContent;
    private TimeSpan? _lastRenderTime;
    private double _frameAccumulator;

    public VisualizerSurface Surface { get; set; } = VisualizerSurface.MainIsland;

    public bool IsRendering => _rendering;
    public bool IsAudioAcquired => _acquired;
    public bool HasActiveAudio => _useDemoSignal || _frame.HasLocalAudio;

    public MusicVisualizerView() : this(AudioVisualizerService.Shared) { }

    public MusicVisualizerView(AudioVisualizerService service)
    {
        _service = service;

        _softVisual.Effect = _softBlur;
        _bevelVisual.Effect = _bevelBlur;
        _bevelVisual.Opacity = 0.55;
        RenderOptions.SetBitmapScalingMode(_crispVisual, BitmapScalingMode.HighQuality);

        _rootVisual.Children.Add(_softVisual);
        _rootVisual.Children.Add(_bevelVisual);
        _rootVisual.Children.Add(_crispVisual);
        _visuals = new VisualCollection(this) { _rootVisual };

        IsHitTestVisible = false;
        UseLayoutRounding = false;
        SnapsToDevicePixels = false;
        ClipToBounds = true;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => ReconcileLifecycle();
    }

    protected override int VisualChildrenCount => _visuals?.Count ?? 0;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (ActualWidth >= 4 && ActualHeight >= 4)
        {
            EnsureGeometryCache(ActualWidth, ActualHeight);
            if (_manualTestMode && _snapshotPending)
            {
                _snapshotPending = false;
                RenderSnapshotNow();
            }
            else if (_hasDrawnContent && _options.Theme != VisualizerTheme.Off)
            {
                RenderCurrentState();
            }
        }
    }

    public void Configure(VisualizerRenderOptions options, GlassPalette glass, bool isActive, bool useDemoSignal = false)
    {
        _manualTestMode = false;
        _snapshotPending = false;
        bool themeChanged = _options.Theme != options.Theme;
        bool surfaceChanged = _cachedSurface != Surface;
        _options = options;
        _glass = glass;
        _active = isActive;
        _useDemoSignal = useDemoSignal;

        RefreshTargetPalette();

        if (themeChanged || surfaceChanged)
        {
            if (ActualWidth >= 4 && ActualHeight >= 4)
            {
                EnsureGeometryCache(ActualWidth, ActualHeight);
                _engine.Reset(_options.Theme, ActualWidth, ActualHeight, Surface);
            }
            else
            {
                _engine.ClearToRest();
            }
            ClearVisuals();
        }

        ReconcileLifecycle();
    }

    /// <summary>Deterministic snapshot entry point used by automated Windows rendering & benchmark tests.</summary>
    internal void RenderSnapshotForTest(VisualizerFrame frame, VisualizerRenderOptions options, VisualizerPalette palette)
    {
        _manualTestMode = true;
        _canWakeFromAudio = false;
        StopRenderLoop();
        ReleaseAudio();
        _options = options;
        _frame.CopyFrom(frame);
        _currentPalette = _targetPalette = palette;
        _paletteInitialized = true;
        _colorTransitioning = false;

        if (ActualWidth >= 4 && ActualHeight >= 4)
        {
            _snapshotPending = false;
            RenderSnapshotNow();
        }
        else
        {
            _snapshotPending = true;
            ClearVisuals();
        }
    }

    private void RenderSnapshotNow()
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 4 || h < 4 || _options.Theme == VisualizerTheme.Off || !_options.Enabled || _options.Opacity <= 0.005)
        {
            ClearVisuals();
            return;
        }

        EnsureGeometryCache(w, h);
        if (_frame.IsSettled && _frame.Activity <= 0.001f)
        {
            _engine.ClearToRest();
            ClearVisuals();
            return;
        }

        _engine.SeedForSnapshot(_options.Theme, _frame, w, h, Surface, _options.Amplitude, _options.Speed);
        RenderCurrentState();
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
        _canWakeFromAudio = false;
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
        if (ShouldAnimate() && !_engine.IsSettled(_options.Theme, _frame, ActualHeight))
            StartRenderLoop();
    }

    private void OnServiceAudioWoke()
    {
        // AudioWoke is raised from NAudio's background WASAPI capture thread.
        // Never touch WPF DependencyProperties (IsLoaded/IsVisible) before marshaling to Dispatcher!
        if (!_canWakeFromAudio || _rendering) return;
        if (Interlocked.CompareExchange(ref _wakePending, 1, 0) != 0) return;

        var dispatcher = Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            Interlocked.Exchange(ref _wakePending, 0);
            return;
        }

        dispatcher.BeginInvoke(new Action(() =>
        {
            Interlocked.Exchange(ref _wakePending, 0);
            if (!_interactionPaused && ShouldAcquireAudio() && !_rendering)
                StartRenderLoop();
        }));
    }

    public void SetInteractionPaused(bool paused)
    {
        if (_interactionPaused == paused) return;
        _interactionPaused = paused;
        if (paused)
        {
            StopRenderLoop();
            return;
        }
        ReconcileLifecycle();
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
        !_manualTestMode && !_interactionPaused && IsLoaded && IsVisible && _active &&
        (_useDemoSignal || (_options.Enabled && _options.Theme != VisualizerTheme.Off));

    private void ReconcileLifecycle()
    {
        if (_manualTestMode)
        {
            _canWakeFromAudio = false;
            return;
        }

        bool canAcquire = ShouldAcquireAudio();
        _canWakeFromAudio = canAcquire && !_interactionPaused;

        if (canAcquire) AcquireAudio();
        else ReleaseAudio();

        if (_interactionPaused)
        {
            StopRenderLoop();
            return;
        }

        if (!ShouldAnimate())
        {
            StopRenderLoop();
            if (!_frame.IsSettled || _hasDrawnContent)
            {
                _frame.ClearToRest();
                _engine.ClearToRest();
                ClearVisuals();
            }
            return;
        }

        if (_useDemoSignal || _service.HasLocalAudio || !_engine.IsSettled(_options.Theme, _frame, ActualHeight) || _colorTransitioning)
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
        _frameAccumulator = 1.0;
        CompositionTarget.Rendering += OnCompositionRendering;
    }

    private void StopRenderLoop()
    {
        if (!_rendering) return;
        CompositionTarget.Rendering -= OnCompositionRendering;
        _rendering = false;
        _lastRenderTime = null;
    }

    private void ClearVisuals()
    {
        _rootVisual.Opacity = 0;
        using (_softVisual.RenderOpen()) { }
        using (_bevelVisual.RenderOpen()) { }
        using (_crispVisual.RenderOpen()) { }
        _hasDrawnContent = false;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (!ShouldAnimate())
        {
            StopRenderLoop();
            _frame.ClearToRest();
            _engine.ClearToRest();
            ClearVisuals();
            return;
        }

        var now = ((RenderingEventArgs)e).RenderingTime;
        if (_lastRenderTime == now) return;

        double dt = _lastRenderTime is TimeSpan last
            ? DesktopCompat.Clamp((now - last).TotalSeconds, 0.001, 0.05)
            : 1.0 / 60.0;
        _lastRenderTime = now;

        double targetFps = DesktopCompat.Clamp(_options.TargetFps > 0 ? _options.TargetFps : 45, 15, 60);
        _frameAccumulator += dt;
        double interval = 1.0 / targetFps;
        if (_frameAccumulator < interval * 0.85) return;

        double stepDt = Math.Min(_frameAccumulator, 0.05);
        _frameAccumulator = 0;

        if (_useDemoSignal)
            _demo.Sample(stepDt, _options.Speed, _frame);
        else
            _service.SampleFrame(_options.Smoothing, _options.Speed, _frame);

        if (_colorTransitioning)
        {
            double blend = 1.0 - Math.Exp(-stepDt * 7.5);
            _currentPalette = VisualizerColorResolver.LerpPalette(_currentPalette, _targetPalette, blend);
            if (RgbClose(_currentPalette.Primary, _targetPalette.Primary) &&
                RgbClose(_currentPalette.Secondary, _targetPalette.Secondary) &&
                RgbClose(_currentPalette.Glow, _targetPalette.Glow))
            {
                _currentPalette = _targetPalette;
                _colorTransitioning = false;
            }
        }

        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 4 || h < 4) return;

        EnsureGeometryCache(w, h);
        bool keepAlive = _engine.Step(_options.Theme, _frame, stepDt, w, h, Surface, _options.Amplitude, _options.Speed);

        if (!keepAlive && !_colorTransitioning)
        {
            ClearVisuals();
            StopRenderLoop();
            return;
        }

        RenderCurrentState();
    }

    private void EnsureGeometryCache(double w, double h)
    {
        double radius = Surface switch
        {
            VisualizerSurface.MusicPanel or VisualizerSurface.SettingsPreview => Math.Min(17.0, h * 0.5),
            _ => h * 0.5
        };

        if (Math.Abs(_cachedWidth - w) < 0.5 &&
            Math.Abs(_cachedHeight - h) < 0.5 &&
            Math.Abs(_cachedRadius - radius) < 0.5 &&
            _cachedSurface == Surface)
        {
            return;
        }

        _cachedWidth = w;
        _cachedHeight = h;
        _cachedRadius = radius;
        _cachedSurface = Surface;

        var outerClip = new RectangleGeometry(new Rect(0, 0, w, h), radius, radius);
        outerClip.Freeze();
        _rootVisual.Clip = outerClip;

        // GPU blur radius calibrated to match HTML low-res offscreen blur softness.
        double softRadius = DesktopCompat.Clamp(h * 0.085, 3.2, 12.5);
        _softBlur.Radius = softRadius;
        _bevelBlur.Radius = DesktopCompat.Clamp(softRadius * 0.42, 2.0, 5.0);

        double bv = Math.Min(12.0, h * 0.20);
        double m = bv * 1.4;
        _bevelTransform.CenterX = w * 0.5;
        _bevelTransform.CenterY = h * 0.5;
        _bevelTransform.ScaleX = (w + 2.0 * m) / Math.Max(1.0, w);
        _bevelTransform.ScaleY = (h + m) / Math.Max(1.0, h);

        var bevelClip = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var ctx = bevelClip.Open())
        {
            AddRoundedRect(ctx, 0, 0, w, h, radius);
            double iw = Math.Max(0, w - 2.0 * bv);
            double ih = Math.Max(0, h - 2.0 * bv);
            if (iw > 1 && ih > 1)
                AddRoundedRect(ctx, bv, bv, iw, ih, Math.Max(0, radius - bv));
        }
        bevelClip.Freeze();
        _bevelVisual.Clip = bevelClip;
    }

    private void RenderCurrentState()
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 4 || h < 4 || _options.Theme == VisualizerTheme.Off || !_options.Enabled)
        {
            ClearVisuals();
            return;
        }

        double effectiveOpacity = DesktopCompat.Clamp(_options.Opacity, 0.0, 1.0) * _engine.FadeEnvelope;
        if (effectiveOpacity <= 0.004)
        {
            ClearVisuals();
            return;
        }

        bool isLyrics = Surface == VisualizerSurface.FloatingLyrics;
        double softLayerScale = isLyrics ? 0.88 : 1.0;
        double whiteScale = isLyrics ? 0.52 : 1.0;
        double amp = DesktopCompat.Clamp(_options.Amplitude, 0.2, 2.0);

        _rootVisual.Opacity = effectiveOpacity;
        _bevelVisual.Opacity = isLyrics ? 0.44 : 0.55;

        // Open and detach previous frame's drawings first so pooled brushes can be safely mutated in-place.
        using (_bevelVisual.RenderOpen()) { }
        using (var softDc = _softVisual.RenderOpen())
        using (var crispDc = _crispVisual.RenderOpen())
        {
            _pool.Reset();

            var ctx = new RenderCtx(w, h, _cachedRadius, amp, softLayerScale, whiteScale, isLyrics, _currentPalette, _frame, _engine);

            switch (_options.Theme)
            {
                case VisualizerTheme.Ocean:
                    RenderOceanSoft(softDc, ctx);
                    RenderOceanCrisp(crispDc, ctx);
                    break;
                case VisualizerTheme.Serenity:
                    RenderSerenitySoft(softDc, ctx);
                    RenderSerenityCrisp(crispDc, ctx);
                    break;
                case VisualizerTheme.Sunset:
                    RenderSunsetSoft(softDc, ctx);
                    RenderSunsetCrisp(crispDc, ctx);
                    break;
                case VisualizerTheme.Ripple:
                    RenderRippleSoft(softDc, ctx);
                    RenderRippleCrisp(crispDc, ctx);
                    break;
                case VisualizerTheme.Heartbeat:
                    RenderHeartbeatSoft(softDc, ctx);
                    RenderHeartbeatCrisp(crispDc, ctx);
                    break;
                case VisualizerTheme.Aurora:
                    RenderAuroraSoft(softDc, ctx);
                    RenderAuroraCrisp(crispDc, ctx);
                    break;
                case VisualizerTheme.Spectrum:
                    RenderSpectrumSoft(softDc, ctx);
                    RenderSpectrumCrisp(crispDc, ctx);
                    break;
                case VisualizerTheme.Breathe:
                    RenderBreatheSoft(softDc, ctx);
                    RenderBreatheCrisp(crispDc, ctx);
                    break;
            }
        }

        // Edge bevel refraction: draw the soft volume slightly magnified inside the EvenOdd annular bevel clip.
        var softDrawing = _softVisual.Drawing;
        if (softDrawing is not null)
        {
            using var bevelDc = _bevelVisual.RenderOpen();
            bevelDc.PushTransform(_bevelTransform);
            bevelDc.DrawDrawing(softDrawing);
            bevelDc.Pop();
        }

        _hasDrawnContent = true;
    }

    // =========================================================================
    // 1. 潮汐 Ocean
    // =========================================================================

    private void RenderOceanSoft(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        int n = e.OceanCount;
        if (n < 2) return;
        double w = ctx.W, h = ctx.H, s = ctx.SoftScale;
        var p = ctx.Palette;

        // Back liquid wave
        var backGeo = BuildFilledCurveToBottom(e.OceanBack, n, w, h + 4);
        var backBrush = _pool.Linear2(
            new Point(0, h * 0.3), new Point(0, h),
            Rgba(p.Glow, 0.50 * s),
            Rgba(p.Primary, 0.22 * s));
        dc.DrawGeometry(backBrush, null, backGeo);

        // Front liquid wave
        var frontGeo = BuildFilledCurveToBottom(e.OceanFront, n, w, h + 4);
        double top = h * (1.0 - e.OceanLevel.X) - h * 0.15;
        var frontBrush = _pool.Linear3(
            new Point(0, top), new Point(0, h),
            Rgba(p.Secondary, 0.84 * s), 0.0,
            Rgba(p.Primary, 0.68 * s), 0.5,
            Rgba(Mix(p.Primary, p.Glow, 0.4), 0.50 * s), 1.0);
        dc.DrawGeometry(frontBrush, null, frontGeo);

        // 3 subsurface caustic glows drifting beneath front meniscus
        var lc = Mix(p.Glow, WhiteRgb, 0.5);
        double causticAlpha = (0.14 + 0.30 * ctx.Frame.Beat * ctx.Amp) * s;
        double r = Math.Max(h * 0.45, w * 0.08);
        for (int k = 0; k < 3; k++)
        {
            double x = w * (0.18 + 0.32 * k + 0.08 * Math.Sin(e.Time * 0.6 + k * 2.0));
            int idx = DesktopCompat.Clamp((int)Math.Round(x / w * (n - 1)), 0, n - 1);
            DrawGlow(dc, x, e.OceanFront[idx].Y + h * 0.12, r, lc, causticAlpha, 0.42, p.IsLightSurface);
        }
    }

    private void RenderOceanCrisp(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        int n = e.OceanCount;
        if (n < 2) return;
        double w = ctx.W, ws = ctx.WhiteScale;

        var surfaceGeo = BuildOpenCurve(e.OceanFront, n);
        double fx = DesktopCompat.Clamp(0.5 + 0.35 * Math.Sin(e.Time * 0.4), 0.0, 1.0);

        // Meniscus specular highlight (attenuated gently on FloatingLyrics to protect text contrast)
        double peakAlpha = ctx.IsLyrics ? 0.38 : 0.75;
        var spotBrush = _pool.Linear5(
            new Point(0, 0), new Point(w, 0),
            Rgba(WhiteRgb, 0), 0.0,
            Rgba(WhiteRgb, 0.08 * ws), DesktopCompat.Clamp(fx - 0.28, 0.01, 0.96),
            Rgba(WhiteRgb, peakAlpha * ws), DesktopCompat.Clamp(fx, 0.02, 0.98),
            Rgba(WhiteRgb, 0.10 * ws), DesktopCompat.Clamp(fx + 0.28, 0.03, 0.99),
            Rgba(WhiteRgb, 0), 1.0);
        dc.DrawGeometry(null, _pool.Pen(spotBrush, 1.1), surfaceGeo);

        var haloBrush = _pool.Linear3(
            new Point(0, 0), new Point(w, 0),
            Rgba(WhiteRgb, 0), 0.0,
            Rgba(WhiteRgb, 0.22 * ws), fx,
            Rgba(WhiteRgb, 0), 1.0);
        dc.DrawGeometry(null, _pool.Pen(haloBrush, 4.0), surfaceGeo);

        // Glass bubbles with specular highlight dot
        var bubFill = _pool.Solid(Rgba(WhiteRgb, 0.10 * ws));
        var bubPen = _pool.Pen(_pool.Solid(Rgba(WhiteRgb, 0.50 * ws)), 0.65);
        var bubDot = _pool.Solid(Rgba(WhiteRgb, 0.75 * ws));
        for (int i = 0; i < e.OceanBubbleCount; i++)
        {
            var b = e.OceanBubbles[i];
            dc.DrawEllipse(bubFill, bubPen, new Point(b.X, b.Y), b.R, b.R);
            dc.DrawEllipse(bubDot, null, new Point(b.X - b.R * 0.35, b.Y - b.R * 0.35), b.R * 0.3, b.R * 0.3);
        }
    }

    // =========================================================================
    // 2. 静谧 Serenity
    // =========================================================================

    private void RenderSerenitySoft(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        double w = ctx.W, h = ctx.H, s = ctx.SoftScale;
        var p = ctx.Palette;
        bool panel = VisualizerLiquidEngine.IsPanel(Surface, w, h);
        double sx = Math.Max(1.0, w / Math.Max(1.0, h) * (panel ? 0.50 : 0.34));

        // Ambient frosted tint wash
        dc.DrawRectangle(_pool.Solid(Rgba(Mix(p.Primary, p.Secondary, 0.5), 0.12 * s)), null, new Rect(0, 0, w, h));

        for (int i = 0; i < e.SerenityBlobCount; i++)
        {
            var o = e.SerenityBlobs[i];
            var col = i switch
            {
                0 => p.Primary,
                1 => p.Secondary,
                2 => p.Glow,
                3 => Mix(p.Primary, p.Secondary, 0.5),
                4 => Mix(p.Secondary, p.Glow, 0.5),
                _ => p.Primary
            };
            double R = (panel ? h * 0.50 : h * 1.05) * o.Swell.X;
            DrawEllipticalGlow(dc, o.X * w, o.Y * h, R * sx, R, col, 0.52 * s, 0.50, p.IsLightSurface);
        }
    }

    private void RenderSerenityCrisp(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        double w = ctx.W, h = ctx.H, ws = ctx.WhiteScale;
        var col = ctx.Palette.IsLightSurface ? Mix(ctx.Palette.Primary, LightMuteRgb, 0.3) : WhiteRgb;

        for (int i = 0; i < VisualizerLiquidEngine.MaxSerenityMotes; i++)
        {
            var m = e.SerenityMotes[i];
            double x = ((m.X + e.Time * 0.006 * (1.0 + (m.Seed % 1.0))) % 1.0) * w;
            if (x < 0) x += w;
            double y = m.Y * h + Math.Sin(e.Time * 0.4 + m.Seed) * h * 0.08;
            double a = (0.08 + (0.12 + 0.40 * ctx.Frame.Treble * ctx.Amp) * (0.5 + 0.5 * Math.Sin(e.Time * 1.7 + m.Seed * 3.0))) * ws;
            dc.DrawEllipse(_pool.Solid(Rgba(col, a)), null, new Point(x, y), m.R, m.R);
        }
    }

    // =========================================================================
    // 3. 暮光 Sunset
    // =========================================================================

    private void RenderSunsetSoft(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        double w = ctx.W, h = ctx.H, s = ctx.SoftScale;
        var p = ctx.Palette;

        var wa = Mix(p.Primary, SunsetWarmA, 0.45);
        var wb = Mix(p.Secondary, SunsetWarmB, 0.45);
        var wc = Mix(p.Glow, SunsetWarmC, 0.35);

        // Vertical dusk gradient
        var dusk = _pool.Linear3(
            new Point(0, 0), new Point(0, h),
            Rgba(wc, 0), 0.0,
            Rgba(wc, 0.14 * s), 0.55,
            Rgba(wc, 0.45 * s), 1.0);
        dc.DrawRectangle(dusk, null, new Rect(0, 0, w, h));

        // Breathing horizon glow
        double hy = e.SunsetHorizonY;
        double r = Math.Max(4.0, (h - hy) * 1.7 + h * 0.25);
        DrawEllipticalGlow(dc, w * 0.5, h * 1.02, Math.Max(w * 0.62, r), r, wb, 0.74 * s, 0.40, p.IsLightSurface);

        // Drifting warm sun orb
        double sx = w * (0.5 + 0.28 * VisualizerLiquidEngine.Noise(e.Time * 0.05, 3.0));
        double sunR = h * (0.24 + 0.08 * ctx.Frame.Beat * ctx.Amp);
        DrawGlow(dc, sx, hy + h * 0.06, sunR, Mix(wb, WhiteRgb, 0.45), (ctx.IsLyrics ? 0.62 : 0.88) * s, 0.55, p.IsLightSurface);

        // Diffusing rising dye plumes
        for (int i = 0; i < e.SunsetPlumeCount; i++)
        {
            var pl = e.SunsetPlumes[i];
            double a = Math.Sin(Math.PI * pl.Life) * (pl.Burst ? 0.32 : 0.22) * s;
            if (a <= 0.005) continue;
            DrawGlow(dc, pl.X, pl.Y, pl.R0 * (1.0 + pl.Life * 2.2), Mix(wa, wc, pl.Life), a, 0.50, p.IsLightSurface);
        }
    }

    private void RenderSunsetCrisp(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        double w = ctx.W, ws = ctx.WhiteScale;
        double hy = e.SunsetHorizonY;
        double a = (0.18 + 0.40 * ctx.Frame.Beat * ctx.Amp) * ws;
        var lineBrush = _pool.Linear3(
            new Point(0, 0), new Point(w, 0),
            Rgba(WhiteRgb, 0), 0.0,
            Rgba(WhiteRgb, a), 0.5,
            Rgba(WhiteRgb, 0), 1.0);
        dc.DrawRectangle(lineBrush, null, new Rect(0, hy - 0.5, w, 1.0));

        var softLineBrush = _pool.Linear3(
            new Point(0, 0), new Point(w, 0),
            Rgba(WhiteRgb, 0), 0.0,
            Rgba(WhiteRgb, a * 0.25), 0.5,
            Rgba(WhiteRgb, 0), 1.0);
        dc.DrawRectangle(softLineBrush, null, new Rect(0, hy - 2.0, w, 4.0));
    }

    // =========================================================================
    // 4. 水纹 Ripple — real 2D wave-equation refraction bitmap
    // =========================================================================

    private void RenderRippleSoft(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        double w = ctx.W, h = ctx.H, s = ctx.SoftScale;
        var p = ctx.Palette;

        var wash = _pool.Linear2(
            new Point(0, 0), new Point(w, h),
            Rgba(p.Primary, 0.26 * s),
            Rgba(p.Secondary, 0.26 * s));
        dc.DrawRectangle(wash, null, new Rect(0, 0, w, h));

        if (e.RippleGlowAlpha > 0.01)
            DrawGlow(dc, e.RippleGlowX * w, e.RippleGlowY * h, Math.Max(w, h) * 0.45, p.Glow, 0.45 * e.RippleGlowAlpha * s, 0.42, p.IsLightSurface);
    }

    private void RenderRippleCrisp(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        int gw = e.RippleW;
        int gh = e.RippleH;
        if (gw < 4 || gh < 4) return;

        if (_rippleBitmap is null || _ripplePixels is null || _rippleBmpW != gw || _rippleBmpH != gh)
        {
            _rippleBmpW = gw;
            _rippleBmpH = gh;
            _ripplePixels = new byte[gw * gh * 4];
            _rippleBitmap = new WriteableBitmap(gw, gh, 96, 96, PixelFormats.Pbgra32, null);
        }

        e.RenderRipplePixelsPbgra32(_ripplePixels, ctx.Palette, ctx.SoftScale, ctx.WhiteScale);
        _rippleBitmap.WritePixels(new Int32Rect(0, 0, gw, gh), _ripplePixels, gw * 4, 0);
        dc.DrawImage(_rippleBitmap, new Rect(0, 0, ctx.W, ctx.H));
    }

    // =========================================================================
    // 5. 脉动 Heartbeat — liquid-glass scanning ECG with silky C1 spline & fading afterglow
    // =========================================================================

    private void RenderHeartbeatSoft(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        int n = e.HeartSampleCount;
        if (n < 4) return;
        double w = ctx.W, h = ctx.H, s = ctx.SoftScale;
        var p = ctx.Palette;
        bool lt = p.IsLightSurface;
        double act = e.HeartActivity;
        double lyr = ctx.IsLyrics ? 0.68 : 1.0;
        double baseY = e.HeartBaseY;
        double trailDur = e.HeartTrailDuration;
        double rms = DesktopCompat.Clamp((ctx.Frame.Bass * 0.45 + ctx.Frame.Mid * 0.35 + ctx.Frame.Treble * 0.20) * 1.15, 0, 1.2);

        var mistCol = lt ? Mix(p.Glow, WhiteRgb, 0.22) : p.Primary;
        DrawEllipticalGlow(
            dc, w * 0.5, baseY, w * 0.56, Math.Max(8.0, h * 0.26),
            mistCol, (0.08 + 0.11 * rms * ctx.Amp) * (0.25 + 0.75 * act) * s * lyr, 0.50, lt);

        for (int i = 0; i < e.HeartPeakCount; i++)
        {
            var pk = e.HeartPeaks[i];
            double a = Math.Pow(1.0 - pk.Life, 1.9) * (lt ? 0.30 : 0.42) * Math.Min(1.15, pk.Strength) * s * lyr;
            if (a <= 0.004) continue;
            var pc = lt ? Mix(Mix(p.Glow, p.Secondary, pk.Life * 0.5), WhiteRgb, 0.26) : Mix(p.Glow, p.Primary, pk.Life);
            DrawGlow(dc, pk.X, pk.Y, Math.Max(h * 0.36, 16.0) * (1.0 + 0.35 * pk.Life), pc, a, 0.45, lt);
        }

        const int buckets = 20;
        int maxK = (int)Math.Floor(n * 0.84);
        int step = Math.Max(2, (int)Math.Ceiling((double)maxK / buckets));
        for (int k0 = 0; k0 < maxK; k0 += step)
        {
            int k1 = Math.Min(maxK, k0 + step);
            int km = (k0 + k1) >> 1;
            int midIdx = (e.HeartLastIndex - km + n * 2) % n;
            double age = e.HeartAge[midIdx];
            if (age >= trailDur) continue;
            double f = Math.Pow(DesktopCompat.Clamp(1.0 - age / trailDur, 0.0, 1.0), 1.75);
            if (f < 0.012) continue;

            var segGeo = BuildHeartbeatBucketGeometry(e, w, k0, k1, maxK, trailDur, act);
            if (segGeo is null) continue;

            double st = e.HeartStrength[midIdx];
            var baseCol = Mix(p.Secondary, Mix(p.Primary, p.Glow, 0.62), f);
            var col = lt ? Mix(baseCol, WhiteRgb, 0.24) : baseCol;
            double alpha = ((lt ? 0.13 : 0.24) + (lt ? 0.14 : 0.28) * st) * f * s * lyr;
            double thick = Math.Max(3.5, h * 0.072) * (0.48 + 0.68 * f);
            var cap = k0 == 0 ? PenLineCap.Round : PenLineCap.Flat;
            dc.DrawGeometry(null, _pool.Pen(_pool.Solid(Rgba(col, alpha)), thick, cap), segGeo);
        }

        if (act > 0.02)
        {
            double hr = Math.Max(11.0, h * (0.22 + 0.12 * e.HeartGlow));
            DrawEllipticalGlow(
                dc, e.HeartHeadX, e.HeartHeadY, hr * 1.45, hr,
                Mix(p.Glow, WhiteRgb, lt ? 0.42 : 0.32),
                ((lt ? 0.28 : 0.42) + (lt ? 0.22 : 0.32) * e.HeartGlow) * act * s * lyr,
                0.42, lt);
        }
    }

    private void RenderHeartbeatCrisp(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        int n = e.HeartSampleCount;
        if (n < 4) return;
        double w = ctx.W, h = ctx.H, ws = ctx.WhiteScale;
        var p = ctx.Palette;
        bool lt = p.IsLightSurface;
        double act = e.HeartActivity;
        double lyr = ctx.IsLyrics ? 0.72 : 1.0;
        double baseY = e.HeartBaseY;
        double trailDur = e.HeartTrailDuration;

        // Whisper-soft translucent center baseline
        var baseBrush = _pool.Linear3(
            new Point(0, 0), new Point(w, 0),
            Rgba(p.Glow, 0), 0.0,
            Rgba(lt ? p.Glow : WhiteRgb, 0.055 * (0.3 + 0.7 * act) * lyr * ws), 0.5,
            Rgba(p.Secondary, 0), 1.0);
        dc.DrawRectangle(baseBrush, null, new Rect(0, baseY - 0.5, w, 1.0));

        // Tapered 3-pass translucent liquid-glass ribbon (outer halo -> translucent body -> pearlescent head core)
        const int buckets = 24;
        int maxK = (int)Math.Floor(n * 0.84);
        int step = Math.Max(2, (int)Math.Ceiling((double)maxK / buckets));
        for (int k0 = 0; k0 < maxK; k0 += step)
        {
            int k1 = Math.Min(maxK, k0 + step);
            int km = (k0 + k1) >> 1;
            int midIdx = (e.HeartLastIndex - km + n * 2) % n;
            double age = e.HeartAge[midIdx];
            if (age >= trailDur) continue;
            double f = Math.Pow(DesktopCompat.Clamp(1.0 - age / trailDur, 0.0, 1.0), 1.75);
            if (f < 0.012) continue;

            var segGeo = BuildHeartbeatBucketGeometry(e, w, k0, k1, maxK, trailDur, act);
            if (segGeo is null) continue;

            var cap = k0 == 0 ? PenLineCap.Round : PenLineCap.Flat;

            // Pass 1: feathery pastel aura
            var haloCol = lt ? Mix(Mix(p.Secondary, p.Glow, f), WhiteRgb, 0.18) : Mix(p.Secondary, p.Glow, f);
            dc.DrawGeometry(null, _pool.Pen(_pool.Solid(Rgba(haloCol, (lt ? 0.13 : 0.26) * f * lyr)), 2.0 + (lt ? 4.6 : 4.8) * f, cap), segGeo);

            // Pass 2: translucent liquid body
            var bodyCol = lt
                ? Mix(Mix(p.Primary, p.Glow, 0.35 + 0.65 * f), WhiteRgb, 0.26)
                : Mix(Mix(p.Secondary, p.Glow, 0.35 + 0.65 * f), WhiteRgb, 0.14 * ws);
            dc.DrawGeometry(null, _pool.Pen(_pool.Solid(Rgba(bodyCol, (lt ? 0.32 : 0.52) * f * lyr)), (lt ? 0.90 : 0.95) + (lt ? 1.80 : 1.85) * f, cap), segGeo);

            // Pass 3: luminous pearlescent highlight filament near fresh head
            double pf = Math.Pow(f, 1.3);
            var pearlCol = Mix(p.Glow, WhiteRgb, lt ? 0.74 : 0.80 * ws);
            double pearlAlpha = (lt ? 0.58 : 0.82) * pf * lyr * ws;
            if (pearlAlpha > 0.008)
                dc.DrawGeometry(null, _pool.Pen(_pool.Solid(Rgba(pearlCol, pearlAlpha)), 0.55 + 0.95 * f, cap), segGeo);
        }

        // Multi-layered leading liquid-light droplet
        if (act > 0.02)
        {
            double r = DesktopCompat.Clamp(h * 0.046, 1.8, 3.2) * (1.0 + 0.24 * e.HeartGlow);
            DrawGlow(dc, e.HeartHeadX, e.HeartHeadY, r * 4.5, Mix(p.Glow, WhiteRgb, lt ? 0.45 : 0.52),
                ((lt ? 0.36 : 0.52) + (lt ? 0.20 : 0.28) * e.HeartGlow) * act * lyr, 0.36, lt);
            DrawGlow(dc, e.HeartHeadX, e.HeartHeadY, r * 1.9, WhiteRgb,
                (lt ? 0.62 : 0.82) * act * lyr * ws, 0.35, true);
            dc.DrawEllipse(_pool.Solid(Rgba(WhiteRgb, (lt ? 0.82 : 0.95) * act * lyr * ws)), null,
                new Point(e.HeartHeadX, e.HeartHeadY), r * 0.78, r * 0.78);
        }
    }

    private StreamGeometry? BuildHeartbeatBucketGeometry(
        VisualizerLiquidEngine e,
        double w,
        int k0,
        int k1,
        int maxK,
        double trailDur,
        double act)
    {
        int n = e.HeartSampleCount;
        StreamGeometry? geo = null;
        StreamGeometryContext? sctx = null;
        int runCount = 0;

        void FlushRun()
        {
            if (runCount < 2)
            {
                runCount = 0;
                return;
            }
            if (geo is null)
            {
                geo = new StreamGeometry();
                sctx = geo.Open();
            }
            sctx!.BeginFigure(new Point(_ecgRunBuf[0].X, _ecgRunBuf[0].Y), isFilled: false, isClosed: false);
            for (int i = 1; i < runCount - 1; i++)
            {
                double mx = (_ecgRunBuf[i].X + _ecgRunBuf[i + 1].X) * 0.5;
                double my = (_ecgRunBuf[i].Y + _ecgRunBuf[i + 1].Y) * 0.5;
                sctx.QuadraticBezierTo(new Point(_ecgRunBuf[i].X, _ecgRunBuf[i].Y), new Point(mx, my), isStroked: true, isSmoothJoin: true);
            }
            sctx.LineTo(new Point(_ecgRunBuf[runCount - 1].X, _ecgRunBuf[runCount - 1].Y), isStroked: true, isSmoothJoin: true);
            runCount = 0;
        }

        bool TryGetPoint(int k, out int idx, out VisualizerLiquidEngine.Vec2 pt)
        {
            if (k < 0)
            {
                if (act > 0.01 && e.HeartAge[e.HeartLastIndex] < trailDur)
                {
                    idx = e.HeartLastIndex;
                    pt = new VisualizerLiquidEngine.Vec2(e.HeartHeadX, e.HeartHeadY);
                    return true;
                }
                idx = -1;
                pt = default;
                return false;
            }
            if (k > maxK)
            {
                idx = -1;
                pt = default;
                return false;
            }
            idx = (e.HeartLastIndex - k + n * 2) % n;
            if (e.HeartAge[idx] >= trailDur)
            {
                idx = -1;
                pt = default;
                return false;
            }
            pt = e.SampleHeartbeatPoint(idx, w);
            return true;
        }

        bool hasPre = TryGetPoint(k0 - 1, out int preIdx, out var prePt);
        bool hasFirst = TryGetPoint(k0, out int firstIdx, out var firstPt);
        if (hasPre && hasFirst && firstIdx <= preIdx)
        {
            _ecgRunBuf[runCount++] = k0 == 0
                ? prePt
                : new VisualizerLiquidEngine.Vec2((prePt.X + firstPt.X) * 0.5, (prePt.Y + firstPt.Y) * 0.5);
        }

        int prevIdx = hasFirst ? firstIdx : -1;
        for (int k = k0; k <= k1; k++)
        {
            if (!TryGetPoint(k, out int idx, out var pt))
            {
                FlushRun();
                prevIdx = -1;
                continue;
            }
            if (prevIdx >= 0 && idx > prevIdx)
            {
                FlushRun();
            }
            if (runCount >= _ecgRunBuf.Length - 1)
            {
                var carry = _ecgRunBuf[runCount - 1];
                FlushRun();
                _ecgRunBuf[runCount++] = carry;
            }
            if (k == k1 && runCount > 0)
            {
                var prev = _ecgRunBuf[runCount - 1];
                _ecgRunBuf[runCount++] = new VisualizerLiquidEngine.Vec2((prev.X + pt.X) * 0.5, (prev.Y + pt.Y) * 0.5);
            }
            else
            {
                _ecgRunBuf[runCount++] = pt;
            }
            prevIdx = idx;
        }

        FlushRun();
        if (sctx is not null)
        {
            sctx.Close();
            geo!.Freeze();
        }
        return geo;
    }

    // =========================================================================
    // 6. 极光 Aurora — 3 layered flow-field curtains + fine vertical rays
    // =========================================================================

    private void RenderAuroraSoft(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        double s = ctx.SoftScale;
        var p = ctx.Palette;

        for (int i = 0; i < VisualizerLiquidEngine.AuroraRibbonCount; i++)
        {
            var r = e.AuroraRibbons[i];
            var (c0, c1) = i switch
            {
                0 => (p.Glow, p.Primary),
                1 => (p.Primary, p.Secondary),
                _ => (p.Secondary, p.Glow)
            };

            double mn = double.MaxValue, mx = double.MinValue;
            for (int j = 0; j <= VisualizerLiquidEngine.AuroraCols; j++)
            {
                if (r.Top[j].Y < mn) mn = r.Top[j].Y;
                if (r.Bot[j].Y > mx) mx = r.Bot[j].Y;
            }
            if (mx - mn < 1.0) continue;

            double k = (0.5 + 0.5 * r.Energy.X) * s;
            var lift0 = p.IsLightSurface ? c0 : Mix(c0, WhiteRgb, 0.18);
            var brush = _pool.Linear4(
                new Point(0, mn), new Point(0, mx),
                Rgba(lift0, 0), 0.0,
                Rgba(lift0, 0.62 * k), 0.35,
                Rgba(c1, 0.28 * k), 0.75,
                Rgba(c1, 0), 1.0);

            var ribbonGeo = BuildClosedRibbon(r.Top, r.Bot, VisualizerLiquidEngine.AuroraCols + 1);
            dc.DrawGeometry(brush, null, ribbonGeo);
        }
    }

    private static readonly double[] AuroraRayLevels = [0.14, 0.28, 0.42, 0.58, 0.74, 0.90];

    private void RenderAuroraCrisp(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        double w = ctx.W;
        double rayScale = ctx.IsLyrics ? 0.58 : 1.0;
        var p = ctx.Palette;
        double step = Math.Max(4.0, w / 64.0);
        int cols = VisualizerLiquidEngine.AuroraCols;

        for (int i = 0; i < 2; i++)
        {
            var r = e.AuroraRibbons[i];
            var c0 = i == 0 ? p.Glow : p.Primary;
            var col = Mix(c0, WhiteRgb, 0.35 * ctx.WhiteScale);

            // Use 6 pooled relative-vertical brushes at quantized opacities instead of per-ray PushOpacity
            // (which forces WPF to allocate an offscreen opacity layer per ray).
            var b0 = _pool.RelativeVertical3(Rgba(col, 0), 0.0, Rgba(col, AuroraRayLevels[0]), 0.30, Rgba(col, 0), 1.0);
            var b1 = _pool.RelativeVertical3(Rgba(col, 0), 0.0, Rgba(col, AuroraRayLevels[1]), 0.30, Rgba(col, 0), 1.0);
            var b2 = _pool.RelativeVertical3(Rgba(col, 0), 0.0, Rgba(col, AuroraRayLevels[2]), 0.30, Rgba(col, 0), 1.0);
            var b3 = _pool.RelativeVertical3(Rgba(col, 0), 0.0, Rgba(col, AuroraRayLevels[3]), 0.30, Rgba(col, 0), 1.0);
            var b4 = _pool.RelativeVertical3(Rgba(col, 0), 0.0, Rgba(col, AuroraRayLevels[4]), 0.30, Rgba(col, 0), 1.0);
            var b5 = _pool.RelativeVertical3(Rgba(col, 0), 0.0, Rgba(col, AuroraRayLevels[5]), 0.30, Rgba(col, 0), 1.0);

            for (double x = step * 0.5 + i * step * 0.5; x < w; x += step)
            {
                int j = DesktopCompat.Clamp((int)Math.Round(x / w * cols), 0, cols);
                double top = r.Top[j].Y;
                double bot = r.Bot[cols - j].Y;
                double len = bot - top;
                if (len <= 1.5) continue;

                int bi = Math.Min(VisualizerFrame.BandCount - 1, (int)(x / w * 28.0));
                double bv = ctx.Frame.Bands[bi];
                double a = (0.10 + 0.42 * bv * ctx.Amp) * (0.5 + 0.5 * Math.Sin(x * 0.7 + e.AuroraPhase * 3.0 + i)) * rayScale;
                if (a <= 0.03) continue;

                Brush rayBrush = a < 0.21 ? b0
                    : a < 0.35 ? b1
                    : a < 0.50 ? b2
                    : a < 0.66 ? b3
                    : a < 0.82 ? b4
                    : b5;
                dc.DrawRectangle(rayBrush, null, new Rect(x - 0.5, top, 1.0, len));
            }
        }
    }

    // =========================================================================
    // 7. 频谱 Spectrum — elastic liquid silhouette + flinging droplets
    // =========================================================================

    private void RenderSpectrumSoft(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        int m = e.SpectrumCount;
        if (m < 2) return;
        double w = ctx.W, s = ctx.SoftScale;
        var p = ctx.Palette;
        double rms = DesktopCompat.Clamp((ctx.Frame.Bass * 0.45 + ctx.Frame.Mid * 0.35 + ctx.Frame.Treble * 0.20) * 1.15, 0, 1.2);

        DrawEllipticalGlow(dc, w * 0.5, e.SpectrumBaseY, w * 0.55, Math.Max(4.0, e.SpectrumHeight * 0.9), p.Primary, (0.22 + 0.30 * rms * ctx.Amp) * s, 0.50, p.IsLightSurface);

        var bodyGeo = BuildSpectrumGeometry(e, w, ctx.H);
        dc.DrawGeometry(_pool.Solid(Rgba(p.Secondary, 0.60 * s)), null, bodyGeo);

        for (int i = 0; i < e.SpectrumDropletCount; i++)
        {
            var d = e.SpectrumDroplets[i];
            DrawGlow(dc, d.X, d.Y, d.R * 4.0, p.Glow, 0.50 * s, 0.42, p.IsLightSurface);
        }
    }

    private void RenderSpectrumCrisp(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        int m = e.SpectrumCount;
        if (m < 2) return;
        double w = ctx.W, h = ctx.H, s = ctx.SoftScale, ws = ctx.WhiteScale;
        var p = ctx.Palette;

        Brush fillBrush;
        if (e.SpectrumMirrored)
        {
            fillBrush = _pool.Linear3(
                new Point(0, e.SpectrumBaseY - e.SpectrumHeight),
                new Point(0, e.SpectrumBaseY + e.SpectrumHeight),
                Rgba(p.Glow, 0.85 * s), 0.0,
                Rgba(p.Primary, 0.50 * s), 0.5,
                Rgba(p.Glow, 0.70 * s), 1.0);
        }
        else
        {
            fillBrush = _pool.Linear2(
                new Point(0, e.SpectrumBaseY - e.SpectrumHeight),
                new Point(0, h),
                Rgba(p.Glow, 0.85 * s),
                Rgba(p.Primary, 0.40 * s));
        }

        var bodyGeo = BuildSpectrumGeometry(e, w, h);
        dc.DrawGeometry(fillBrush, null, bodyGeo);

        var topLine = BuildOpenCurve(e.SpectrumTop, m + 2);
        dc.DrawGeometry(null, _pool.Pen(_pool.Solid(Rgba(WhiteRgb, 0.42 * ws)), 0.9), topLine);

        var dropFill = _pool.Solid(Rgba(Mix(p.Glow, WhiteRgb, 0.35 * ws), 0.92 * s));
        var dropDot = _pool.Solid(Rgba(WhiteRgb, 0.85 * ws));
        for (int i = 0; i < e.SpectrumDropletCount; i++)
        {
            var d = e.SpectrumDroplets[i];
            dc.DrawEllipse(dropFill, null, new Point(d.X, d.Y), d.R, d.R);
            dc.DrawEllipse(dropDot, null, new Point(d.X - d.R * 0.3, d.Y - d.R * 0.3), d.R * 0.35, d.R * 0.35);
        }
    }

    // =========================================================================
    // 8. 呼吸 Breathe — whole-glass volume luminance + luminous inner rim
    // =========================================================================

    private void RenderBreatheSoft(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        double w = ctx.W, h = ctx.H, s = ctx.SoftScale;
        var p = ctx.Palette;
        double k = DesktopCompat.Clamp(e.BreatheSpring.X, 0.0, 1.2);
        var col = Mix(p.Primary, p.Secondary, 0.5 + 0.5 * Math.Sin(e.Time * 0.15));

        var wash = _pool.Linear2(
            new Point(0, 0), new Point(w, 0),
            Rgba(p.Primary, (0.08 + 0.22 * k) * s),
            Rgba(p.Secondary, (0.08 + 0.22 * k) * s));
        dc.DrawRectangle(wash, null, new Rect(0, 0, w, h));

        double R = h * (0.50 + 0.55 * k);
        double sx = Math.Max(1.0, w / Math.Max(1.0, h) * 0.45);
        DrawEllipticalGlow(dc, w * 0.5, h * 0.5, R * sx, R, Mix(col, WhiteRgb, 0.22 * ctx.WhiteScale), (0.30 + 0.50 * k) * s, 0.55, p.IsLightSurface);

        double ox = w * 0.5 + Math.Cos(e.BreatheOrbit) * w * 0.25;
        double oy = h * 0.5 + Math.Sin(e.BreatheOrbit * 1.3) * h * 0.20;
        DrawGlow(dc, ox, oy, h * 0.70, p.Glow, 0.28 * k * s, 0.42, p.IsLightSurface);
    }

    private void RenderBreatheCrisp(DrawingContext dc, in RenderCtx ctx)
    {
        var e = ctx.Engine;
        double w = ctx.W, h = ctx.H, r = ctx.Radius;
        var p = ctx.Palette;
        double k = DesktopCompat.Clamp(e.BreatheSpring.X, 0.0, 1.2);
        var col = Mix(p.Primary, p.Secondary, 0.5 + 0.5 * Math.Sin(e.Time * 0.15));
        double innerR = Math.Max(0, r - 1.2);

        // Two-pass soft luminous inner border (wide outer halo + crisp inner filament) — avoids heavy DropShadowEffect cost.
        var outerGlowPen = _pool.Pen(_pool.Solid(Rgba(col, 0.22 * k * ctx.SoftScale)), 5.0);
        dc.DrawRoundedRectangle(null, outerGlowPen, new Rect(2.0, 2.0, Math.Max(0, w - 4.0), Math.Max(0, h - 4.0)), Math.Max(0, r - 2.0), Math.Max(0, r - 2.0));

        var midGlowPen = _pool.Pen(_pool.Solid(Rgba(col, 0.34 * k * ctx.SoftScale)), 2.6);
        dc.DrawRoundedRectangle(null, midGlowPen, new Rect(1.5, 1.5, Math.Max(0, w - 3.0), Math.Max(0, h - 3.0)), Math.Max(0, r - 1.5), Math.Max(0, r - 1.5));

        var rimPen = _pool.Pen(_pool.Solid(Rgba(Mix(col, WhiteRgb, 0.50 * ctx.WhiteScale), (0.10 + 0.35 * k) * ctx.WhiteScale)), 1.3);
        dc.DrawRoundedRectangle(null, rimPen, new Rect(1.2, 1.2, Math.Max(0, w - 2.4), Math.Max(0, h - 2.4)), innerR, innerR);
    }

    // =========================================================================
    // Geometry & Glow Helpers
    // =========================================================================

    private void DrawGlow(DrawingContext dc, double x, double y, double r, VisualizerRgb col, double alpha, double midStop, bool isLight)
    {
        if (r <= 0.5 || alpha <= 0.004) return;
        var centerCol = isLight ? col : Mix(col, WhiteRgb, 0.22);
        var brush = _pool.Radial3(
            new Point(x, y), new Point(x, y), r, r,
            Rgba(centerCol, alpha), 0.0,
            Rgba(col, alpha * 0.44), midStop,
            Rgba(col, 0), 1.0);
        dc.DrawRectangle(brush, null, new Rect(x - r, y - r, r * 2.0, r * 2.0));
    }

    private void DrawEllipticalGlow(DrawingContext dc, double x, double y, double rx, double ry, VisualizerRgb col, double alpha, double midStop, bool isLight)
    {
        if (rx <= 0.5 || ry <= 0.5 || alpha <= 0.004) return;
        var centerCol = isLight ? col : Mix(col, WhiteRgb, 0.20);
        var brush = _pool.Radial3(
            new Point(x, y), new Point(x, y), rx, ry,
            Rgba(centerCol, alpha), 0.0,
            Rgba(col, alpha * 0.44), midStop,
            Rgba(col, 0), 1.0);
        dc.DrawRectangle(brush, null, new Rect(x - rx, y - ry, rx * 2.0, ry * 2.0));
    }

    private static StreamGeometry BuildOpenCurve(VisualizerLiquidEngine.Vec2[] pts, int count)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(pts[0].X, pts[0].Y), isFilled: false, isClosed: false);
            AppendSmoothTo(ctx, pts, count, isStroked: true);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildFilledCurveToBottom(VisualizerLiquidEngine.Vec2[] pts, int count, double w, double bottomY)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(pts[0].X, pts[0].Y), isFilled: true, isClosed: true);
            AppendSmoothTo(ctx, pts, count, isStroked: false);
            ctx.LineTo(new Point(w, bottomY), isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(0, bottomY), isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildClosedRibbon(VisualizerLiquidEngine.Vec2[] top, VisualizerLiquidEngine.Vec2[] bot, int count)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(top[0].X, top[0].Y), isFilled: true, isClosed: true);
            AppendSmoothTo(ctx, top, count, isStroked: false);
            ctx.LineTo(new Point(bot[0].X, bot[0].Y), isStroked: false, isSmoothJoin: false);
            AppendSmoothTo(ctx, bot, count, isStroked: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildSpectrumGeometry(VisualizerLiquidEngine e, double w, double h)
    {
        int count = e.SpectrumCount + 2;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(e.SpectrumTop[0].X, e.SpectrumTop[0].Y), isFilled: true, isClosed: true);
            AppendSmoothTo(ctx, e.SpectrumTop, count, isStroked: false);
            if (e.SpectrumMirrored)
            {
                ctx.LineTo(new Point(e.SpectrumBot[0].X, e.SpectrumBot[0].Y), isStroked: false, isSmoothJoin: false);
                AppendSmoothTo(ctx, e.SpectrumBot, count, isStroked: false);
            }
            else
            {
                ctx.LineTo(new Point(w, h + 4), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(0, h + 4), isStroked: false, isSmoothJoin: false);
            }
        }
        geo.Freeze();
        return geo;
    }

    private static void AppendSmoothTo(StreamGeometryContext ctx, VisualizerLiquidEngine.Vec2[] pts, int count, bool isStroked)
    {
        for (int i = 1; i < count - 1; i++)
        {
            ctx.QuadraticBezierTo(
                new Point(pts[i].X, pts[i].Y),
                new Point((pts[i].X + pts[i + 1].X) * 0.5, (pts[i].Y + pts[i + 1].Y) * 0.5),
                isStroked: isStroked, isSmoothJoin: true);
        }
        ctx.LineTo(new Point(pts[count - 1].X, pts[count - 1].Y), isStroked: isStroked, isSmoothJoin: true);
    }

    private static void AddRoundedRect(StreamGeometryContext ctx, double x, double y, double w, double h, double r)
    {
        r = Math.Max(0, Math.Min(r, Math.Min(w, h) * 0.5));
        if (r < 0.1)
        {
            ctx.BeginFigure(new Point(x, y), true, true);
            ctx.LineTo(new Point(x + w, y), false, false);
            ctx.LineTo(new Point(x + w, y + h), false, false);
            ctx.LineTo(new Point(x, y + h), false, false);
            return;
        }
        var arc = new Size(r, r);
        ctx.BeginFigure(new Point(x + r, y), true, true);
        ctx.LineTo(new Point(x + w - r, y), false, false);
        ctx.ArcTo(new Point(x + w, y + r), arc, 0, false, SweepDirection.Clockwise, false, false);
        ctx.LineTo(new Point(x + w, y + h - r), false, false);
        ctx.ArcTo(new Point(x + w - r, y + h), arc, 0, false, SweepDirection.Clockwise, false, false);
        ctx.LineTo(new Point(x + r, y + h), false, false);
        ctx.ArcTo(new Point(x, y + h - r), arc, 0, false, SweepDirection.Clockwise, false, false);
        ctx.LineTo(new Point(x, y + r), false, false);
        ctx.ArcTo(new Point(x + r, y), arc, 0, false, SweepDirection.Clockwise, false, false);
    }

    private static VisualizerRgb Mix(VisualizerRgb a, VisualizerRgb b, double t) =>
        VisualizerColorResolver.Lerp(a, b, t);

    private static Color Rgba(VisualizerRgb c, double alpha)
    {
        byte a = (byte)DesktopCompat.Clamp((int)Math.Round(DesktopCompat.Clamp(alpha, 0.0, 1.0) * 255.0), 0, 255);
        return Color.FromArgb(a, c.R, c.G, c.B);
    }

    private static bool RgbClose(VisualizerRgb a, VisualizerRgb b) =>
        Math.Abs(a.R - b.R) <= 1 && Math.Abs(a.G - b.G) <= 1 && Math.Abs(a.B - b.B) <= 1;

    private readonly struct RenderCtx(
        double w,
        double h,
        double radius,
        double amp,
        double softScale,
        double whiteScale,
        bool isLyrics,
        VisualizerPalette palette,
        VisualizerFrame frame,
        VisualizerLiquidEngine engine)
    {
        public readonly double W = w;
        public readonly double H = h;
        public readonly double Radius = radius;
        public readonly double Amp = amp;
        public readonly double SoftScale = softScale;
        public readonly double WhiteScale = whiteScale;
        public readonly bool IsLyrics = isLyrics;
        public readonly VisualizerPalette Palette = palette;
        public readonly VisualizerFrame Frame = frame;
        public readonly VisualizerLiquidEngine Engine = engine;
    }

    /// <summary>
    /// Per-instance reusable brush & pen pool. Each draw call within a frame claims its own distinct slot
    /// so brushes are never aliased inside a frame and never reallocated across frames.
    /// </summary>
    private sealed class DrawPool
    {
        private readonly List<RadialGradientBrush> _radials = new(80);
        private readonly List<LinearGradientBrush> _linears2 = new(16);
        private readonly List<LinearGradientBrush> _linears3 = new(16);
        private readonly List<LinearGradientBrush> _linears4 = new(8);
        private readonly List<LinearGradientBrush> _linears5 = new(4);
        private readonly List<LinearGradientBrush> _relVert3 = new(16);
        private readonly List<SolidColorBrush> _solids = new(32);
        private readonly List<Pen> _pens = new(16);

        private int _radialIdx;
        private int _linear2Idx;
        private int _linear3Idx;
        private int _linear4Idx;
        private int _linear5Idx;
        private int _relVert3Idx;
        private int _solidIdx;
        private int _penIdx;

        public void Reset()
        {
            _radialIdx = 0;
            _linear2Idx = 0;
            _linear3Idx = 0;
            _linear4Idx = 0;
            _linear5Idx = 0;
            _relVert3Idx = 0;
            _solidIdx = 0;
            _penIdx = 0;
        }

        public SolidColorBrush Solid(Color c)
        {
            SolidColorBrush b;
            if (_solidIdx < _solids.Count)
            {
                b = _solids[_solidIdx++];
                b.Color = c;
            }
            else
            {
                b = new SolidColorBrush(c);
                _solids.Add(b);
                _solidIdx++;
            }
            return b;
        }

        public Pen Pen(Brush brush, double thickness, PenLineCap cap = PenLineCap.Round)
        {
            Pen p;
            if (_penIdx < _pens.Count)
            {
                p = _pens[_penIdx++];
                p.Brush = brush;
                p.Thickness = thickness;
                p.StartLineCap = cap;
                p.EndLineCap = cap;
            }
            else
            {
                p = new Pen(brush, thickness) { StartLineCap = cap, EndLineCap = cap, LineJoin = PenLineJoin.Round };
                _pens.Add(p);
                _penIdx++;
            }
            return p;
        }

        public RadialGradientBrush Radial3(Point center, Point origin, double rx, double ry, Color c0, double o0, Color c1, double o1, Color c2, double o2)
        {
            RadialGradientBrush b;
            if (_radialIdx < _radials.Count)
            {
                b = _radials[_radialIdx++];
            }
            else
            {
                b = new RadialGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    GradientStops = new GradientStopCollection
                    {
                        new GradientStop(c0, o0),
                        new GradientStop(c1, o1),
                        new GradientStop(c2, o2)
                    }
                };
                _radials.Add(b);
                _radialIdx++;
            }
            b.Center = center;
            b.GradientOrigin = origin;
            b.RadiusX = rx;
            b.RadiusY = ry;
            var stops = b.GradientStops;
            stops[0].Color = c0; stops[0].Offset = o0;
            stops[1].Color = c1; stops[1].Offset = o1;
            stops[2].Color = c2; stops[2].Offset = o2;
            return b;
        }

        public LinearGradientBrush Linear2(Point start, Point end, Color c0, Color c1)
        {
            LinearGradientBrush b;
            if (_linear2Idx < _linears2.Count)
            {
                b = _linears2[_linear2Idx++];
            }
            else
            {
                b = new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    GradientStops = new GradientStopCollection
                    {
                        new GradientStop(c0, 0.0),
                        new GradientStop(c1, 1.0)
                    }
                };
                _linears2.Add(b);
                _linear2Idx++;
            }
            b.StartPoint = start;
            b.EndPoint = end;
            var stops = b.GradientStops;
            stops[0].Color = c0;
            stops[1].Color = c1;
            return b;
        }

        public LinearGradientBrush Linear3(Point start, Point end, Color c0, double o0, Color c1, double o1, Color c2, double o2)
        {
            LinearGradientBrush b;
            if (_linear3Idx < _linears3.Count)
            {
                b = _linears3[_linear3Idx++];
            }
            else
            {
                b = new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    GradientStops = new GradientStopCollection
                    {
                        new GradientStop(c0, o0),
                        new GradientStop(c1, o1),
                        new GradientStop(c2, o2)
                    }
                };
                _linears3.Add(b);
                _linear3Idx++;
            }
            b.StartPoint = start;
            b.EndPoint = end;
            var stops = b.GradientStops;
            stops[0].Color = c0; stops[0].Offset = o0;
            stops[1].Color = c1; stops[1].Offset = o1;
            stops[2].Color = c2; stops[2].Offset = o2;
            return b;
        }

        public LinearGradientBrush Linear4(Point start, Point end, Color c0, double o0, Color c1, double o1, Color c2, double o2, Color c3, double o3)
        {
            LinearGradientBrush b;
            if (_linear4Idx < _linears4.Count)
            {
                b = _linears4[_linear4Idx++];
            }
            else
            {
                b = new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    GradientStops = new GradientStopCollection
                    {
                        new GradientStop(c0, o0),
                        new GradientStop(c1, o1),
                        new GradientStop(c2, o2),
                        new GradientStop(c3, o3)
                    }
                };
                _linears4.Add(b);
                _linear4Idx++;
            }
            b.StartPoint = start;
            b.EndPoint = end;
            var stops = b.GradientStops;
            stops[0].Color = c0; stops[0].Offset = o0;
            stops[1].Color = c1; stops[1].Offset = o1;
            stops[2].Color = c2; stops[2].Offset = o2;
            stops[3].Color = c3; stops[3].Offset = o3;
            return b;
        }

        public LinearGradientBrush Linear5(Point start, Point end, Color c0, double o0, Color c1, double o1, Color c2, double o2, Color c3, double o3, Color c4, double o4)
        {
            LinearGradientBrush b;
            if (_linear5Idx < _linears5.Count)
            {
                b = _linears5[_linear5Idx++];
            }
            else
            {
                b = new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    GradientStops = new GradientStopCollection
                    {
                        new GradientStop(c0, o0),
                        new GradientStop(c1, o1),
                        new GradientStop(c2, o2),
                        new GradientStop(c3, o3),
                        new GradientStop(c4, o4)
                    }
                };
                _linears5.Add(b);
                _linear5Idx++;
            }
            b.StartPoint = start;
            b.EndPoint = end;
            var stops = b.GradientStops;
            stops[0].Color = c0; stops[0].Offset = o0;
            stops[1].Color = c1; stops[1].Offset = o1;
            stops[2].Color = c2; stops[2].Offset = o2;
            stops[3].Color = c3; stops[3].Offset = o3;
            stops[4].Color = c4; stops[4].Offset = o4;
            return b;
        }

        public LinearGradientBrush RelativeVertical3(Color c0, double o0, Color c1, double o1, Color c2, double o2)
        {
            LinearGradientBrush b;
            if (_relVert3Idx < _relVert3.Count)
            {
                b = _relVert3[_relVert3Idx++];
            }
            else
            {
                b = new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.RelativeToBoundingBox,
                    StartPoint = new Point(0.5, 0.0),
                    EndPoint = new Point(0.5, 1.0),
                    GradientStops = new GradientStopCollection
                    {
                        new GradientStop(c0, o0),
                        new GradientStop(c1, o1),
                        new GradientStop(c2, o2)
                    }
                };
                _relVert3.Add(b);
                _relVert3Idx++;
            }
            var stops = b.GradientStops;
            stops[0].Color = c0; stops[0].Offset = o0;
            stops[1].Color = c1; stops[1].Offset = o1;
            stops[2].Color = c2; stops[2].Offset = o2;
            return b;
        }
    }
}
