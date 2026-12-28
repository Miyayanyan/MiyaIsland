namespace MiyaIsland.Services;

public readonly record struct NormalBarResizeResult(
    double Width,
    double CenterX);

/// <summary>
/// Pure-C# width constraints and edge-anchored horizontal resize math for the
/// Normal Bar (普通条) collapsed island. Default width stays 210 DIP so existing
/// installations keep their exact bar length after upgrade.
/// </summary>
public static class NormalBarWidthPolicy
{
    public const double DefaultWidth = 210;
    public const double MinWidth = 148;
    public const double MaxWidth = 430;
    public const double EdgeMargin = 24;

    public static double Clamp(double value) =>
        DesktopCompat.IsFinite(value) ? DesktopCompat.Clamp(value, MinWidth, MaxWidth) : DefaultWidth;

    public static double MaxWidthForArea(double workAreaWidth, double scale)
    {
        double safeScale = DesktopCompat.IsFinite(scale) && scale > 0.1 ? scale : 1.0;
        double safeArea = DesktopCompat.IsFinite(workAreaWidth) && workAreaWidth > 0 ? workAreaWidth : 1920.0;
        double fit = (safeArea - EdgeMargin * 2.0 * safeScale) / safeScale;
        return Math.Max(MinWidth, Math.Min(MaxWidth, fit));
    }

    public static NormalBarResizeResult ComputeResize(
        double startWidth,
        double startCenterX,
        double screenDeltaX,
        bool fromLeftEdge,
        WorkArea area,
        double scale)
    {
        double safeScale = DesktopCompat.IsFinite(scale) && scale > 0.1 ? scale : 1.0;
        double safeStart = Clamp(startWidth);
        double maxFit = MaxWidthForArea(area.Width, safeScale);
        double dxUnscaled = (DesktopCompat.IsFinite(screenDeltaX) ? screenDeltaX : 0) / safeScale;
        double rawWidth = safeStart + (fromLeftEdge ? -dxUnscaled : dxUnscaled);

        if (fromLeftEdge)
        {
            double rightEdge = startCenterX + safeStart * safeScale * 0.5;
            double maxByLeftBound = (rightEdge - area.Left) / safeScale;
            double upper = Math.Max(MinWidth, Math.Min(maxFit, maxByLeftBound));
            double width = DesktopCompat.Clamp(rawWidth, MinWidth, upper);
            double center = rightEdge - width * safeScale * 0.5;
            return new NormalBarResizeResult(width, center);
        }
        else
        {
            double leftEdge = startCenterX - safeStart * safeScale * 0.5;
            double maxByRightBound = (area.Right - leftEdge) / safeScale;
            double upper = Math.Max(MinWidth, Math.Min(maxFit, maxByRightBound));
            double width = DesktopCompat.Clamp(rawWidth, MinWidth, upper);
            double center = leftEdge + width * safeScale * 0.5;
            return new NormalBarResizeResult(width, center);
        }
    }

    public static double ClampCenterForWidth(double centerX, double width, WorkArea area, double scale)
    {
        double safeScale = DesktopCompat.IsFinite(scale) && scale > 0.1 ? scale : 1.0;
        double half = Clamp(width) * safeScale * 0.5;
        double minCenter = area.Left + half;
        double maxCenter = area.Right - half;
        if (minCenter > maxCenter) return area.Center;
        return DesktopCompat.Clamp(centerX, minCenter, maxCenter);
    }
}
