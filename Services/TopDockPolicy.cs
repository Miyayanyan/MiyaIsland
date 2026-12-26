namespace MiyaIsland.Services;

public readonly record struct TopDockGeometry(
    double BodyWidth,
    double Height,
    double EarRadius,
    double BottomRadius)
{
    public double TotalWidth => BodyWidth + EarRadius * 2.0;
    public double BodyLeft => EarRadius;
    public double BodyRight => EarRadius + BodyWidth;
}

public readonly record struct TopDockDragResult(
    double CenterX,
    double IslandTop,
    bool Docked,
    bool IsTethered,
    bool NearSnapZone,
    bool JustDetached,
    double PullAmount);

/// <summary>
/// Pure-C# policy & geometry calculator for top-center magnetic notch docking
/// and liquid drag tether physics. Shared by WPF and Core unit tests.
/// </summary>
public static class TopDockPolicy
{
    public const double MinDockWidth = 116;
    public const double MaxDockWidth = 430;
    public const double MinDockHeight = 26;
    public const double MaxDockHeight = 44;
    public const double MinShoulderRadius = 0;
    public const double MaxShoulderRadius = 22;

    public const double DetachPullThreshold = 52;
    public const double SnapTopThreshold = 28;

    public static double ClampWidth(double value) =>
        DesktopCompat.Clamp(DesktopCompat.IsFinite(value) ? value : 228, MinDockWidth, MaxDockWidth);

    public static double ClampHeight(double value) =>
        DesktopCompat.Clamp(DesktopCompat.IsFinite(value) ? value : 34, MinDockHeight, MaxDockHeight);

    public static double ClampShoulder(double value) =>
        DesktopCompat.Clamp(DesktopCompat.IsFinite(value) ? value : 14, MinShoulderRadius, MaxShoulderRadius);

    /// <summary>
    /// Computes clamped concave-shoulder notch dimensions for a given island body size.
    /// </summary>
    public static TopDockGeometry ComputeGeometry(double bodyWidth, double height, double desiredEar, double bottomRadius, double dockFactor = 1.0)
    {
        double w = Math.Max(32, bodyWidth);
        double h = Math.Max(24, height);
        double df = DesktopCompat.Clamp(dockFactor, 0, 1);
        double ear = DesktopCompat.Clamp(desiredEar, MinShoulderRadius, MaxShoulderRadius) * df;
        ear = Math.Min(ear, h * 0.48);
        double rb = DesktopCompat.Clamp(bottomRadius, 4, Math.Min(h * 0.5, w * 0.5));
        return new TopDockGeometry(w, h, ear, rb);
    }

    /// <summary>
    /// Evaluates live pointer dragging for both top-docked liquid-tether pulling
    /// and free-floating magnetic top-center snap capture.
    /// </summary>
    public static TopDockDragResult EvaluateDrag(
        double rawCenterX,
        double rawIslandTop,
        WorkArea area,
        bool altPressed,
        bool wasDocked,
        double pullDownDelta,
        bool liquidDragEnabled,
        bool allowTopDockSnap = true)
    {
        if (altPressed)
            return new TopDockDragResult(rawCenterX, rawIslandTop, Docked: false, IsTethered: false, NearSnapZone: false, JustDetached: false, PullAmount: 0);

        if (wasDocked && liquidDragEnabled)
        {
            double pull = Math.Max(0, pullDownDelta);
            if (pull < DetachPullThreshold)
            {
                double cx = area.Center + (rawCenterX - area.Center) * 0.22;
                double top = area.Top + pull * 0.34;
                return new TopDockDragResult(cx, top, Docked: true, IsTethered: pull > 1.5, NearSnapZone: true, JustDetached: false, PullAmount: pull);
            }

            // Crossed liquid tension threshold -> pop cleanly off the top edge.
            return new TopDockDragResult(rawCenterX, Math.Max(area.Top + 14, rawIslandTop), Docked: false, IsTethered: false, NearSnapZone: false, JustDetached: true, PullAmount: 0);
        }

        if (!allowTopDockSnap)
            return new TopDockDragResult(rawCenterX, rawIslandTop, Docked: false, IsTethered: false, NearSnapZone: false, JustDetached: false, PullAmount: 0);

        double horizontalBand = Math.Max(110, area.Width * 0.14);
        bool nearTop = rawIslandTop <= area.Top + SnapTopThreshold && Math.Abs(rawCenterX - area.Center) <= horizontalBand;
        if (nearTop)
        {
            double cx = rawCenterX + (area.Center - rawCenterX) * 0.52;
            double top = rawIslandTop + (area.Top - rawIslandTop) * 0.58;
            return new TopDockDragResult(cx, top, Docked: true, IsTethered: false, NearSnapZone: true, JustDetached: false, PullAmount: 0);
        }

        return new TopDockDragResult(rawCenterX, rawIslandTop, Docked: false, IsTethered: false, NearSnapZone: false, JustDetached: false, PullAmount: 0);
    }

