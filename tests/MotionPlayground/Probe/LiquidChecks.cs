using MiyaMotion;
using static MiyaMotion.Tokens;

internal static class LiquidChecks
{
    static void Check(bool value, string why)
    {
        if (!value) throw new InvalidOperationException(why);
    }

    static void Valid(Outline s)
    {
        // Each side must fit its two corners, including during a reverse press.
        const double epsilon = 1e-6;
        Check(double.IsFinite(s.Left + s.Top + s.Right + s.Bottom), "invalid geometry");
        Check(s.RoundTop > 0 && s.RoundBottom > 0 && s.RadiusLeft > 0 && s.RadiusRight > 0, "negative corner");
        Check(s.RightTop - s.LeftTop + epsilon >= s.RadiusLeft + s.RadiusRight &&
              s.RightBottom - s.LeftBottom + epsilon >= s.RadiusLeft + s.RadiusRight &&
              s.BottomLeft - s.TopLeft + epsilon >= s.RoundTop + s.RoundBottom &&
              s.BottomRight - s.TopRight + epsilon >= s.RoundTop + s.RoundBottom, "corners overlap");
    }

    static void Mirror(Tokens tune)
    {
        foreach (var kind in new[] { SurfaceKind.Segment, SurfaceKind.Volume, SurfaceKind.Switch })
        foreach (double v in new[] { -.99, -.22, 0, .55, .98 })
        foreach (double tail in new[] { -.98, -.3, 0, .21, .99 })
        foreach (double press in new[] { -.78, 0, 1.08 })
        {
            double w = kind == SurfaceKind.Segment ? 78 : kind == SurfaceKind.Switch ? 16 : 14;
            double h = w == 78 ? 32 : w;
            var a = Outline.Moving(kind, w, h, new FlowState(v, tail), press, .76, 1, 34, tune);
            var b = Outline.Moving(kind, w, h, new FlowState(-v, -tail), press, -.76, 34, 1, tune);
            Valid(a);
            Valid(b);
            Check(Math.Abs(a.Left + b.Right - w) < 1e-6 &&
                  Math.Abs(a.RadiusLeft - b.RadiusRight) < 1e-6 &&
                  Math.Abs(a.TopLeft - b.TopRight) < 1e-6, "directional symmetry");
            Check(a.Left >= -1 && a.Right <= w + 34, "rail clipping");
        }
    }

    static void Reversals(int hz, Tokens tune)
    {
        double dt = 1d / hz;
        var p = new Axis();
        var f = new Flow();
        var drag = new DirectMotion();
        var spring = new Contact();
        for (int i = 0; i < 350; i++)
        {
            double x = p.X, v = p.V, load = spring.Pressure, forceV = spring.Velocity;
            if (i % 5 == 0) p.Aim(1 - p.Target);
            spring.Set(i % 7 <= 2);
            Check(p.X == x && p.V == v && spring.Pressure == load && spring.Velocity == forceV,
                "state jump at input");
            double t = i % 113 == 0 ? .191 : dt;
            spring.Step(t, tune);
            f.Follow(p, t, p.Target == 1 ? Expand : Fold, tune.Damping, 1, Dynamics.IslandSpeed, tune);
            drag.Travel((i % 4 == 0 ? 1 : -1) * 149);
            drag.Step(t, tune);
            var shell = Outline.Island(p.X, f.State, i % 2 == 0 ? -.92 : .92, spring, tune);
            Valid(shell);
            Check(shell.Top > 0 && shell.Bottom < 190, "island out of scene");
            Valid(Outline.Moving(SurfaceKind.Volume, 14, 14, drag.State, spring.Pressure, 0, 12, 12, tune));
            Valid(Outline.Button(114, 36, .97, -.87, spring, false, tune));
        }
        spring.Set(false);
        p.Aim(0);
        for (int i = 0; i < hz * 4; ++i)
        {
            f.Follow(p, dt, Fold, tune.Damping, 1, Dynamics.IslandSpeed, tune);
            spring.Step(dt, tune);
            drag.Step(dt, tune);
            if (!p.Active && !f.Active && !spring.Active && !drag.Active) break;
        }
        Check(!p.Active && !f.Active && !spring.Active && !drag.Active, "did not settle");
        Check(p.X == 0 && spring.Pressure == 0 && f.State.Energy == 0 && drag.State.Energy == 0, "residual drift");
    }

