namespace MiyaMotion;

internal sealed class Tokens
{
    public double Time = 1, Damping = .88, Strain = 1, Rebound = 1, Stagger = 40, Light = 1;
    // Motion 02 controls are independent from the six shared Motion 01 controls.
    public double Dynamic = 1, Sensitivity = 1, Inertia = 1, Coupling = 1;
    public double Flex => Math.Min(1.65, Dynamic * Strain);
    public double Material => Math.Min(1.85, Coupling * Light);
    public const int Press = 84, Release = 178, Glyph = 144, Toggle = 205, Segment = 238,
        Drag = 77, MenuTime = 254, Row = 254, Card = 266, Exit = 155, Expand = 445, Fold = 362,
        Follow = 38, MaxDelay = 150, Travel = 7;
    public double Delay(int index) => Math.Min(MaxDelay, index * Stagger);
    public static double Unit(double value) => Math.Max(0, Math.Min(1, value));
}

// Displacement and velocity are in value units and value units/second. Changing
// target, duration or damping leaves both initial conditions intact.
internal sealed class Axis
{
    public double X { get; private set; }
    public double V { get; private set; }
    public double Target { get; private set; }
    double delay;
    public bool Active => X != Target || V != 0;
    public Axis(double initial = 0) => Snap(initial);

    public void Snap(double value)
    {
        Target = X = value;
        V = delay = 0;
    }

    public void Aim(double target, double delayMs = 0)
    {
        if (Target == target) return;
        delay = Active ? 0 : delayMs / 1000;
        Target = target;
    }

    // Brief outward impulse even on a press shorter than one refresh interval.
    public void Release(double strength, double seconds)
    {
        Aim(0);
        V = Math.Max(-30 / seconds, Math.Min(0, V) - 19.5 * strength / seconds);
    }

    public void Step(double dt, double ms, double damping)
    {
        if (!Active || dt <= 0) return;
        if (delay > 0)
        {
            double wait = Math.Min(dt, delay);
            delay -= wait;
            dt -= wait;
            if (dt <= 0) return;
        }
        double w = 7200 / ms;
        double a = damping * w;
        double b = w * Math.Sqrt(Math.Abs(1 - damping * damping));
        double cos, sinOverB;
        if (b < .0001)
        {
            cos = Math.Exp(-a * dt);
            sinOverB = dt * cos;
        }
        else if (damping < 1)
        {
            double e = Math.Exp(-a * dt);
            cos = Math.Cos(b * dt) * e;
            sinOverB = Math.Sin(b * dt) * e / b;
        }
        else
        {
            double slow = Math.Exp((-a + b) * dt), fast = Math.Exp((-a - b) * dt);
            cos = (slow + fast) / 2;
            sinOverB = (slow - fast) / (2 * b);
        }
        double y = X - Target;
        X = Target + cos * y + sinOverB * (V + a * y);
        V = cos * V - sinOverB * (w * w * y + a * V);
        if (Math.Abs(X - Target) < .0006 && Math.Abs(V) < .001 * w) Snap(Target);
    }
}
