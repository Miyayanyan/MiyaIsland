using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MiyaIsland.Controls;
using MiyaIsland.Services;
using static MiyaMotion.Tokens;

namespace MiyaMotion;

public partial class Stage
{
    readonly Axis body = new(), optics = new(), focus = new(), reveal = new();
    readonly Axis pointerX = new(.5), pointerY = new(.5);
    readonly RectangleGeometry contour = new();
    readonly SpringEase expandEase = new() { DampingRatio = .88, AngularFrequency = 8.4 };
    readonly SineEase foldEase = new() { EasingMode = EasingMode.EaseInOut };
    LiquidGlassEffect? shader;
    double start, startOpacity, elapsed;
    bool opening, legacyMoving;
    static readonly Size canvas = new(576, 218);

    void ConnectIsland()
    {
        try { Optical.Effect = shader = new LiquidGlassEffect(); }
        catch (Exception ex) when (ex is DllNotFoundException or InvalidOperationException or
                                   EntryPointNotFoundException or System.Runtime.InteropServices.COMException)
        {
            shader = null;
        }
        LensClip.Clip = contour;
        Rim.Data = contour;
        Island.Click += (_, _) =>
        {
            opening = !opening;
            Transport.IsEnabled = Transport.IsHitTestVisible = opening;
            Arrow.Data = (Geometry)FindResource(opening ? "Icon.ChevronUp" : "Icon.ChevronDown");
            body.Aim(opening ? 1 : 0);
            reveal.Aim(body.Target);
            if (silent) { SnapIsland(); return; }
            if (classic)
            {
                legacyMoving = true;
                elapsed = 0;
                start = body.X;
                startOpacity = Transport.Opacity;
            }
            frames.Wake();
        };
        Scene.MouseMove += (_, e) =>
        {
            if (!Live) return;
            Point p = e.GetPosition(Scene);
            bool inside = contour.FillContains(p);
            if (inside)
            {
                pointerX.Aim(p.X / canvas.Width);
                pointerY.Aim(p.Y / canvas.Height);
            }
            if (inside || focus.Target == 1)
            {
                focus.Aim(inside ? 1 : 0);
                frames.Wake();
            }
        };
        Scene.MouseLeave += (_, _) =>
        {
            if (Live && focus.Target == 1) { focus.Aim(0); frames.Wake(); }
        };
        frames.Add(IslandFrame);
        setup.Add(SnapIsland);
    }

    void SnapIsland()
    {
        legacyMoving = false;
        body.Snap(opening ? 1 : 0);
        reveal.Snap(body.X);
        optics.Snap(0);
        focus.Snap(0);
        Transport.Opacity = body.X;
        DrawContour();
    }

    bool IslandFrame(double dt)
    {
        if (classic)
        {
            if (!legacyMoving) return false;
            elapsed += dt * 1000;
            double t = Unit(elapsed / (opening ? 340 : 260));
            double ease = opening ? expandEase.Ease(t) : foldEase.Ease(t);
            body.Snap(start + ((opening ? 1 : 0) - start) * ease);
            double fade = Motion.Smooth(opening ? (elapsed - 70) / 195 : elapsed / 115);
            Transport.Opacity = startOpacity + ((opening ? 1 : 0) - startOpacity) * fade;
            DrawContour();
            return legacyMoving = t < 1;
        }
        if (!Live || !(body.Active || optics.Active || reveal.Active ||
                       pointerX.Active || pointerY.Active || focus.Active)) return false;
        double damping = Math.Max(.75, tune.Damping + .18 * (1 - tune.Rebound) - .065);
        bool moving = Advance(body, dt, opening ? Expand : Tokens.Fold, damping);
        optics.Aim(Unit(Math.Abs(body.V) * tune.Time / 7));
        moving |= Advance(optics, dt, Follow * 3, 1);
        moving |= Advance(focus, dt, Glyph, 1) | Advance(pointerX, dt, Glyph, 1) | Advance(pointerY, dt, Glyph, 1);
        moving |= Advance(reveal, dt, opening ? 234 : 100, 1);
        Transport.Opacity = Unit(reveal.X);
        DrawContour();
        return moving;
    }

    void DrawContour()
    {
        // Fixed canvas and input boxes. Geometry and optical constants alone follow the spring.
        double speed = Live ? Math.Max(-1, Math.Min(1, body.V * tune.Time / 7)) * tune.Strain : 0;
        double w = 224 + 154 * body.X + 12 * speed;
        double h = 52 + 80 * body.X - 3 * speed;
        double radius = 26 + 4 * body.X - Math.Abs(speed) * 2;
        Rect rect = new((canvas.Width - w) / 2, 20, w, h);
        contour.Rect = rect;
        contour.RadiusX = contour.RadiusY = radius;
        double flow = Live ? Unit(optics.X) * tune.Light : 0;
        double glow = Live ? Unit(focus.X) * tune.Light : 0;
        Rim.Opacity = Unit(.57 + .23 * flow + .15 * glow);
        Sheen.Opacity = Unit(.33 + .27 * flow);
        shader?.SetLens(canvas, rect, radius, 38, flow);
        shader?.SetPointer(new Point(pointerX.X * canvas.Width, pointerY.X * canvas.Height), glow);
    }
}
