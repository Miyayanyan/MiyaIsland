using MiyaIsland.Models;

namespace MiyaIsland.Services;

/// <summary>
/// Pure-C# physical simulation engine for the 8 MiyaIsland liquid-glass visualizer themes.
/// Matches the validated HTML demo physics (coupled 1D/2D wave equations, spring-mass inertia,
/// flow-field curtains, scanning liquid-glass ECG, flinging liquid droplets, and long-envelope breathing)
/// with pre-allocated pools so steady-state updates perform zero heap allocations.
/// </summary>
public sealed class VisualizerLiquidEngine
{
    public const double Tau = Math.PI * 2.0;

    public const int MaxOceanNodes = 96;
    public const int MaxOceanBubbles = 32;
    public const int MaxSerenityBlobs = 6;
    public const int MaxSerenityMotes = 16;
    public const int MaxSunsetPlumes = 64;
    public const int MaxRippleWidth = 144;
    public const int MaxRippleHeight = 84;
    public const int MaxHeartbeatSamples = 280;
    public const int MaxHeartbeatPulses = 6;
    public const int MaxHeartbeatPeaks = 12;
    public const int AuroraRibbonCount = 3;
    public const int AuroraCols = 36;
    public const int MaxSpectrumCols = 48;
    public const int MaxSpectrumDroplets = 32;

    public struct Vec2
    {
        public double X;
        public double Y;
        public Vec2(double x, double y) { X = x; Y = y; }
    }

    public struct Spring1D
    {
        public double X;
        public double V;

        public void Step(double target, double stiffness, double damping, double dt)
        {
            V += (stiffness * (target - X) - damping * V) * dt;
            X += V * dt;
        }
    }

    public struct OceanBubble
    {
        public double X;
        public double Y;
        public double R;
        public double Vy;
        public double Phase;
    }

