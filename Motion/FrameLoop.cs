using System.Diagnostics;
using System.Windows.Media;

namespace MiyaMotion;

// On-demand clock for a motion host. No dispatch timers for delayed rows or material tails.
internal sealed class FrameLoop
{
    readonly List<Func<double, bool>> channels = new();
    readonly Stopwatch clock = Stopwatch.StartNew();
    bool running;
    double last;
    public bool Running => running;
    public void Add(Func<double, bool> update) => channels.Add(update);

    public void Wake()
    {
        if (running) return;
        last = clock.Elapsed.TotalSeconds;
        running = true;
        CompositionTarget.Rendering += Render;
    }

    public void Stop()
    {
        if (!running) return;
        CompositionTarget.Rendering -= Render;
        running = false;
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
        if (!Update(dt)) Stop();
    }
}
