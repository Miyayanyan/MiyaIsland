namespace MiyaMotion;

// The integrators in this file have no dependency on WPF. Position is authoritative
// (the native Track, or an Axis). The liquid may only deform around that position.
internal static class Dynamics
{
    public const double SegmentSpeed = 710, SwitchSpeed = 84, DragSpeed = 540;
    public const double IslandSpeed = 4.6, PressSpeed = 29;
    public const double FrontMs = 35, WakeMs = 121;
    public const double PressMs = 82, IconMs = 65;
    public const double ReleaseMs = 126, IconReleaseMs = 102;
    // Integrate coupled channels at a bounded spacing, including on 30 Hz displays.
    // A stall never creates a debt of catch-up frames.
    public static int Steps(double dt, double time) =>
        Math.Max(1, Math.Min(48, (int)Math.Ceiling(dt * 240 / time)));

    public static double Clamp(double x, double lo, double hi) => Math.Max(lo, Math.Min(hi, x));
    public static double TrackFraction(double pointer, double width, double thumb) =>
        Tokens.Unit((pointer - thumb * .5) / Math.Max(1, width - thumb));

    public static double Signed(double x) => Clamp(x, -1, 1);
    // Directional response with zero slope at the origin. No discrete head/tail swap.
    public static double Positive(double x) => x <= 0 ? 0 : x * x / (x + .055);
    public static double Speed(double velocity, double reference, double sensitivity)
    {
        double s = velocity / reference * sensitivity;
        return s / Math.Sqrt(1 + s * s);
    }

    // Soft rail ends. Even a fast reversal cannot push a lobe through an end stop.
    public static double Reach(double extension, double room)
    {
        if (extension <= 0 || room <= 0) return 0;
        return extension * room / Math.Sqrt(room * room + extension * extension);
    }
}

internal readonly struct FlowState
{
    public readonly double Front, Tail;
    public FlowState(double front, double tail) { Front = front; Tail = tail; }
    public double Acceleration => Front - Tail;
    public double Braking => Dynamics.Positive(Math.Abs(Tail) - Math.Abs(Front)) +
                             .65 * Dynamics.Positive(-Tail * Front);
    public double Energy => .57 * Math.Abs(Front) + .43 * Math.Abs(Tail);
}

// Two material responses to the same signed speed. Turning around first unloads
// one edge while the other still carries momentum from the previous direction.
internal sealed class Flow
{
    readonly Axis front = new(), tail = new();
    public bool Active => front.Active || tail.Active || front.X != 0 || tail.X != 0;
    public FlowState State => new(front.X, tail.X);
    public void Reset() { front.Snap(0); tail.Snap(0); }

    public void Step(double dt, double velocity, double reference, Tokens tune)
    {
        if (velocity == 0 && !Active) return;
        double drive = Dynamics.Speed(velocity, reference, tune.Sensitivity);
        front.Aim(drive);
        tail.Aim(drive);
        front.Step(dt, Dynamics.FrontMs * tune.Time, 1);
        tail.Step(dt, (Dynamics.FrontMs + Dynamics.WakeMs * tune.Inertia) * tune.Time, 1);
    }

    public void Follow(Axis position, double dt, double duration, double damping,
                       double distance, double reference, Tokens tune)
    {
        int n = Dynamics.Steps(dt, tune.Time);
        double h = dt / n;
        for (int i = 0; i < n; ++i)
        {
            position.Step(h, duration * tune.Time, damping);
            Step(h, position.V * distance, reference, tune);
        }
    }
}

// Charge represents contact force, never a second animation. A very short tap
// leaves enough force for a visible squeeze. Release unloads the skin first,
// then its substrate. Both displacement and velocity are continuous on input.
internal sealed class Contact
{
    readonly Axis skin = new(), substrate = new();
    readonly Flow motion = new();
    double charge;
    public bool Held { get; private set; }
    public double Pressure => Dynamics.Clamp(skin.X, -.78, 1.08);
    public double Velocity => skin.V;
    public double Depth => substrate.X;
    public FlowState Flow => motion.State;
    public bool Active => (Held && skin.Target != 1) || skin.Active || substrate.Active || motion.Active ||
        (!Held && (charge != 0 || skin.X != 0 || substrate.X != 0));

    public void Set(bool down)
    {
        if (Held == down) return;
        Held = down;
        if (down) charge = 1;
    }

    public void Reset(bool down = false)
    {
        Held = down;
        charge = down ? 1 : 0;
        skin.Snap(charge);
        substrate.Snap(charge);
        motion.Reset();
    }

    public void Step(double dt, Tokens tune, bool icon = false)
    {
        int n = Dynamics.Steps(dt, tune.Time);
        double h = dt / n;
        double press = icon ? Dynamics.IconMs : Dynamics.PressMs;
        double release = icon ? Dynamics.IconReleaseMs : Dynamics.ReleaseMs;
        double drain = Math.Exp(-h / ((icon ? .013 : .016) * tune.Time));
        for (int i = 0; i < n; ++i)
        {
            if (!Held)
            {
                charge *= drain;
                if (charge < .0001) charge = 0;
            }
            // The negative load depends on stored pressure. There is no time-based
            // release clip to cancel on a second press.
            double unload = Held ? 0 : tune.Rebound * Dynamics.Positive(substrate.X - charge);
            skin.Aim(charge - 1.52 * unload);
            substrate.Aim(charge);
            skin.Step(h, (Held ? press : release) * tune.Time, Held ? .95 : tune.Damping);
            substrate.Step(h, (Held ? press * 1.25 : release * 1.18) * tune.Time, 1);
            motion.Step(h, skin.V, Dynamics.PressSpeed, tune);
        }
    }
}

// Native Slider updates can be much more frequent than rendering. Accumulate
// travel in DIP, then measure it against real frame time. Never filter Value.
internal sealed class DirectMotion
{
    readonly Flow flow = new();
    double distance;
    public FlowState State => flow.State;
    public bool Active => distance != 0 || flow.Active;
    public void Travel(double pixels) => distance += pixels;
    public void Reset() { distance = 0; flow.Reset(); }
    public void Step(double dt, Tokens tune)
    {
        if (!Active) return;
        double velocity = distance / Math.Max(1d / 240, dt);
        distance = 0;
        flow.Step(dt, velocity, Dynamics.DragSpeed, tune);
    }
}
