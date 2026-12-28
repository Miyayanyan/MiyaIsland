using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;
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
    readonly StreamGeometry liquidContour = new();
    readonly Contact islandContact = new();
    readonly Flow islandFlow = new();
    readonly Axis anchor = new(), arrowTurn = new();
    readonly TranslateTransform noteShift = new();
    readonly RotateTransform chevron = new();
    readonly RadialGradientBrush reflection = new(Colors.White, Color.FromArgb(0,255,255,255))
    {
        MappingMode = BrushMappingMode.Absolute, RadiusX = 96, RadiusY = 49
    };
    IslandPaint? shade, lip;
    bool repaintIsland;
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
        shade = new IslandPaint(liquidContour, true);
        lip = new IslandPaint(liquidContour, false);
        Scene.Children.Insert(Scene.Children.IndexOf(LensClip), shade);
        Scene.Children.Insert(Scene.Children.IndexOf(Rim), lip);
        LensClip.Children.Add(new Border { Background = reflection, IsHitTestVisible = false });
        Arrow.RenderTransformOrigin = new Point(.5, .5);
        Arrow.RenderTransform = chevron;
        Note.RenderTransform = noteShift;
        refresh.Add(() => repaintIsland = true);
        OnPressure(Island, held =>
        {
            if (!Kinetic) return;
            if (held)
            {
                double x = Island.IsMouseOver ? Mouse.GetPosition(Island).X : Island.Width / 2;
                anchor.Aim(Dynamics.Signed(x * 2 / Island.Width - 1));
            }
            islandContact.Set(held);
            frames.Wake();
        });
        Island.Click += (_, _) =>
        {
            opening = !opening;
            Transport.IsEnabled = Transport.IsHitTestVisible = opening;
            if (Kinetic) arrowTurn.Aim(opening ? 1 : 0);
            else Arrow.Data = (Geometry)FindResource(opening ? "Icon.ChevronUp" : "Icon.ChevronDown");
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
            bool inside = LensClip.Clip.FillContains(p);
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
        islandContact.Reset(Island.IsPressed);
        islandFlow.Reset();
        repaintIsland = false;
        anchor.Snap(0);
        arrowTurn.Snap(body.X);
        chevron.Angle = 0;
        noteShift.X = noteShift.Y = 0;
        Arrow.Data = (Geometry)FindResource(!Kinetic && opening ? "Icon.ChevronUp" : "Icon.ChevronDown");
        Island.Template = (ControlTemplate)FindResource(Kinetic ? "GlassHit" : "Bare");
        LensClip.Clip = Kinetic ? liquidContour : contour;
        // Mask only the painted row as the glass passes it. Its actual buttons
        // and keyboard focus are live immediately, even on a rapid reversal.
        Transport.OpacityMask = Kinetic ? new DrawingBrush(new GeometryDrawing(Brushes.White, null, liquidContour))
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(Transport.TranslatePoint(new Point(), Scene), Transport.RenderSize),
            Stretch = System.Windows.Media.Stretch.Fill
        } : null;
        Rim.Visibility = Kinetic ? Visibility.Hidden : Visibility.Visible;
        shade!.Visibility = lip!.Visibility = Kinetic ? Visibility.Visible : Visibility.Hidden;
        reflection.Opacity = 0;
        if (Kinetic) PaintLiquidIsland(true);
        else DrawContour();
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
        if (Kinetic) return StepLiquidIsland(dt);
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

    bool StepLiquidIsland(double dt)
    {
        bool geometry = body.Active || islandContact.Active || islandFlow.Active || anchor.Active || repaintIsland;
        if (!geometry && !(focus.Active || pointerX.Active || pointerY.Active ||
                            reveal.Active || arrowTurn.Active || optics.Active)) return false;
        if (geometry)
        {
            double damping = Math.Max(.75, tune.Damping + .18 * (1 - tune.Rebound) - .065);
            islandFlow.Follow(body, dt, opening ? Expand : Tokens.Fold, damping, 1, Dynamics.IslandSpeed, tune);
            islandContact.Step(dt, tune);
            Advance(anchor, dt, 92, 1);
        }
        optics.Aim(Unit(islandFlow.State.Energy + .65 * islandContact.Depth));
        bool moving = Advance(optics, dt, 92 + 48 * tune.Inertia, 1)
            | Advance(focus, dt, Glyph, 1) | Advance(pointerX, dt, 116, 1)
            | Advance(pointerY, dt, 116, 1) | Advance(arrowTurn, dt, 180, .91)
            | Advance(reveal, dt, opening ? 234 : 100, 1);
        Transport.Opacity = Unit(reveal.X);
        PaintLiquidIsland(geometry);
        repaintIsland = false;
        return moving || body.Active || islandContact.Active || islandFlow.Active || anchor.Active;
    }

    void PaintLiquidIsland(bool geometry)
    {
        var f = islandFlow.State;
        var shell = Outline.Island(body.X, f, anchor.X, islandContact, tune);
        if (geometry) liquidContour.Write(shell);
        double glow = Unit(focus.X) * tune.Light;
        double shine = Unit(optics.X) * tune.Material;
        double pressure = Unit(islandContact.Depth) * tune.Material;
        double wake = f.Tail * tune.Material;
        var lens = new Rect(shell.Left, shell.Top, shell.Right - shell.Left, shell.Bottom - shell.Top);
        var point = new Point(pointerX.X * canvas.Width, pointerY.X * canvas.Height);
        shader?.SetLens(canvas, lens, 26 + 4 * body.X, 38, shine);
        shader?.SetPointer(point, glow);
        double bias = Dynamics.Signed((point.X - canvas.Width / 2) / (lens.Width / 2)) * glow;
        reflection.Center = reflection.GradientOrigin = new Point(point.X, point.Y + 6 * wake);
        reflection.Opacity = Unit(.087 * glow + .046 * pressure);
        Sheen.Opacity = Unit(.33 + .34 * shine);
        lip!.Follow(.24 * bias + .12 * anchor.X * shine, -.14 * wake, .57 + .31 * shine + .18 * glow);
        shade!.Follow(-1.7 * bias, 3.3 + 1.42 * wake - 1.79 * pressure, .17 + .062 * shine);
        // The text and all hit boxes stay fixed. Only the two header glyphs
        // rotate or drift within their own available space.
        chevron.Angle = 180 * arrowTurn.X + tune.Flex * (4.5 * f.Acceleration - 3.4 * islandContact.Pressure);
        noteShift.X = tune.Flex * (.85 * bias + 1.7 * anchor.X * f.Front);
        noteShift.Y = tune.Flex * (1.28 * islandContact.Pressure - 2.8 * f.Front + 2.05 * f.Tail);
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