    /// <summary>
    /// Returns the content density tier for a collapsed top-docked notch width:
    /// 0 = mini/short (cover/dot + mini eq), 1 = standard (+ title), 2 = wide (+ clock).
    /// </summary>
    public static int CollapsedDensityTier(double bodyWidth) =>
        bodyWidth < 172 ? 0 : bodyWidth < 276 ? 1 : 2;

    /// <summary>
    /// Computes the two-phase "Silk Scroll" (柔纱卷轴) choreography for top-docked expand/collapse:
    /// Expand widens top axis smoothly first (0..34%), then unfurls glass scroll downward (16..100%)
    /// while fading out the pinned rest bar early (0..22%) so text never drifts horizontally.
    /// Collapse fades bottom bands ahead of the rolling edge, rolls up (0..76%), then narrows (58..100%).
    /// </summary>
    public static SilkScrollState EvaluateSilkScroll(double progress, bool expanding)
    {
        double p = DesktopCompat.Clamp(progress, 0, 1);
        if (expanding)
        {
            double wT = EaseOutCubic(DesktopCompat.Clamp(p / 0.34, 0, 1));
            double hBase = EaseOutCubic(DesktopCompat.Clamp((p - 0.16) / 0.84, 0, 1));
            double settle = p > 0.72 ? Math.Sin(((p - 0.72) / 0.28) * Math.PI) * 0.010 : 0;
            double hT = hBase + settle;
            double rT = DesktopCompat.Clamp(hBase, 0, 1);
            double collapsedOp = 1.0 - Smoothstep(0.00, 0.22, p);
            double lipPhase = DesktopCompat.Clamp((p - 0.14) / 0.86, 0, 1);
            double lipOp = Math.Sin(lipPhase * Math.PI) * 0.82;

            return new SilkScrollState(
                WidthFactor: wT,
                HeightFactor: hT,
                RadiusFactor: rT,
                CollapsedOpacity: collapsedOp,
                LipOpacity: lipOp,
                Band1Opacity: Smoothstep(0.18, 0.42, p),
                Band2Opacity: Smoothstep(0.28, 0.58, p),
                Band3Opacity: Smoothstep(0.42, 0.76, p),
                Band4Opacity: Smoothstep(0.58, 0.92, p));
        }

        double u = 1.0 - p;
        double hRoll = EaseInOutCubic(DesktopCompat.Clamp((u - 0.24) / 0.76, 0, 1));
        double wNarrow = EaseInOutCubic(DesktopCompat.Clamp(u / 0.42, 0, 1));
        double rRoll = DesktopCompat.Clamp(hRoll, 0, 1);
        double restOp = 1.0 - Smoothstep(0.02, 0.28, u);
        double rollLipPhase = DesktopCompat.Clamp((u - 0.22) / 0.78, 0, 1);
        double rollLipOp = Math.Sin(rollLipPhase * Math.PI) * 0.82;

        return new SilkScrollState(
            WidthFactor: wNarrow,
            HeightFactor: hRoll,
            RadiusFactor: rRoll,
            CollapsedOpacity: restOp,
            LipOpacity: rollLipOp,
            Band1Opacity: Smoothstep(0.24, 0.56, u),
            Band2Opacity: Smoothstep(0.36, 0.72, u),
            Band3Opacity: Smoothstep(0.52, 0.86, u),
            Band4Opacity: Smoothstep(0.68, 0.96, u));
    }

    private static double EaseOutCubic(double t)
    {
        double u = 1.0 - t;
        return 1.0 - u * u * u;
    }

    private static double EaseInOutCubic(double t) =>
        t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3) * 0.5;

    private static double Smoothstep(double edge0, double edge1, double x)
    {
        double t = DesktopCompat.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3.0 - 2.0 * t);
    }
}

public readonly record struct SilkScrollState(
    double WidthFactor,
    double HeightFactor,
    double RadiusFactor,
    double CollapsedOpacity,
    double LipOpacity,
    double Band1Opacity,
    double Band2Opacity,
    double Band3Opacity,
    double Band4Opacity);
