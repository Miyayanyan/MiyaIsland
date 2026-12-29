using System.Diagnostics;
using System.Windows.Media;

namespace MiyaMotion;

// On-demand clock for a motion host. No dispatch timers for delayed rows or material tails.
internal sealed class FrameLoop
{
    readonly List<Func<double, bool>> channels = new();
    readonly Stopwatch clock = Stopwatch.StartNew();
    bool running;
    bool primed;
    double last;
    public bool Running => running;
    public void Add(Func<double, bool> update) => channels.Add(update);

    public void Prime()
    {
        last = clock.Elapsed.TotalSeconds;
        primed = false;
    }

    public void Wake()
    {
        if (running) return;
        last = clock.Elapsed.TotalSeconds;
        primed = false;
        running = true;
        CompositionTarget.Rendering += Render;
    }

    public void Stop()
    {
        if (!running) return;
        CompositionTarget.Rendering -= Render;
        running = false;
        primed = false;
    }

    public bool Update(double dt)
    {
        bool active = false;
        foreach (var update in channels) active |= update(dt);
        return active;
    }

    void Render(object? sender, EventArgs args)
    {
        double now = clock.Elapsed.TotalSeconds;
        double dt = now - last;
        if (dt < .001) return;
        last = now;
        if (!primed)
        {
            primed = true;
            dt = Math.Min(dt, 1.0 / 60.0);
        }
        else
        {
            dt = Math.Min(dt, 0.05);
        }
        if (!Update(dt)) Stop();
    }
}
