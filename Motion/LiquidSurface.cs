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
        if (roundEnds) { Drop(path, s); return; }
        double xl = s.LeftTop, xr = s.RightTop, bl = s.LeftBottom, br = s.RightBottom;
        double tl = s.TopLeft, tr = s.TopRight, dl = s.BottomLeft, dr = s.BottomRight;
        double l = s.RadiusLeft, r = s.RadiusRight;
        double lt = s.RoundTop, rt = s.RoundTop, lb = s.RoundBottom, rb = s.RoundBottom;
        using var line = path.Open();
        line.BeginFigure(new Point(xl + l, tl), true, true);
        Edge(line, xl + l, tl, xr - r, tr, s.BowTop);
        line.BezierTo(new Point(xr - r * (1 - K), tr), new Point(xr, tr + rt * (1 - K)),
            new Point(xr, tr + rt), true, true);
        double rightSpan = (dr - rb - tr - rt) / 3;
        line.BezierTo(new Point(xr, tr + rt + rightSpan), new Point(br, dr - rb - rightSpan),
            new Point(br, dr - rb), true, true);
        line.BezierTo(new Point(br, dr - rb * (1 - K)), new Point(br - r * (1 - K), dr),
            new Point(br - r, dr), true, true);
        Edge(line, br - r, dr, bl + l, dl, s.BowBottom);
        line.BezierTo(new Point(bl + l * (1 - K), dl), new Point(bl, dl - lb * (1 - K)),
            new Point(bl, dl - lb), true, true);
        double leftSpan = (dl - lb - tl - lt) / 3;
        line.BezierTo(new Point(bl, dl - lb - leftSpan), new Point(xl, tl + lt + leftSpan),
            new Point(xl, tl + lt), true, true);
        line.BezierTo(new Point(xl, tl + lt * (1 - K)), new Point(xl + l * (1 - K), tl),
            new Point(xl + l, tl), true, true);
    }

    static void Edge(StreamGeometryContext line, double x0, double y0, double x1, double y1, double bow)
    {
        // Horizontal tangents at both end caps. The midpoint keeps the local
        // slope of the tapered edge, even while its centre bends under load.
        double h = (x1 - x0) / 6;
        double m = (x0 + x1) / 2, y = (y0 + y1) / 2 + .75 * bow;
        double slope = (y1 - y0) / 4;
        line.BezierTo(new Point(x0 + h, y0), new Point(m - h, y - slope), new Point(m, y), true, true);
        line.BezierTo(new Point(m + h, y + slope), new Point(x1 - h, y1), new Point(x1, y1), true, true);
    }

    static void Drop(StreamGeometry path, in Outline s)
    {
        // Use one summit for the small knob, rather than trying to squeeze a
        // straight rail between two touching circular caps.
        double a = s.Left, b = s.Right;
        double t = (s.TopLeft + s.TopRight) / 2, d = (s.BottomLeft + s.BottomRight) / 2;
        double y = (t + d) / 2;
        double bias = Dynamics.Signed((s.TopLeft - s.TopRight) / (d - t) * 4.2);
        double x = (a + b) / 2 + (b - a) * .16 * bias;
        double l = K * (x - a), r = K * (b - x);
        double yl = K * (y - t) * (1 - .37 * bias), yr = K * (y - t) * (1 + .37 * bias);
        using var line = path.Open();
        line.BeginFigure(new Point(x,t), true, true);
        line.BezierTo(new Point(x+r,t), new Point(b,y-yr), new Point(b,y), true, true);
        line.BezierTo(new Point(b,y+yr), new Point(x+r,d), new Point(x,d), true, true);
        line.BezierTo(new Point(x-l,d), new Point(a,y+yl), new Point(a,y), true, true);
        line.BezierTo(new Point(a,y-yl), new Point(x-l,t), new Point(x,t), true, true);
    }
}

// One background per control. The stock template remains the input/focus
// surface and keeps all labels at native DPI. Only the glass follows the load.
internal sealed class LiquidSurface : FrameworkElement
{
    readonly StreamGeometry outline = new();
    internal static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        "Fill", typeof(Brush), typeof(LiquidSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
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
        SetValue(FillProperty, fill);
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
        dc.DrawGeometry((Brush)GetValue(FillProperty), null, outline);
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
