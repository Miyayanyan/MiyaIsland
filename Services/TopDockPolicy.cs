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
        bool liquidDragEnabled)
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
}