    static void MeasureTransition()
    {
        var tune = new Tokens();
        var p = new Axis();
        var f = new Flow();
        p.Aim(2);
        double front = 0, rear = 0;
        int frontTime = 0, rearTime = 0, i = 0;
        while ((p.Active || f.Active) && i++ < 1200)
        {
            f.Follow(p, .001, Segment, tune.Damping, 80, Dynamics.SegmentSpeed, tune);
            var shape = Outline.Moving(SurfaceKind.Segment, 78, 32, f.State, 0, 0,
                .7 + p.X * 80, 160.7 - p.X * 80, tune);
            if (shape.Right - 78 > front) { front = shape.Right - 78; frontTime = i; }
            if (-shape.Left > rear) { rear = -shape.Left; rearTime = i; }
        }
        Check(front > 4 && rear > front && rearTime - frontTime is >= 18 and <= 65, "edge timing");
        Check(!p.Active && !f.Active, "long tail");
        Console.WriteLine($"Motion 02, two slots: front {front:F2} DIP at {frontTime} ms, " +
            $"rear {rear:F2} DIP at {rearTime} ms, sleep {i} ms");
    }

    static void VelocityAndTail()
    {
        static FlowState Sample(double speed, double sensitivity, double inertia, int stop = 0)
        {
            var tune = new Tokens { Sensitivity = sensitivity, Inertia = inertia };
            var motion = new DirectMotion();
            for (int i = 0; i < 24; i++)
            {
                motion.Travel(speed / 120);
                motion.Step(1d / 120, tune);
            }
            for (int i = 0; i < stop; i++) motion.Step(1d / 120, tune);
            return motion.State;
        }
        Check(Sample(950,0,1).Energy == 0, "speed control has no effect");
        Check(Sample(950,1,1).Energy > Sample(90,1,1).Energy, "drag speed ignored");
        Check(Sample(320,2,1).Energy > Sample(320,1,1).Energy, "sensitivity ignored");
        var noLag = Sample(800,1,0,4);
        var lag = Sample(800,1,1,4);
        Check(noLag.Front == noLag.Tail && noLag.Front == lag.Front && lag.Tail > noLag.Tail, "inertia coupling");
        var direct = new DirectMotion();
        var tuning = new Tokens();
        direct.Travel(60); direct.Step(.06, tuning);
        direct.Travel(-18); direct.Step(.013, tuning);
        Check(direct.State.Front < 0 && direct.State.Tail > 0, "instantaneous tail flip");
        var neutral = Outline.Moving(SurfaceKind.Segment,78,32,lag,1,1,64,64,new Tokens { Dynamic = 0 });
        Check(neutral.Left == 0 && neutral.Right == 78 && neutral.Top == 0, "zero dynamic strain");
    }

    public static void Run()
    {
        MeasureTransition();
        VelocityAndTail();
        int cases = 0;
        foreach (double time in new[] { .55, 1, 1.8 })
        foreach (double damping in new[] { .76, .88, 1, 1.12 })
        foreach (double inertia in new[] { 0, 1, 1.8 })
        {
            var tune = new Tokens { Time = time, Damping = damping, Inertia = inertia,
                Sensitivity = 2, Strain = 1.5, Dynamic = 1.5, Rebound = 1.5 };
            Mirror(tune);
            foreach (int hz in new[] { 30, 60, 90, 120, 144, 240 })
            {
                Reversals(hz, tune);
                cases++;
            }
        }
        Console.WriteLine($"Motion 02: {cases} interruption and settling cases passed, including 191 ms stalls");
    }
}
