using static MiyaMotion.Dynamics;

namespace MiyaMotion;

internal enum SurfaceKind { Segment, Switch, Volume }

// Unscaled, local DIP coordinates. The renderer rounds the four vertices and
// interpolates each edge with a cubic. Different end heights and curvature are
// important at reversal: a stretched tail can coexist with a braking front.
internal readonly struct Outline
{
    public readonly double LeftTop, RightTop, LeftBottom, RightBottom;
    public readonly double TopLeft, TopRight, BottomLeft, BottomRight;
    public readonly double RadiusLeft, RadiusRight, RoundTop, RoundBottom;
    public readonly double BowTop, BowBottom;
    public double Left => Math.Min(LeftTop, LeftBottom);
    public double Right => Math.Max(RightTop, RightBottom);
    public double Top => Math.Min(TopLeft, TopRight);
    public double Bottom => Math.Max(BottomLeft, BottomRight);

    Outline(double l, double t, double r, double b, double rxL, double rxR, double ryT, double ryB,
            double tilt = 0, double taper = 0, double flare = 0, double lean = 0,
            double bowT = 0, double bowB = 0)
    {
        // In a capsule the top and bottom corners meet. As the seam opens,
        // ease the lateral difference in quadratically so the side tangent
        // cannot turn into a horizontal spike when the vertical span is tiny.
        double seam = Math.Max(0, b - t - 2 * Math.Abs(taper) - ryT - ryB);
        double span = 3.8 * (Math.Abs(flare) + Math.Abs(lean)) + 2;
        double weight = seam * seam / (seam * seam + span * span);
        flare *= weight;
        lean *= weight;
        LeftTop = l + flare + lean;
        LeftBottom = l - flare - lean;
        RightTop = r - flare + lean;
        RightBottom = r + flare - lean;
        TopLeft = t + taper - tilt;
        TopRight = t - taper + tilt;
        BottomLeft = b - taper - tilt;
        BottomRight = b + taper + tilt;
        // Limit opposing pairs together so they can meet, but never cross.
        double sx = Math.Min(1, (r - l - 2 * Math.Abs(flare)) / (rxL + rxR));
        double sy = Math.Min(1, (b - t - 2 * Math.Abs(taper)) / (ryT + ryB));
        RadiusLeft = rxL * sx;
        RadiusRight = rxR * sx;
        RoundTop = ryT * sy;
        RoundBottom = ryB * sy;
        BowTop = bowT;
        BowBottom = bowB;
    }

    public static Outline Moving(SurfaceKind kind, double width, double height, FlowState f,
                                 double press, double bias, double roomLeft, double roomRight, Tokens tune)
    {
        bool pill = kind == SurfaceKind.Segment;
        bool volume = kind == SurfaceKind.Volume;
        double k = tune.Flex;
        double run = f.Front, memory = f.Tail;
        double rear = .24 * run + .76 * memory;
        double stride = pill ? .139 : volume ? .12 : .157;
        double reach = pill ? .28 : volume ? .38 : .34;
        double grip = press * (pill ? .029 : .064);
        // A loaded selection leans toward the finger. Speed sets the leading
        // bulge, while trailing material continues stretching after maximum speed.
        double left = width * k * (stride * Positive(-run) + reach * Positive(rear)
                                 + grip * (1 - .86 * bias) - .052 * f.Braking);
        double right = width * k * (stride * Positive(run) + reach * Positive(-rear)
                                  + grip * (1 + .86 * bias) - .052 * f.Braking);
        left = left > 0 ? Reach(left, roomLeft) : left;
        right = right > 0 ? Reach(right, roomRight) : right;
        double shrink = height * k * ((pill ? .055 : .085) * f.Energy +
            (pill ? .035 : .045) * press - .052 * f.Braking);
        double taper = height * k * ((pill ? .043 : .059) * rear + .015 * run);
        double radius = pill ? 8 : height / 2;
        double cap = width * k * (pill ? .085 : .156);
        double rxL = radius + cap * (Positive(-run) + 1.5 * Positive(rear));
        double rxR = radius + cap * (Positive(run) + 1.5 * Positive(-rear));
        double ry = radius + (pill ? 4 * k * f.Energy : 0);
        return new Outline(-left, shrink, width + right, height - shrink, rxL, rxR, ry, ry,
            taper: taper, bowT: k * f.Energy * .78, bowB: -k * f.Energy * .78);
    }

    public static Outline MovingVertical(double width, double height, FlowState f,
                                         double press, double bias, double roomTop, double roomBottom, Tokens tune)
    {
        double k = tune.Flex;
        double run = f.Front, memory = f.Tail;
        double rear = .24 * run + .76 * memory;
        double travel = Math.Max(height, 60);
        double stride = .139, reach = .28, grip = press * .042;
        double top = travel * k * (stride * Positive(-run) + reach * Positive(rear)
                                 + grip * (1 - .86 * bias) - .052 * f.Braking);
        double bottom = travel * k * (stride * Positive(run) + reach * Positive(-rear)
                                    + grip * (1 + .86 * bias) - .052 * f.Braking);
        top = top > 0 ? Reach(top, roomTop) : top;
        bottom = bottom > 0 ? Reach(bottom, roomBottom) : bottom;
        double span = Math.Min(width, height);
        double shrink = span * k * (.085 * f.Energy + .042 * press - .052 * f.Braking);
        double flare = span * k * (.048 * rear + .018 * run);
        double radius = 10;
        double cap = travel * k * .085;
        double ryT = radius + cap * (Positive(-run) + 1.5 * Positive(rear));
        double ryB = radius + cap * (Positive(run) + 1.5 * Positive(-rear));
        double rx = radius + 3.2 * k * f.Energy;
        return new Outline(shrink, -top, width - shrink, height + bottom, rx, rx, ryT, ryB,
            flare: flare, bowT: k * f.Energy * .65, bowB: -k * f.Energy * .65);
    }

    public static Outline Button(double w, double h, double u, double v, Contact contact,
                                 bool icon, Tokens tune, bool lens = false)
    {
        var f = contact.Flow;
        double load = contact.Pressure;
        double k = tune.Flex * (icon ? .76 : 1);
        double down = k * (load + .23 * f.Front);
        double depth = (icon ? 1.26 : 1.38) * down;
        double spread = (icon ? .58 : .89) * k * (load + .33 * f.Tail);
        double shear = u * down * .68;
        double across = .57 * k * u * (load + .32 * f.Acceleration);
        double top = depth * (.64 - .16 * v), bottom = depth * (.36 + .16 * v);
        double round = (lens ? Math.Min(w,h)/2 : 8) + .85 * down;
        return new Outline(-spread + shear, top, w + spread + shear, h - bottom,
            round + across, round - across, round, round,
            tilt: across * .44, taper: -across * .63, flare: k * .48 * f.Tail, lean: across,
            bowT: down * (.92 - .45 * v), bowB: -.36 * down * (1 + v));
    }

    public static Outline Island(double x, FlowState f, double bias, Contact contact, Tokens tune,
        double width=224, double height=52, double radiusStart=26, double endWidth=378, double endHeight=132, double endRadius=30)
    {
        // Upward and downward travel share the same state. The top seam stays
        // near its anchor, the lower rim leads and the shoulders gather last.
        double k = tune.Flex;
        double press = contact.Pressure;
        double advance = f.Front, wake = f.Tail;
        double stop = f.Braking;
        double shoulder = k * (-7.5 * advance + 6 * wake + 4.1 * stop + 2.2 * press);
        double half = (width + (endWidth - width) * x) / 2 + shoulder;
        double drift = k * bias * (4.5 * f.Acceleration + 2.1 * press);
        double t = 20 + k * (2.1 * press - 1.65 * wake + 1.2 * stop);
        double b = 20 + height + (endHeight - height) * x + k * (7.5 * advance - 4.2 * wake - 1.05 * press);
        double radius = radiusStart + (endRadius - radiusStart) * x;
        double crown = radius + k * (3.25 * wake - 2.4 * press);
        double baseRadius = radius + k * (6.8 * advance - 1.9 * wake);
        return new Outline(288 - half + drift, t, 288 + half + drift, b,
            radius - k * bias * 2 * advance, radius + k * bias * 2 * advance,
            crown, baseRadius, tilt: k * bias * (press + 1.45 * wake),
            flare: k * (6.2 * advance - 3.5 * wake + press),
            lean: k * bias * (3.6 * advance + .7 * press),
            bowT: k * (2.5 * press + 1.72 * wake),
            bowB: k * (6.7 * advance - 3.5 * wake - 1.6 * stop));
    }
}
