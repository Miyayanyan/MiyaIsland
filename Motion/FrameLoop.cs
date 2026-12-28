using System.Diagnostics;
using System.Windows.Media;

namespace MiyaMotion;

// One clock for the window. No dispatch timers for delayed rows or material tails.
internal sealed class FrameLoop
{
    readonly List<Func<double, bool>> channels = new();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Action<string>? report;
    bool running;
    public bool Running => running;
    public int Samples { get; private set; }
    public double SumMs { get; private set; }
    public double PeakMs { get; private set; }
    // Only the opt-in Windows check records individual samples.
    public List<double>? Timing { get; private set; }
    public void ResetCounters()
    {
        Samples = 0;
        SumMs = PeakMs = 0;
        Timing = new List<double>(512);
    }
    double last, total, peak;
    int count;
    public FrameLoop(Action<string>? report) => this.report = report;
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
        bool active = Update(dt);
        double cost = (clock.Elapsed.TotalSeconds - now) * 1000;
        Timing?.Add(cost);
        peak = Math.Max(peak, cost);
        Samples++;
        SumMs += cost;
        PeakMs = Math.Max(PeakMs, cost);
        total += cost;
        count++;
        if (!active) Stop();
        if (!active || count >= 60)
        {
            report?.Invoke($"运动更新  {count} 帧   均值 {total / count:F2} ms   峰值 {peak:F2} ms");
            total = peak = count = 0;
        }
    }
}
