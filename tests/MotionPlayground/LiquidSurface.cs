using System.Windows;
using System.Windows.Media;
using static MiyaMotion.Tokens;

namespace MiyaMotion;

// A single closed figure, even while the ends travel in opposite directions.
// Mutable geometry is used directly by the retained drawing and clip. No Path
// measurement, layout-sized Width/Height animation, bitmap cache or blur pass.
internal static class ContourDrawing
{
    const double K = .552284749831;
    public static void Write(this StreamGeometry path, in Outline s, bool roundEnds = false)
    {
        double xl = s.LeftTop, xr = s.RightTop, bl = s.LeftBottom, br = s.RightBottom;
        double tl = s.TopLeft, tr = s.TopRight, dl = s.BottomLeft, dr = s.BottomRight;
        double l = s.RadiusLeft, r = s.RadiusRight;
        double lt = roundEnds ? (dl - tl) * .5 : s.RoundTop;
        double rt = roundEnds ? (dr - tr) * .5 : s.RoundTop;
        double lb = roundEnds ? lt : s.RoundBottom;
        double rb = roundEnds ? rt : s.RoundBottom;
        double topSpan = (xr - r - xl - l) / 3;
        double bottomSpan = (br - r - bl - l) / 3;
        using var line = path.Open();
        line.BeginFigure(new Point(xl + l, tl), true, true);
        line.BezierTo(new Point(xl + l + topSpan, tl + s.BowTop),
            new Point(xr - r - topSpan, tr + s.BowTop), new Point(xr - r, tr), true, true);
        line.BezierTo(new Point(xr - r * (1 - K), tr), new Point(xr, tr + rt * (1 - K)),
            new Point(xr, tr + rt), true, true);
        double rightSpan = (dr - rb - tr - rt) / 3;
        line.BezierTo(new Point(xr, tr + rt + rightSpan), new Point(br, dr - rb - rightSpan),
            new Point(br, dr - rb), true, true);
        line.BezierTo(new Point(br, dr - rb * (1 - K)), new Point(br - r * (1 - K), dr),
            new Point(br - r, dr), true, true);
        line.BezierTo(new Point(br - r - bottomSpan, dr + s.BowBottom),
            new Point(bl + l + bottomSpan, dl + s.BowBottom), new Point(bl + l, dl), true, true);
        line.BezierTo(new Point(bl + l * (1 - K), dl), new Point(bl, dl - lb * (1 - K)),
            new Point(bl, dl - lb), true, true);
        double leftSpan = (dl - lb - tl - lt) / 3;
        line.BezierTo(new Point(bl, dl - lb - leftSpan), new Point(xl, tl + lt + leftSpan),
            new Point(xl, tl + lt), true, true);
        line.BezierTo(new Point(xl, tl + lt * (1 - K)), new Point(xl + l * (1 - K), tl),
            new Point(xl + l, tl), true, true);
    }
}

// One background per control. The stock template remains the input/focus
// surface and keeps all labels at native DPI. Only the glass follows the load.
internal sealed class LiquidSurface : FrameworkElement
{
    readonly StreamGeometry outline = new();
    readonly Brush fill;
    readonly SolidColorBrush shade = new(Colors.Black);
    readonly TranslateTransform cast = new();
    readonly RadialGradientBrush glint = new(Colors.White, Color.FromArgb(0, 255, 255, 255));
    readonly LinearGradientBrush edge = new(Colors.White, Color.FromArgb(35, 255, 255, 255), 90);
    readonly Pen stroke;
    readonly bool roundEnds;
    internal Outline Shape { get; private set; }
    internal Point Highlight => glint.Center;

    public LiquidSurface(Brush fill, bool roundEnds = false)
    {
        this.fill = fill;
        this.roundEnds = roundEnds;
        IsHitTestVisible = false;
        glint.RadiusX = roundEnds ? .52 : .63;
        glint.RadiusY = .95;
        stroke = new Pen(edge, .95) { LineJoin = PenLineJoin.Round };
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.PushTransform(cast);
        dc.DrawGeometry(shade, null, outline);
        dc.Pop();
        dc.DrawGeometry(fill, null, outline);
        dc.DrawGeometry(glint, stroke, outline);
    }

    public void Paint(in Outline form, double u, double v, double shine, double rim,
                      double offsetX, double offsetY, double shadeOpacity)
    {
        Shape = form;
        outline.Write(form, roundEnds);
        glint.GradientOrigin = glint.Center = new Point(u, v);
        glint.Opacity = Unit(shine);
        edge.StartPoint = new Point(.5 + .55 * (u - .5), -.04);
        edge.EndPoint = new Point(.5 - .44 * (u - .5), 1);
        edge.Opacity = Unit(rim);
        cast.X = offsetX;
        cast.Y = offsetY;
        shade.Opacity = Unit(shadeOpacity);
    }
}

// The island shares one contour across clipping, shadow, specular rim and hit
// testing for pointer light. The shader continues sampling the local artwork.
internal sealed class IslandPaint : FrameworkElement
{
    readonly StreamGeometry outline;
    readonly bool shadow;
    readonly TranslateTransform cast = new();
    readonly SolidColorBrush ink = new(Color.FromRgb(17, 9, 37));
    readonly LinearGradientBrush edge = new();
    readonly Pen pen;
    public IslandPaint(StreamGeometry outline, bool shadow)
    {
        this.outline = outline;
        this.shadow = shadow;
        IsHitTestVisible = false;
        edge.GradientStops.Add(new GradientStop(Color.FromArgb(238, 255, 255, 255), 0));
        edge.GradientStops.Add(new GradientStop(Color.FromArgb(47, 255, 255, 255), .46));
        edge.GradientStops.Add(new GradientStop(Color.FromArgb(166, 244, 220, 255), 1));
        pen = new Pen(edge, 1.18) { LineJoin = PenLineJoin.Round };
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (shadow)
        {
            dc.PushTransform(cast);
            dc.DrawGeometry(ink, null, outline);
            dc.Pop();
        }
        else dc.DrawGeometry(null, pen, outline);
    }

    public void Follow(double x, double y, double intensity)
    {
        if (shadow)
        {
            cast.X = x;
            cast.Y = y;
            ink.Opacity = Unit(intensity);
        }
        else
        {
            edge.StartPoint = new Point(.18 + x, y);
            edge.EndPoint = new Point(.82 - x, 1 - y);
            edge.Opacity = Unit(intensity);
        }
    }
}
