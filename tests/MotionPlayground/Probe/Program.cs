using System.Diagnostics;
using MiyaMotion;
using static MiyaMotion.Tokens;

static void Require(bool ok) { if (!ok) throw new InvalidOperationException("Motion check failed"); }
int cases = 0;
foreach (var hz in new[] { 30, 60, 90, 120, 144, 240 })
foreach (var damping in new[] { .75, .88, 1, 1.12 })
foreach (var time in new[] { .55, 1, 1.8 })
{
    var axis = new Axis();
    double dt = 1d / hz;
    for (int i = 0; i < 1000; i++)
    {
        double x = axis.X, v = axis.V;
        axis.Aim(i % 3);
        Require(axis.X == x && axis.V == v);
        axis.Step(dt, Segment * time, damping);
        Require(double.IsFinite(axis.V) && axis.X > -.25 && axis.X < 2.25);
    }
    axis.Aim(1);
    for (int i = 0; i < hz * 3 && axis.Active; i++) axis.Step(dt, Segment * time, damping);
    Require(!axis.Active && axis.X == 1);
    axis.Aim(0, 140);
    axis.Step(.05, Row, damping);
    Require(axis.X == 1);
    axis.Aim(1);
    axis.Step(2, Row, damping);
    Require(!axis.Active && axis.X == 1);
    cases++;
}
Console.WriteLine($"{cases} reversal and settling cases passed");
foreach (int hold in new[] { 0, 8, 35, 85, 1000 })
{
    var p = new Axis();
    p.Aim(1);
    p.Step(hold / 1000d, Press, 1);
    p.Release(1, Release / 1000d);
    double peak = 0;
    for (int i = 0; i < 600; i++)
    {
        p.Step(.001, Release, .88);
        peak = Math.Max(peak, -.036 * Math.Max(-.82, p.X));
    }
    Console.WriteLine($"press {hold} ms: peak vertical stretch {100 * peak:F2}%");
    Require(!p.Active && peak <= .03 && peak > .005);
}
foreach (var (duration, z) in new[] { (Toggle, .88), (Segment, .88), (Expand, .815), (Fold, .815) })
{
    var a = new Axis();
    a.Aim(1);
    int t = 0, t90 = 0;
    double peak = 0;
    while (a.Active && t++ < 2000)
    {
        a.Step(.001, duration, z);
        if (a.X >= .9 && t90 == 0) t90 = t;
        peak = Math.Max(peak, a.X);
    }
    Require(!a.Active && t90 < duration && peak < 1.04);
    Console.WriteLine($"token {duration} ms: 90% at {t90} ms, peak +{100 * (peak-1):F2}%, sleep {t} ms");
}
var channels = Enumerable.Range(0, 40).Select(_ => new Axis()).ToArray();
var timer = new Stopwatch();
for (int pass = 0; pass < 6; pass++)
{
    timer.Restart();
    long bytes = GC.GetAllocatedBytesForCurrentThread();
    for (int frame = 0; frame < 100000; frame++)
        foreach (var axis in channels)
        {
            axis.Aim((frame / 8) % 2);
            axis.Step(1d / 120, Segment, .88);
        }
    long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
    timer.Stop();
    if (pass > 0) Console.WriteLine($"40 axes, us/frame {timer.Elapsed.TotalMilliseconds / 100:F3}, allocated {allocated} B");
}
LiquidChecks.Run();
