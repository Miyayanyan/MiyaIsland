namespace MiyaIsland.Services;

public readonly record struct WorkArea(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public double Center => Left + Width / 2;
}
public static class PositionPolicy
{
    public static (double Center, double Top) Snap(double center, double top, WorkArea area, double defaultTop, bool alt)
        => alt ? (center,top) : (Math.Abs(center-area.Center) <= 16 ? area.Center : center, Math.Abs(top-defaultTop) <= 10 ? defaultTop : top);
    public static bool CanRestore(double left, double top, double width, double height, WorkArea area)
        => double.IsFinite(left) && double.IsFinite(top) &&
        Math.Min(left+width,area.Right)-Math.Max(left,area.Left) >= Math.Min(80,width) &&
        Math.Min(top+height,area.Bottom)-Math.Max(top,area.Top) >= Math.Min(30,height);
}