    public struct SerenityBlob
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double Seed;
        public Spring1D Swell;
        public int Band;
    }

    public struct SerenityMote
    {
        public double X;
        public double Y;
        public double Seed;
        public double R;
    }

    public struct SunsetPlume
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double R0;
        public double Life;
        public double Duration;
        public double Seed;
        public bool Burst;
    }

    public struct HeartbeatEcgPulse
    {
        public double Time;
        public double Duration;
        public double Amplitude;
        public bool Peaked;
    }

    public struct HeartbeatEcgPeak
    {
        public double X;
        public double Y;
        public double Life;
        public double Duration;
        public double Strength;
    }

    public struct AuroraRibbon
    {
        public double Seed;
        public Spring1D Energy;
        public Spring1D HeightKick;
        public Vec2[] Top;
        public Vec2[] Bot;
    }

    public struct SpectrumDroplet
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double R;
        public int Sign; // -1 = upward, +1 = downward mirror
    }

    private uint _rng = 0x9E3779B9u;
    private float _prevBeat;
    private double _beatCooldown;
    private double _time;
    private double _lastWidth;
    private double _lastHeight;
    private VisualizerTheme _initializedTheme = VisualizerTheme.Off;
    private VisualizerSurface _initializedSurface = VisualizerSurface.MainIsland;

    // 1. Ocean state
    public int OceanCount { get; private set; }
    public readonly double[] OceanY = new double[MaxOceanNodes];
    public readonly double[] OceanV = new double[MaxOceanNodes];
    public readonly Vec2[] OceanFront = new Vec2[MaxOceanNodes];
    public readonly Vec2[] OceanBack = new Vec2[MaxOceanNodes];
    public Spring1D OceanTilt;
    public Spring1D OceanLevel;
    private int _oceanDir = 1;
    public readonly OceanBubble[] OceanBubbles = new OceanBubble[MaxOceanBubbles];
    public int OceanBubbleCount { get; private set; }

    // 2. Serenity state
    public int SerenityBlobCount { get; private set; }
    public readonly SerenityBlob[] SerenityBlobs = new SerenityBlob[MaxSerenityBlobs];
    public readonly SerenityMote[] SerenityMotes = new SerenityMote[MaxSerenityMotes];

    // 3. Sunset state
    public Spring1D SunsetHorizon;
    public double SunsetHorizonY { get; private set; }
    public readonly SunsetPlume[] SunsetPlumes = new SunsetPlume[MaxSunsetPlumes];
    public int SunsetPlumeCount { get; private set; }
    private double _sunsetAccum;

    // 4. Ripple state (real 2D wave equation heightfield)
    public int RippleW { get; private set; }
    public int RippleH { get; private set; }
    public readonly float[] RippleA = new float[MaxRippleWidth * MaxRippleHeight];
    public readonly float[] RippleB = new float[MaxRippleWidth * MaxRippleHeight];
    private bool _rippleSwap;
    private double _rippleAccum;
    private double _rippleAmbient;
    public double RippleGlowX { get; private set; } = 0.5;
    public double RippleGlowY { get; private set; } = 0.5;
    public double RippleGlowAlpha { get; private set; }

    public float[] RippleCurrent => _rippleSwap ? RippleB : RippleA;
    private float[] RipplePrevious => _rippleSwap ? RippleA : RippleB;

    // 5. Heartbeat state (scanning liquid-glass ECG)
    public int HeartSampleCount { get; private set; }
    public readonly double[] HeartY = new double[MaxHeartbeatSamples];
    public readonly double[] HeartAge = new double[MaxHeartbeatSamples];
    public readonly double[] HeartStrength = new double[MaxHeartbeatSamples];
    public readonly HeartbeatEcgPulse[] HeartPulses = new HeartbeatEcgPulse[MaxHeartbeatPulses];
    public int HeartPulseCount { get; private set; }
    public readonly HeartbeatEcgPeak[] HeartPeaks = new HeartbeatEcgPeak[MaxHeartbeatPeaks];
    public int HeartPeakCount { get; private set; }
    public double HeartHead { get; private set; }
    public int HeartLastIndex { get; private set; }
    public double HeartHeadX { get; private set; }
    public double HeartHeadY { get; private set; }
    public double HeartCurrentY { get; private set; }
    public double HeartBaseY { get; private set; }
    public double HeartMaxH { get; private set; }
    public double HeartSweepSeconds { get; private set; } = 2.25;
    public double HeartTrailDuration => HeartSweepSeconds * 0.82;
    public double HeartGlow { get; private set; }
    public double HeartActivity { get; private set; }
    private Spring1D _heartShimmer;

    // 6. Aurora state
    public double AuroraPhase { get; private set; }
    public readonly AuroraRibbon[] AuroraRibbons = new AuroraRibbon[AuroraRibbonCount];

    // 7. Spectrum state
    public int SpectrumCount { get; private set; }
    public readonly double[] SpectrumX = new double[MaxSpectrumCols];
    public readonly double[] SpectrumV = new double[MaxSpectrumCols];
    public readonly Vec2[] SpectrumTop = new Vec2[MaxSpectrumCols + 2];
    public readonly Vec2[] SpectrumBot = new Vec2[MaxSpectrumCols + 2];
    public readonly SpectrumDroplet[] SpectrumDroplets = new SpectrumDroplet[MaxSpectrumDroplets];
    public int SpectrumDropletCount { get; private set; }
    public double SpectrumBaseY { get; private set; }
    public double SpectrumHeight { get; private set; }
    public bool SpectrumMirrored { get; private set; }

    // 8. Breathe state
    public double BreatheEnvelope { get; private set; }
    public Spring1D BreatheSpring;
    public double BreatheOrbit { get; private set; }

    public double Time => _time;
    public double FadeEnvelope { get; private set; }

    public VisualizerLiquidEngine()
    {
        for (int i = 0; i < AuroraRibbonCount; i++)
        {
            AuroraRibbons[i] = new AuroraRibbon
            {
                Seed = i * 2.1 + 0.5,
                Top = new Vec2[AuroraCols + 1],
                Bot = new Vec2[AuroraCols + 1]
            };
        }
    }

    public static double Noise(double x, double s = 0) =>
        Math.Sin(x + s) * 0.5 + Math.Sin(x * 2.13 + s * 1.71) * 0.3 + Math.Sin(x * 4.37 + s * 2.93) * 0.2;

    private double NextDouble()
    {
        uint x = _rng;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rng = x == 0 ? 0x9E3779B9u : x;
        return (x & 0x00FFFFFFu) / 16777216.0;
    }

    public void Reset(VisualizerTheme theme, double width, double height, VisualizerSurface surface)
    {
        _initializedTheme = theme;
        _initializedSurface = surface;
        _lastWidth = width;
        _lastHeight = height;
        _prevBeat = 0;
        _beatCooldown = 0;
        FadeEnvelope = 0;

        bool panel = IsPanel(surface, width, height);
        switch (theme)
        {
            case VisualizerTheme.Ocean:
                InitOcean(width, height, panel);
                break;
            case VisualizerTheme.Serenity:
                InitSerenity(panel);
                break;
            case VisualizerTheme.Sunset:
                InitSunset(height);
                break;
            case VisualizerTheme.Ripple:
                InitRipple(width, height);
                break;
            case VisualizerTheme.Heartbeat:
                InitHeartbeat(width, height, surface, panel);
                break;
            case VisualizerTheme.Aurora:
                InitAurora(width, height, panel);
                break;
            case VisualizerTheme.Spectrum:
                InitSpectrum(width, height, panel);
                break;
            case VisualizerTheme.Breathe:
                InitBreathe();
                break;
        }
    }

    public void ClearToRest()
    {
        _prevBeat = 0;
        _beatCooldown = 0;
        FadeEnvelope = 0;
        Array.Clear(OceanY, 0, OceanY.Length);
        Array.Clear(OceanV, 0, OceanV.Length);
        OceanBubbleCount = 0;
        OceanTilt = default;
        SunsetPlumeCount = 0;
        _sunsetAccum = 0;
        Array.Clear(RippleA, 0, RippleA.Length);
        Array.Clear(RippleB, 0, RippleB.Length);
        RippleGlowAlpha = 0;
        Array.Clear(HeartY, 0, HeartY.Length);
        Array.Clear(HeartStrength, 0, HeartStrength.Length);
        for (int i = 0; i < HeartAge.Length; i++) HeartAge[i] = 99.0;
        HeartHead = 0;
        HeartLastIndex = 0;
        HeartHeadX = 0;
        HeartHeadY = HeartBaseY;
        HeartCurrentY = 0;
        HeartPulseCount = 0;
        HeartPeakCount = 0;
        HeartGlow = 0;
        HeartActivity = 0;
        _heartShimmer = default;
        Array.Clear(SpectrumX, 0, SpectrumX.Length);
        Array.Clear(SpectrumV, 0, SpectrumV.Length);
        SpectrumDropletCount = 0;
        BreatheEnvelope = 0;
        BreatheSpring = new Spring1D { X = 0.1, V = 0 };
    }

    public bool Step(
        VisualizerTheme theme,
        VisualizerFrame frame,
        double dtSeconds,
        double width,
        double height,
        VisualizerSurface surface,
        double amplitude,
        double speed)
    {
        if (theme == VisualizerTheme.Off || width < 4 || height < 4)
            return false;

        if (_initializedTheme != theme ||
            _initializedSurface != surface ||
            Math.Abs(_lastWidth - width) > 2.0 ||
            Math.Abs(_lastHeight - height) > 2.0)
        {
            Reset(theme, width, height, surface);
        }

        double rawDt = DesktopCompat.Clamp(DesktopCompat.IsFinite(dtSeconds) ? dtSeconds : 1.0 / 60.0, 0.001, 0.05);
        double spd = DesktopCompat.Clamp(DesktopCompat.IsFinite(speed) ? speed : 1.0, 0.3, 2.0);
        double amp = DesktopCompat.Clamp(DesktopCompat.IsFinite(amplitude) ? amplitude : 1.0, 0.2, 2.0);
        double scaledDt = rawDt * spd;
        double act = DesktopCompat.Clamp(frame.Activity, 0.0, 1.0);
        bool live = frame.HasLocalAudio || act > 0.01;

        _beatCooldown = Math.Max(0, _beatCooldown - rawDt);
        bool onBeat = live && frame.Beat > 0.40f && frame.Beat > _prevBeat + 0.07f && _beatCooldown <= 0;
        if (onBeat) _beatCooldown = 0.24;
        _prevBeat = frame.Beat;

        // Smoothly decelerate ambient phase to complete stillness when paused or remote.
        _time += scaledDt * act;

        bool panel = IsPanel(surface, width, height);
        int substeps = Math.Max(1, (int)Math.Ceiling(scaledDt / 0.025));
        double subDt = scaledDt / substeps;

        for (int s = 0; s < substeps; s++)
        {
            bool stepBeat = s == 0 && onBeat;
            switch (theme)
            {
                case VisualizerTheme.Ocean:
                    StepOcean(frame, subDt, width, height, panel, amp, act, stepBeat);
                    break;
                case VisualizerTheme.Serenity:
                    StepSerenity(frame, subDt, amp, act, stepBeat);
                    break;
                case VisualizerTheme.Sunset:
                    StepSunset(frame, subDt, width, height, amp, act, stepBeat);
                    break;
                case VisualizerTheme.Ripple:
                    StepRipple(frame, subDt, amp, act, stepBeat);
                    break;
                case VisualizerTheme.Heartbeat:
                    StepHeartbeat(frame, subDt, width, height, surface, panel, amp, act, stepBeat);
                    break;
                case VisualizerTheme.Aurora:
                    StepAurora(frame, subDt, width, height, panel, amp, act, stepBeat);
                    break;
                case VisualizerTheme.Spectrum:
                    StepSpectrum(frame, subDt, width, height, panel, amp, act, stepBeat);
                    break;
                case VisualizerTheme.Breathe:
                    StepBreathe(frame, subDt, amp, act);
                    break;
            }
        }

        // Compute smooth fade envelope so pause/remote transitions gently dissolve back to pure Lucent glass.
        double energy = ComputePhysicalEnergy(theme, height);
        double targetFade = frame.HasLocalAudio
            ? 1.0
            : DesktopCompat.Clamp(Math.Max(act, energy * 0.45) / 0.14, 0.0, 1.0);
        double fadeRate = targetFade > FadeEnvelope ? 12.0 : 3.4;
        FadeEnvelope += (targetFade - FadeEnvelope) * (1.0 - Math.Exp(-rawDt * fadeRate));
        if (FadeEnvelope < 0.004 && targetFade <= 0.01)
            FadeEnvelope = 0;

        return !IsSettled(theme, frame, height);
    }

    public bool IsSettled(VisualizerTheme theme, VisualizerFrame frame, double height)
    {
        if (frame.HasLocalAudio || !frame.IsSettled || frame.Activity > 0.002f)
            return false;
        if (FadeEnvelope > 0.004)
            return false;
        return ComputePhysicalEnergy(theme, height) < 0.015;
    }

    /// <summary>
    /// Deterministic warmup helper used by automated snapshot/benchmark tests to ensure every theme
    /// (including impulse-driven Ripple, Ocean bubbles, Sunset plumes, and Heartbeat ECG waves) is visible.
    /// </summary>
    public void SeedForSnapshot(
        VisualizerTheme theme,
        VisualizerFrame frame,
        double width,
        double height,
        VisualizerSurface surface,
        double amplitude,
        double speed)
    {
        if (frame.IsSettled && frame.Activity <= 0.001f)
        {
            Reset(theme, width, height, surface);
            ClearToRest();
            return;
        }

        _rng = 0x51A7F3C1u;
        Reset(theme, width, height, surface);
        bool panel = IsPanel(surface, width, height);
        double amp = DesktopCompat.Clamp(amplitude, 0.2, 2.0);
        double act = DesktopCompat.Clamp(frame.Activity, 0.0, 1.0);

        // Run short physics ticks so springs, ripples, particles, and ECG scanning waves populate cleanly.
        int ticks = theme == VisualizerTheme.Heartbeat ? 54 : 10;
        for (int i = 0; i < ticks; i++)
        {
            _time += (1.0 / 60.0) * speed * act;
            bool beat = theme == VisualizerTheme.Heartbeat
                ? (i == 4 || i == 30)
                : (i == 0 || i == 5);
            switch (theme)
            {
                case VisualizerTheme.Ocean:
                    StepOcean(frame, 1.0 / 60.0, width, height, panel, amp, act, beat);
                    break;
                case VisualizerTheme.Serenity:
                    StepSerenity(frame, 1.0 / 60.0, amp, act, beat);
                    break;
                case VisualizerTheme.Sunset:
                    StepSunset(frame, 1.0 / 60.0, width, height, amp, act, beat);
                    break;
                case VisualizerTheme.Ripple:
                    StepRipple(frame, 1.0 / 60.0, amp, act, beat);
                    break;
                case VisualizerTheme.Heartbeat:
                    StepHeartbeat(frame, 1.0 / 60.0, width, height, surface, panel, amp, act, beat);
                    break;
                case VisualizerTheme.Aurora:
                    StepAurora(frame, 1.0 / 60.0, width, height, panel, amp, act, beat);
                    break;
                case VisualizerTheme.Spectrum:
                    StepSpectrum(frame, 1.0 / 60.0, width, height, panel, amp, act, beat);
                    break;
                case VisualizerTheme.Breathe:
                    StepBreathe(frame, 1.0 / 60.0, amp, act);
                    break;
            }
        }
        FadeEnvelope = DesktopCompat.Clamp(act / 0.14, 0.0, 1.0);
    }

    public static bool IsPanel(VisualizerSurface surface, double width, double height) =>
        surface == VisualizerSurface.MusicPanel || (surface == VisualizerSurface.SettingsPreview && height >= 84 && width < height * 4.2);

    private double ComputePhysicalEnergy(VisualizerTheme theme, double height)
    {
        double h = Math.Max(1.0, height);
        switch (theme)
        {
            case VisualizerTheme.Ocean:
            {
                double maxE = Math.Abs(OceanTilt.X) + Math.Abs(OceanTilt.V) * 0.2 + OceanBubbleCount * 0.05;
                for (int i = 0; i < OceanCount; i++)
                    maxE = Math.Max(maxE, (Math.Abs(OceanY[i]) + Math.Abs(OceanV[i]) * 0.08) / h);
                return maxE;
            }
            case VisualizerTheme.Serenity:
            {
                double maxE = 0;
                for (int i = 0; i < SerenityBlobCount; i++)
                    maxE = Math.Max(maxE, Math.Abs(SerenityBlobs[i].Vx) + Math.Abs(SerenityBlobs[i].Vy) + Math.Abs(SerenityBlobs[i].Swell.X - 1.0));
                return maxE;
            }
            case VisualizerTheme.Sunset:
                return SunsetPlumeCount * 0.06 + Math.Abs(SunsetHorizon.X - 0.26) + Math.Abs(SunsetHorizon.V) * 0.2;
            case VisualizerTheme.Ripple:
            {
                float[] cur = RippleCurrent;
                int count = RippleW * RippleH;
                double maxE = RippleGlowAlpha;
                for (int i = 0; i < count; i += 4)
                    maxE = Math.Max(maxE, Math.Abs(cur[i]) * 0.25);
                return maxE;
            }
            case VisualizerTheme.Heartbeat:
            {
                double maxE = HeartGlow + HeartPulseCount * 0.15 + HeartPeakCount * 0.08
                    + Math.Abs(_heartShimmer.X) + Math.Abs(HeartCurrentY) * 0.5;
                double trailDur = HeartTrailDuration;
                if (trailDur > 0.01)
                {
                    for (int i = 0; i < HeartSampleCount; i += 4)
                    {
                        double age = HeartAge[i];
                        if (age < trailDur)
                        {
                            double f = 1.0 - age / trailDur;
                            maxE = Math.Max(maxE, f * f);
                        }
                    }
                }
                return maxE;
            }
            case VisualizerTheme.Aurora:
            {
                double maxE = 0;
                for (int i = 0; i < AuroraRibbonCount; i++)
                    maxE = Math.Max(maxE, Math.Abs(AuroraRibbons[i].Energy.X - 0.25) + Math.Abs(AuroraRibbons[i].HeightKick.X - 1.0));
                return maxE;
            }
            case VisualizerTheme.Spectrum:
            {
                double maxE = SpectrumDropletCount * 0.08;
                for (int i = 0; i < SpectrumCount; i++)
                    maxE = Math.Max(maxE, SpectrumX[i] + Math.Abs(SpectrumV[i]) * 0.1);
                return maxE;
            }
            case VisualizerTheme.Breathe:
                return BreatheEnvelope + Math.Max(0, BreatheSpring.X - 0.11);
            default:
                return 0;
        }
    }

    // =========================================================================
    // 1. 潮汐 Ocean — spring-coupled liquid surface + tilt + rising bubbles
    // =========================================================================

    private void InitOcean(double w, double h, bool panel)
    {
        OceanCount = DesktopCompat.Clamp((int)Math.Round(w / 7.0), 24, MaxOceanNodes);
        Array.Clear(OceanY, 0, OceanCount);
        Array.Clear(OceanV, 0, OceanCount);
        OceanTilt = default;
        OceanLevel = new Spring1D { X = panel ? 0.30 : 0.46, V = 0 };
        _oceanDir = 1;
        OceanBubbleCount = 0;
        double by = h * (1.0 - OceanLevel.X);
        for (int i = 0; i < OceanCount; i++)
        {
            double x = (double)i / (OceanCount - 1) * w;
            OceanFront[i] = new Vec2(x, by);
            OceanBack[i] = new Vec2(x, by + h * 0.09);
        }
    }

    private void StepOcean(VisualizerFrame frame, double dt, double w, double h, bool panel, double amp, double act, bool onBeat)
    {
        int n = OceanCount;
        double rms = DesktopCompat.Clamp((frame.Bass * 0.45 + frame.Mid * 0.35 + frame.Treble * 0.20) * 1.15, 0, 1.2);
        OceanLevel.Step((panel ? 0.30 : 0.46) + 0.17 * DesktopCompat.Clamp(rms * amp, 0, 1.4), 9.0, 3.0, dt);
        OceanTilt.Step(0.22 * Noise(_time * 0.33, 1.3) * act, 5.0, 1.05 + 2.6 * (1.0 - act), dt);

        if (onBeat)
        {
            OceanTilt.V += _oceanDir * (0.45 + 0.7 * frame.Bass) * amp;
            _oceanDir = -_oceanDir;

            double j = NextDouble() * n;
            double imp = h * (panel ? 0.8 : 1.6) * (0.6 + frame.Bass) * amp;
            double sigma = n * 0.07;
            for (int i = 0; i < n; i++)
            {
                double d = (i - j) / sigma;
                OceanV[i] -= imp * Math.Exp(-d * d);
            }

            int nb = 1 + (int)(frame.Bass * 3.0 * amp);
            for (int k = 0; k < nb && OceanBubbleCount < MaxOceanBubbles; k++)
            {
                OceanBubbles[OceanBubbleCount++] = new OceanBubble
                {
                    X = NextDouble() * w,
                    Y = h + 3.0,
                    R = (0.7 + NextDouble() * 1.6) * (panel ? 1.7 : 1.0),
                    Vy = -(10.0 + NextDouble() * 16.0) * (panel ? 2.4 : 1.0),
                    Phase = NextDouble() * Tau
                };
            }
        }

        double cn = (n / 0.9) * (n / 0.9);
        const double K = 30.0;
        double cWave = 2.2 + 2.8 * (1.0 - act);
        int steps = Math.Max(1, (int)Math.Ceiling(dt / 0.005));
        double sd = dt / steps;
        double drv = frame.Mid * amp * h * 2.5;
        double limit = h * 0.45;

        for (int st = 0; st < steps; st++)
        {
            for (int i = 0; i < n; i++)
            {
                double l = i > 0 ? OceanY[i - 1] : OceanY[i];
                double r = i < n - 1 ? OceanY[i + 1] : OceanY[i];
                OceanV[i] += (cn * (l + r - 2.0 * OceanY[i]) - K * OceanY[i] - cWave * OceanV[i] + drv * Math.Sin(_time * 2.6 + i * 0.45)) * sd;
            }
            for (int i = 0; i < n; i++)
            {
                double ny = OceanY[i] + OceanV[i] * sd;
                OceanY[i] = DesktopCompat.Clamp(ny, -limit, limit);
            }
        }

        double by = h * (1.0 - OceanLevel.X);
        double tiltF = panel ? 0.5 : 0.9;
        double waveScale = 0.25 + 0.75 * act;
        for (int i = 0; i < n; i++)
        {
            double u = (double)i / (n - 1);
            double x = u * w;
            OceanFront[i] = new Vec2(x, by + OceanTilt.X * (u - 0.5) * h * tiltF + OceanY[i] + Math.Sin(_time * 1.2 + u * 5.5) * h * 0.025 * waveScale);
            OceanBack[i] = new Vec2(x, by + h * 0.09 - OceanTilt.X * (u - 0.5) * h * 0.4 + OceanY[n - 1 - i] * 0.6 + Math.Sin(_time * 0.9 + u * 4.0 + 2.0) * h * 0.04 * waveScale);
        }

        for (int k = OceanBubbleCount - 1; k >= 0; k--)
        {
            ref var b = ref OceanBubbles[k];
            b.Y += b.Vy * dt;
            b.X += Math.Sin(_time * 2.0 + b.Phase) * 6.0 * dt;
            int idx = DesktopCompat.Clamp((int)Math.Round(b.X / w * (n - 1)), 0, n - 1);
            if (b.Y < OceanFront[idx].Y + b.R)
            {
                OceanBubbles[k] = OceanBubbles[--OceanBubbleCount];
            }
        }
    }

    // =========================================================================
    // 2. 静谧 Serenity — slow drifting frosted colour blobs + dust motes
    // =========================================================================

    private static readonly int[] SerenityBands = [2, 9, 15, 21, 27, 5];

    private void InitSerenity(bool panel)
    {
        SerenityBlobCount = panel ? 6 : 5;
        for (int i = 0; i < SerenityBlobCount; i++)
        {
            SerenityBlobs[i] = new SerenityBlob
            {
                X = NextDouble(),
                Y = NextDouble(),
                Vx = 0,
                Vy = 0,
                Seed = i * 2.7 + NextDouble() * 3.0,
                Swell = new Spring1D { X = 1.0, V = 0 },
                Band = SerenityBands[i]
            };
        }
        for (int i = 0; i < MaxSerenityMotes; i++)
        {
            SerenityMotes[i] = new SerenityMote
            {
                X = NextDouble(),
                Y = NextDouble(),
                Seed = NextDouble() * 20.0,
                R = 0.5 + NextDouble() * 0.9
            };
        }
    }

    private void StepSerenity(VisualizerFrame frame, double dt, double amp, double act, bool onBeat)
    {
        double rms = DesktopCompat.Clamp((frame.Bass * 0.45 + frame.Mid * 0.35 + frame.Treble * 0.20) * 1.15, 0, 1.2);
        double damp = 1.15 + 2.8 * (1.0 - act);
        double pull = 0.9 * act;
        for (int i = 0; i < SerenityBlobCount; i++)
        {
            ref var b = ref SerenityBlobs[i];
            double tx = 0.5 + 0.48 * Noise(_time * 0.11, b.Seed);
            double ty = 0.5 + 0.42 * Noise(_time * 0.09, b.Seed + 4.0);
            b.Vx += ((tx - b.X) * pull - b.Vx * damp) * dt;
            b.Vy += ((ty - b.Y) * pull - b.Vy * damp) * dt;
            b.X += b.Vx * dt;
            b.Y += b.Vy * dt;
            if (onBeat)
                b.Swell.V += 0.55 * amp * (0.4 + NextDouble() * 0.6);
            b.Swell.Step(1.0 + 0.24 * frame.Bands[b.Band] * amp + 0.10 * rms * amp, 8.0, 3.4, dt);
        }
    }

    // =========================================================================
    // 3. 暮光 Sunset — breathing warm horizon + rising diffusing dye plumes
    // =========================================================================

    private void InitSunset(double h)
    {
        SunsetHorizon = new Spring1D { X = 0.30, V = 0 };
        SunsetHorizonY = h * 0.70;
        SunsetPlumeCount = 0;
        _sunsetAccum = 0;
    }

    private void SpawnSunsetPlume(double w, double h, bool burst)
    {
        if (SunsetPlumeCount >= MaxSunsetPlumes) return;
        SunsetPlumes[SunsetPlumeCount++] = new SunsetPlume
        {
            X = NextDouble() * w,
            Y = h * 1.05,
            Vx = 0,
            Vy = -h * (0.22 + 0.35 * NextDouble()) * (burst ? 1.4 : 1.0),
            R0 = h * (0.22 + 0.20 * NextDouble()),
            Life = 0,
            Duration = 2.8 + NextDouble() * 2.4,
            Seed = NextDouble() * 10.0,
            Burst = burst
        };
    }

    private void StepSunset(VisualizerFrame frame, double dt, double w, double h, double amp, double act, bool onBeat)
    {
        SunsetHorizon.Step(0.26 + 0.36 * DesktopCompat.Clamp(frame.Bass * amp, 0, 1.3), 16.0, 3.6, dt);
        SunsetHorizonY = h * (1.0 - SunsetHorizon.X);

        _sunsetAccum += dt * (1.2 + 10.0 * frame.Mid * amp) * act;
        while (_sunsetAccum >= 1.0)
        {
            _sunsetAccum -= 1.0;
            SpawnSunsetPlume(w, h, false);
        }
        if (onBeat)
        {
            for (int i = 0; i < 3; i++)
                SpawnSunsetPlume(w, h, true);
        }

        double vxDecay = Math.Pow(0.985, dt * 60.0);
        for (int i = SunsetPlumeCount - 1; i >= 0; i--)
        {
            ref var p = ref SunsetPlumes[i];
            p.Life += dt / p.Duration;
            p.Vx += Noise(p.Y * 0.03 + _time * 0.6, p.Seed) * w * 0.05 * dt;
            p.Vx *= vxDecay;
            p.X += p.Vx * dt;
            p.Y += p.Vy * dt * (1.0 - p.Life * 0.6);
            if (p.Life >= 1.0)
                SunsetPlumes[i] = SunsetPlumes[--SunsetPlumeCount];
        }
    }

    // =========================================================================
    // 4. 水纹 Ripple — real 2D wave-equation heightfield rendered as refraction
    // =========================================================================

    private void InitRipple(double w, double h)
    {
        RippleW = DesktopCompat.Clamp((int)Math.Round(w / 3.2), 40, MaxRippleWidth);
        RippleH = DesktopCompat.Clamp((int)Math.Round(RippleW * h / Math.Max(1.0, w)), 12, MaxRippleHeight);
        Array.Clear(RippleA, 0, RippleW * RippleH);
        Array.Clear(RippleB, 0, RippleW * RippleH);
        _rippleSwap = false;
        _rippleAccum = 0;
        _rippleAmbient = 0;
        RippleGlowX = 0.5;
        RippleGlowY = 0.5;
        RippleGlowAlpha = 0;
    }

    public void DropRipple(double nx, double ny, int radius, float amplitude)
    {
        int gw = RippleW;
        int gh = RippleH;
        if (gw < 4 || gh < 4) return;
        float[] cur = RippleCurrent;
        int cx = (int)(nx * (gw - 2) + 1);
        int cy = (int)(ny * (gh - 2) + 1);
        float r2Plus = radius * radius + 1f;
        for (int dy = -radius; dy <= radius; dy++)
        {
            int y = cy + dy;
            if (y < 1 || y > gh - 2) continue;
            int row = y * gw;
            for (int dx = -radius; dx <= radius; dx++)
            {
                int x = cx + dx;
                if (x < 1 || x > gw - 2) continue;
                int d2 = dx * dx + dy * dy;
                if (d2 <= radius * radius)
                    cur[row + x] += amplitude * (1f - d2 / r2Plus);
            }
        }
    }

    private void StepRipple(VisualizerFrame frame, double dt, double amp, double act, bool onBeat)
    {
        if (onBeat)
        {
            double x = 0.1 + NextDouble() * 0.8;
            double y = 0.2 + NextDouble() * 0.6;
            DropRipple(x, y, 2 + (int)(frame.Bass * 2f), (float)((3.0 + 3.0 * frame.Bass) * amp));
            RippleGlowX = x;
            RippleGlowY = y;
            RippleGlowAlpha = 1.0;
        }
        if (act > 0.05 && NextDouble() < frame.Treble * amp * dt * 9.0)
            DropRipple(NextDouble(), NextDouble(), 1, (float)(1.3 * amp));

        _rippleAmbient += dt * act;
        if (_rippleAmbient > 1.7)
        {
            _rippleAmbient = 0;
            DropRipple(NextDouble(), NextDouble(), 2, (float)(1.4 * act * amp));
        }

        RippleGlowAlpha *= Math.Exp(-dt * 2.2);

        _rippleAccum += dt * 60.0;
        int gw = RippleW;
        int gh = RippleH;
        int steps = 0;
        float waveDamp = 0.976f - 0.018f * (1f - (float)act);
        while (_rippleAccum >= 1.0 && steps < 3)
        {
            _rippleAccum -= 1.0;
            steps++;
            float[] cur = RippleCurrent;
            float[] prv = RipplePrevious;
            for (int y = 1; y < gh - 1; y++)
            {
                int idx = y * gw + 1;
                for (int x = 1; x < gw - 1; x++, idx++)
                {
                    prv[idx] = ((cur[idx - 1] + cur[idx + 1] + cur[idx - gw] + cur[idx + gw]) * 0.5f - prv[idx]) * waveDamp;
                }
            }
            _rippleSwap = !_rippleSwap;
        }
        if (_rippleAccum > 3.0) _rippleAccum = 0;
    }

    /// <summary>
    /// Renders the 2D wave-equation heightfield into premultiplied Pbgra32 pixels as smooth specular
    /// light refraction (no stroked circles). Buffer length must be >= RippleW * RippleH * 4.
    /// </summary>
    public void RenderRipplePixelsPbgra32(byte[] pixels, VisualizerPalette palette, double opacity, double whiteScale)
    {
        int gw = RippleW;
        int gh = RippleH;
        if (gw < 4 || gh < 4 || pixels.Length < gw * gh * 4) return;

        float[] cur = RippleCurrent;
        double paR = palette.Primary.R, paG = palette.Primary.G, paB = palette.Primary.B;
        double pbR = palette.Secondary.R, pbG = palette.Secondary.G, pbB = palette.Secondary.B;
        bool lt = palette.IsLightSurface;
        double baseA = lt ? 0.06 : 0.03;
        double t = _time;
        double invW = 1.0 / gw;
        double invH = 1.0 / gh;

        for (int y = 0; y < gh; y++)
        {
            int row = y * gw;
            double ny = y * invH * 2.0 + t * 0.3;
            bool yInterior = y > 0 && y < gh - 1;
            for (int x = 0; x < gw; x++)
            {
                int i = row + x;
                double dx = (x > 0 && x < gw - 1) ? cur[i + 1] - cur[i - 1] : 0;
                double dy = yInterior ? cur[i + gw] - cur[i - gw] : 0;
                double sh = DesktopCompat.Clamp((dx * 0.8 + dy) * 0.32, -1.0, 1.0);
                double sl = Math.Min(1.0, Math.Abs(dx) + Math.Abs(dy));

                double m = 0.5 + 0.5 * Math.Sin(x * invW * 3.0 + ny);
                double r = paR + (pbR - paR) * m;
                double g = paG + (pbG - paG) * m;
                double b = paB + (pbB - paB) * m;

                if (sh > 0)
                {
                    double k = sh * 0.85 * whiteScale;
                    r += (255.0 - r) * k;
                    g += (255.0 - g) * k;
                    b += (255.0 - b) * k;
                }
                else
                {
                    double k = 1.0 + sh * 0.6;
                    r *= k;
                    g *= k;
                    b *= k;
                }

                double a = Math.Min(0.85, baseA + Math.Abs(sh) * 1.5 + sl * 0.35) * opacity;
                int o = i * 4;
                // Pbgra32 requires premultiplied channels.
                pixels[o] = (byte)DesktopCompat.Clamp((int)(b * a), 0, 255);
                pixels[o + 1] = (byte)DesktopCompat.Clamp((int)(g * a), 0, 255);
                pixels[o + 2] = (byte)DesktopCompat.Clamp((int)(r * a), 0, 255);
                pixels[o + 3] = (byte)DesktopCompat.Clamp((int)(a * 255.0), 0, 255);
            }
        }
    }

    // =========================================================================
    // 5. 脉动 Heartbeat — liquid-glass scanning ECG with P-QRS-T waves & afterglow
    // =========================================================================

    public static double EvaluateEcg(double u)
    {
        return 0.15 * Gauss(u, 0.15, 0.068)
             - 0.16 * Gauss(u, 0.28, 0.036)
             + 0.98 * Gauss(u, 0.36, 0.045)
             - 0.31 * Gauss(u, 0.445, 0.040)
             + 0.24 * Gauss(u, 0.68, 0.105);
    }

    private static double Gauss(double u, double center, double width)
    {
        double d = (u - center) / width;
        return Math.Exp(-d * d);
    }

    private void InitHeartbeat(double w, double h, VisualizerSurface surface, bool panel)
    {
        HeartSampleCount = DesktopCompat.Clamp((int)Math.Round(w / 1.8), 110, MaxHeartbeatSamples);
        Array.Clear(HeartY, 0, HeartSampleCount);
        Array.Clear(HeartStrength, 0, HeartSampleCount);
        for (int i = 0; i < HeartSampleCount; i++) HeartAge[i] = 99.0;
        HeartHead = 0;
        HeartLastIndex = 0;
        _heartShimmer = default;
        HeartPulseCount = 0;
        HeartPeakCount = 0;
        HeartGlow = 0;
        HeartCurrentY = 0;
        HeartActivity = 0;
        HeartSweepSeconds = w < 260 ? 1.85 : 2.25;
        ComputeHeartbeatGeometry(h, surface, panel);
        HeartHeadX = 0;
        HeartHeadY = HeartBaseY;
    }

    private void ComputeHeartbeatGeometry(double h, VisualizerSurface surface, bool panel)
    {
        bool lyrics = surface == VisualizerSurface.FloatingLyrics;
        HeartBaseY = h * (panel ? 0.58 : (lyrics ? 0.61 : 0.60));
        HeartMaxH = h * (panel ? 0.28 : (lyrics ? 0.36 : 0.38));
    }

    public Vec2 SampleHeartbeatPoint(int idx, double w)
    {
        int n = HeartSampleCount;
        double trailDur = HeartTrailDuration;
        int p = (idx - 1 + n) % n;
        int nx = (idx + 1) % n;
        double yC = HeartY[idx];
        double yL = (idx > 0 && HeartAge[p] < trailDur) ? HeartY[p] : yC;
        double yR = (idx < n - 1 && HeartAge[nx] < trailDur) ? HeartY[nx] : yC;
        double ys = yL * 0.22 + yC * 0.56 + yR * 0.22;
        return new Vec2((double)idx / n * w, HeartBaseY - ys * HeartMaxH);
    }

    private void StepHeartbeat(VisualizerFrame frame, double dt, double w, double h, VisualizerSurface surface, bool panel, double amp, double act, bool onBeat)
    {
        int n = HeartSampleCount;
        if (n < 4) return;
        ComputeHeartbeatGeometry(h, surface, panel);
        HeartActivity = act;

        if (onBeat)
        {
            double pulseAmp = DesktopCompat.Clamp((0.55 + 0.62 * frame.Bass) * amp, 0.35, 1.25);
            if (HeartPulseCount >= MaxHeartbeatPulses)
            {
                for (int i = 1; i < HeartPulseCount; i++) HeartPulses[i - 1] = HeartPulses[i];
                HeartPulseCount--;
            }
            HeartPulses[HeartPulseCount++] = new HeartbeatEcgPulse
            {
                Time = 0,
                Duration = 0.58,
                Amplitude = pulseAmp,
                Peaked = false
            };
            HeartGlow = 1.0;
        }

        double shimmerTarget = (0.032 * Noise(_time * 2.4, 1.7) * frame.Mid + 0.020 * Math.Sin(_time * 4.5) * frame.Treble) * amp * act;
        _heartShimmer.Step(shimmerTarget, 72.0, 13.0, dt);

        double trailDur = HeartTrailDuration;
        double ageRate = 0.62 + 0.38 * act;
        for (int i = 0; i < n; i++)
        {
            if (HeartAge[i] < 90.0) HeartAge[i] += dt * ageRate;
        }

        double adv = (n / HeartSweepSeconds) * dt * act;
        int sub = Math.Max(1, Math.Max((int)Math.Ceiling(adv), HeartPulseCount > 0 ? 3 : 1));
        double sdt = dt / sub;
        double peakNow = 0;
        double val = HeartCurrentY;
        double filterAlpha = 1.0 - Math.Exp(-sdt * 95.0);

        for (int k = 0; k < sub; k++)
        {
            double ecgSum = 0;
            for (int i = HeartPulseCount - 1; i >= 0; i--)
            {
                ref var p = ref HeartPulses[i];
                p.Time += sdt;
                double u = p.Time / p.Duration;
                if (u >= 1.0)
                {
                    HeartPulses[i] = HeartPulses[--HeartPulseCount];
                    continue;
                }
                ecgSum += EvaluateEcg(u) * p.Amplitude;
                if (!p.Peaked && u >= 0.36)
                {
                    p.Peaked = true;
                    if (p.Amplitude > peakNow) peakNow = p.Amplitude;
                }
            }

            double rawVal = DesktopCompat.Clamp(ecgSum + _heartShimmer.X, -0.48, 1.08);
            val += (rawVal - val) * filterAlpha;

            if (act > 0.01)
            {
                HeartHead = (HeartHead + adv / sub) % n;
                int idx = (int)Math.Floor(HeartHead) % n;
                if (idx < 0) idx += n;
                HeartY[idx] = val;
                HeartAge[idx] = 0;
                HeartStrength[idx] = DesktopCompat.Clamp(Math.Abs(val) * 1.1 + frame.Beat * 0.3, 0.0, 1.2);
                HeartLastIndex = idx;
            }
        }

        HeartCurrentY = val;
        HeartHeadX = (HeartHead / n) * w;
        HeartHeadY = HeartBaseY - val * HeartMaxH;

        if (peakNow > 0 && act > 0.05)
        {
            if (HeartPeakCount >= MaxHeartbeatPeaks)
            {
                for (int i = 1; i < HeartPeakCount; i++) HeartPeaks[i - 1] = HeartPeaks[i];
                HeartPeakCount--;
            }
            HeartPeaks[HeartPeakCount++] = new HeartbeatEcgPeak
            {
                X = HeartHeadX,
                Y = HeartBaseY - peakNow * HeartMaxH * 0.68,
                Life = 0,
                Duration = Math.Max(0.25, trailDur * 0.82),
                Strength = peakNow
            };
        }

        for (int i = HeartPeakCount - 1; i >= 0; i--)
        {
            HeartPeaks[i].Life += dt / HeartPeaks[i].Duration;
            if (HeartPeaks[i].Life >= 1.0)
                HeartPeaks[i] = HeartPeaks[--HeartPeakCount];
        }

        HeartGlow *= Math.Exp(-dt * 4.2);
    }

    // =========================================================================
    // 6. 极光 Aurora — 3 layered flow-field translucent curtains + rays
    // =========================================================================

    private void InitAurora(double w, double h, bool panel)
    {
        AuroraPhase = NextDouble() * 10.0;
        for (int i = 0; i < AuroraRibbonCount; i++)
        {
            ref var r = ref AuroraRibbons[i];
            r.Seed = i * 2.1 + 0.5;
            r.Energy = new Spring1D { X = 0.30, V = 0 };
            r.HeightKick = new Spring1D { X = 1.0, V = 0 };
            UpdateAuroraPoints(ref r, i, w, h, panel);
        }
    }

    private void StepAurora(VisualizerFrame frame, double dt, double w, double h, bool panel, double amp, double act, bool onBeat)
    {
        AuroraPhase += dt * (0.35 + 0.9 * frame.Mid * amp) * act;
        for (int i = 0; i < AuroraRibbonCount; i++)
        {
            ref var r = ref AuroraRibbons[i];
            double bandEnergy = i == 0 ? frame.Bass : (i == 1 ? frame.Mid : frame.Treble);
            r.Energy.Step(0.25 + 0.9 * bandEnergy * amp, 7.0, 3.0, dt);
            if (onBeat)
                r.HeightKick.V += 1.6 * amp * (i == 0 ? 1.0 : 0.5);
            r.HeightKick.Step(1.0, 12.0, 2.6, dt);
            UpdateAuroraPoints(ref r, i, w, h, panel);
        }
    }

    private void UpdateAuroraPoints(ref AuroraRibbon r, int index, double w, double h, bool panel)
    {
        double baseRatio = panel ? 0.28 + 0.16 * index : 0.42 + 0.10 * index;
        for (int j = 0; j <= AuroraCols; j++)
        {
            double u = (double)j / AuroraCols;
            double x = u * w;
            double y = h * baseRatio
                     + h * 0.16 * Math.Sin(u * 3.3 + AuroraPhase * 0.9 + r.Seed)
                     + h * 0.09 * Noise(u * 4.2 + AuroraPhase * 0.6, r.Seed * 3.0);
            double th = h * (0.16 + 0.28 * r.Energy.X) * r.HeightKick.X
                      * (0.55 + 0.45 * Math.Sin(u * 6.1 + AuroraPhase * 1.3 + r.Seed * 2.0));
            r.Top[j] = new Vec2(x, y - th);
            r.Bot[AuroraCols - j] = new Vec2(x, y + th * 0.35);
        }
    }

    // =========================================================================
    // 7. 频谱 Spectrum — elastic liquid silhouette + flinging & merging droplets
    // =========================================================================

    private void InitSpectrum(double w, double h, bool panel)
    {
        SpectrumCount = DesktopCompat.Clamp((int)Math.Round(w / 11.0), 14, MaxSpectrumCols);
        Array.Clear(SpectrumX, 0, SpectrumCount);
        Array.Clear(SpectrumV, 0, SpectrumCount);
        SpectrumDropletCount = 0;
        ComputeSpectrumGeometry(h, panel);
        BuildSpectrumContours(w);
    }

    private void ComputeSpectrumGeometry(double h, bool panel)
    {
        if (panel)
        {
            SpectrumBaseY = h - 10.0;
            SpectrumHeight = h * 0.42;
            SpectrumMirrored = false;
        }
        else
        {
            SpectrumBaseY = h * 0.5;
            SpectrumHeight = h * 0.40;
            SpectrumMirrored = true;
        }
    }

    private void StepSpectrum(VisualizerFrame frame, double dt, double w, double h, bool panel, double amp, double act, bool _)
    {
        ComputeSpectrumGeometry(h, panel);
        int m = SpectrumCount;
        double hm = (m - 1) * 0.5;

        for (int i = 0; i < m; i++)
        {
            int bi = Math.Min(VisualizerFrame.BandCount - 1, (int)(Math.Abs(i - hm) / Math.Max(1.0, hm) * 27.0));
            double tg = Math.Min(1.15, frame.Bands[bi] * amp * 1.05) + 0.03 * act + 0.02 * Math.Sin(_time * 1.5 + i * 0.7) * act;
            double l = i > 0 ? SpectrumX[i - 1] : SpectrumX[i];
            double r = i < m - 1 ? SpectrumX[i + 1] : SpectrumX[i];
            SpectrumV[i] += (120.0 * (tg - SpectrumX[i]) + 40.0 * (l + r - 2.0 * SpectrumX[i]) - 10.0 * SpectrumV[i]) * dt;
        }

        double baseY = SpectrumBaseY;
        double H = SpectrumHeight;
        bool mir = SpectrumMirrored;

        for (int i = 0; i < m; i++)
        {
            SpectrumX[i] += SpectrumV[i] * dt;
            if (SpectrumX[i] < 0)
            {
                SpectrumX[i] = 0;
                SpectrumV[i] *= -0.3;
            }
            if (SpectrumV[i] > 2.6 && SpectrumX[i] > 0.4 && NextDouble() < 0.22 && SpectrumDropletCount < MaxSpectrumDroplets)
            {
                double px = (i + 0.5) / m * w;
                double rad = Math.Max(1.0, H * 0.06) * (0.7 + NextDouble() * 0.7);
                SpectrumDroplets[SpectrumDropletCount++] = new SpectrumDroplet
                {
                    X = px,
                    Y = baseY - H * SpectrumX[i],
                    Vy = -SpectrumV[i] * H * 0.45,
                    Vx = (NextDouble() - 0.5) * w * 0.03,
                    R = rad,
                    Sign = -1
                };
                if (mir && NextDouble() < 0.5 && SpectrumDropletCount < MaxSpectrumDroplets)
                {
                    SpectrumDroplets[SpectrumDropletCount++] = new SpectrumDroplet
                    {
                        X = px,
                        Y = baseY + H * SpectrumX[i] * 0.85,
                        Vy = SpectrumV[i] * H * 0.40,
                        Vx = (NextDouble() - 0.5) * w * 0.03,
                        R = rad,
                        Sign = 1
                    };
                }
            }
        }

        double gravity = H * 7.0;
        for (int k = SpectrumDropletCount - 1; k >= 0; k--)
        {
            ref var d = ref SpectrumDroplets[k];
            d.Vy += (d.Sign < 0 ? gravity : -gravity) * dt;
            d.X += d.Vx * dt;
            d.Y += d.Vy * dt;
            int ci = DesktopCompat.Clamp((int)Math.Round(d.X / w * m - 0.5), 0, m - 1);
            double sy = d.Sign < 0 ? baseY - H * SpectrumX[ci] : baseY + H * SpectrumX[ci] * 0.85;
            if ((d.Sign < 0 && d.Vy > 0 && d.Y > sy) || (d.Sign > 0 && d.Vy < 0 && d.Y < sy))
            {
                SpectrumV[ci] += 0.6;
                SpectrumDroplets[k] = SpectrumDroplets[--SpectrumDropletCount];
            }
        }

        BuildSpectrumContours(w);
    }

    private void BuildSpectrumContours(double w)
    {
        int m = SpectrumCount;
        double baseY = SpectrumBaseY;
        double H = SpectrumHeight;
        SpectrumTop[0] = new Vec2(0, baseY - H * SpectrumX[0] * 0.6);
        SpectrumTop[m + 1] = new Vec2(w, baseY - H * SpectrumX[m - 1] * 0.6);
        SpectrumBot[0] = new Vec2(w, baseY + H * SpectrumX[m - 1] * 0.5);
        SpectrumBot[m + 1] = new Vec2(0, baseY + H * SpectrumX[0] * 0.5);
        for (int i = 0; i < m; i++)
        {
            double px = (i + 0.5) / m * w;
            SpectrumTop[i + 1] = new Vec2(px, baseY - H * SpectrumX[i]);
            SpectrumBot[m - i] = new Vec2(px, baseY + H * SpectrumX[i] * 0.85);
        }
    }

    // =========================================================================
    // 8. 呼吸 Breathe — long asymmetric RMS envelope + orbiting inner glow
    // =========================================================================

    private void InitBreathe()
    {
        BreatheEnvelope = 0;
        BreatheSpring = new Spring1D { X = 0.15, V = 0 };
        BreatheOrbit = NextDouble() * 6.0;
    }

    private void StepBreathe(VisualizerFrame frame, double dt, double amp, double act)
    {
        double rms = DesktopCompat.Clamp((frame.Bass * 0.45 + frame.Mid * 0.35 + frame.Treble * 0.20) * 1.15, 0, 1.2);
        double tg = rms * amp;
        double releaseRate = 0.45 + 1.05 * (1.0 - act);
        double rate = tg > BreatheEnvelope ? 1.6 : releaseRate;
        BreatheEnvelope += (tg - BreatheEnvelope) * (1.0 - Math.Exp(-dt * rate));
        BreatheSpring.Step(0.10 + 0.90 * DesktopCompat.Clamp(BreatheEnvelope * 1.4, 0, 1.1) + 0.05 * frame.Beat, 3.2, 2.0 + 1.2 * (1.0 - act), dt);
        BreatheOrbit += dt * 0.25 * act;
    }
}
