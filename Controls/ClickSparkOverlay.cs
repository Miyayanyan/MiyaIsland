using System.Windows;
using System.Windows.Media;
using MiyaIsland.Services;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace MiyaIsland.Controls;

/// <summary>
/// Lightweight hardware-accelerated overlay for delicate click sparks and liquid-drag tether neck.
/// Uses pre-allocated pools and unhooks CompositionTarget.Rendering immediately when idle (0% CPU).
/// </summary>
public sealed class ClickSparkOverlay : FrameworkElement
{
    private const int MaxSparks = 48;

    private struct Spark
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double Life;
        public double Duration;
        public double Length;
        public Color Color;
    }

    private readonly VisualCollection _visuals;
    private readonly DrawingVisual _visual = new();
    private readonly Spark[] _sparks = new Spark[MaxSparks];
    private readonly SolidColorBrush[] _brushes = new SolidColorBrush[MaxSparks];
    private readonly Pen[] _pens = new Pen[MaxSparks];
    private readonly SolidColorBrush _tetherBrush = new(Color.FromArgb(168, 32, 26, 52));

    private int _count;
    private bool _rendering;
    private TimeSpan? _lastTime;
    private uint _rng = 0x6D2B79F5u;

    // Liquid drag tether state (drawn while pulling down from top-docked bezel)
    private bool _tetherVisible;
    private double _tetherCenterX;
    private double _tetherTopY;
    private double _tetherBottomY;
    private double _tetherBodyWidth;
    private double _tetherFactor;
    private bool _tetherLight;

    public bool IsAnimating => _rendering;

    public ClickSparkOverlay()
    {
        for (int i = 0; i < MaxSparks; i++)
        {
            _brushes[i] = new SolidColorBrush(Colors.White);
            _pens[i] = new Pen(_brushes[i], 1.5)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
        }

        _visuals = new VisualCollection(this) { _visual };
        IsHitTestVisible = false;
        UseLayoutRounding = false;
        SnapsToDevicePixels = false;
        Unloaded += (_, _) => Stop();
    }

    protected override int VisualChildrenCount => _visuals?.Count ?? 0;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    public void Emit(Point origin, int count = 9, bool warmAccent = false, bool lightGlass = false)
    {
        if (Visibility != Visibility.Visible) return;
        count = DesktopCompat.Clamp(count, 4, 14);
        Color baseColor = lightGlass
            ? (warmAccent ? Color.FromRgb(142, 114, 232) : Color.FromRgb(106, 154, 236))
            : (warmAccent ? Color.FromRgb(255, 186, 224) : Color.FromRgb(210, 234, 255));

        for (int i = 0; i < count; i++)
        {
            if (_count >= MaxSparks)
            {
                // Recycle oldest spark
                Array.Copy(_sparks, 1, _sparks, 0, MaxSparks - 1);
                _count = MaxSparks - 1;
            }
            double angle = (Math.PI * 2.0 * i) / count + (NextDouble() - 0.5) * 0.36;
            double speed = 44.0 + NextDouble() * 54.0;
            _sparks[_count++] = new Spark
            {
                X = origin.X,
                Y = origin.Y,
                Vx = Math.Cos(angle) * speed,
                Vy = Math.Sin(angle) * speed,
                Life = 0,
                Duration = 0.34 + NextDouble() * 0.14,
                Length = 4.2 + NextDouble() * 4.2,
                Color = baseColor
            };
        }

        EnsureRendering();
        RenderNow();
    }

    public void SetLiquidTether(bool visible, double centerX, double topY, double bottomY, double bodyWidth, double pullFactor, bool lightGlass)
    {
        _tetherVisible = visible && bottomY > topY + 1.5;
        _tetherCenterX = centerX;
        _tetherTopY = topY;
        _tetherBottomY = bottomY;
        _tetherBodyWidth = bodyWidth;
        _tetherFactor = DesktopCompat.Clamp(pullFactor, 0, 1);
        _tetherLight = lightGlass;
        if (_tetherVisible || _count > 0) RenderNow();
        else Clear();
    }

    public void Clear()
    {
        _count = 0;
        _tetherVisible = false;
        Stop();
        using (_visual.RenderOpen()) { }
    }

    private void EnsureRendering()
    {
        if (_rendering) return;
        _rendering = true;
        _lastTime = null;
        CompositionTarget.Rendering += OnRendering;
    }

    private void Stop()
    {
        if (!_rendering) return;
        CompositionTarget.Rendering -= OnRendering;
        _rendering = false;
        _lastTime = null;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (_lastTime == now) return;
        double dt = _lastTime is TimeSpan last
            ? DesktopCompat.Clamp((now - last).TotalSeconds, 0.001, 0.04)
            : 1.0 / 60.0;
        _lastTime = now;

        for (int i = _count - 1; i >= 0; i--)
        {
            _sparks[i].Life += dt / _sparks[i].Duration;
            if (_sparks[i].Life >= 1.0)
                _sparks[i] = _sparks[--_count];
        }

        RenderNow();

        if (_count == 0)
        {
            Stop();
            if (!_tetherVisible)
                using (_visual.RenderOpen()) { }
        }
    }

    private void RenderNow()
    {
        using var dc = _visual.RenderOpen();

        if (_tetherVisible)
        {
            double k = _tetherFactor;
            double neckW = _tetherBodyWidth * (0.42 - 0.26 * k);
            double midY = _tetherTopY + (_tetherBottomY - _tetherTopY) * 0.56;
            byte a = (byte)DesktopCompat.Clamp((int)Math.Round((_tetherLight ? 0.62 - 0.26 * k : 0.72 - 0.26 * k) * 255.0), 0, 255);
            _tetherBrush.Color = _tetherLight ? Color.FromArgb(a, 240, 244, 255) : Color.FromArgb(a, 28, 24, 46);

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(_tetherCenterX - neckW * 1.32, _tetherTopY), isFilled: true, isClosed: true);
                ctx.QuadraticBezierTo(
                    new Point(_tetherCenterX - neckW * 0.52, midY),
                    new Point(_tetherCenterX - neckW * 0.88, _tetherBottomY),
                    isStroked: false, isSmoothJoin: true);
                ctx.LineTo(new Point(_tetherCenterX + neckW * 0.88, _tetherBottomY), isStroked: false, isSmoothJoin: false);
                ctx.QuadraticBezierTo(
                    new Point(_tetherCenterX + neckW * 0.52, midY),
                    new Point(_tetherCenterX + neckW * 1.32, _tetherTopY),
                    isStroked: false, isSmoothJoin: true);
            }
            geo.Freeze();
            dc.DrawGeometry(_tetherBrush, null, geo);
        }

        for (int i = 0; i < _count; i++)
        {
            ref readonly var s = ref _sparks[i];
            double ease = 1.0 - Math.Pow(1.0 - s.Life, 2.2);
            double cx = s.X + s.Vx * ease * 0.40;
            double cy = s.Y + s.Vy * ease * 0.40;
            double alpha = Math.Pow(1.0 - s.Life, 1.65) * 0.90;
            if (alpha <= 0.02) continue;

            double len = s.Length * (1.0 - s.Life * 0.52);
            double mag = Math.Sqrt(s.Vx * s.Vx + s.Vy * s.Vy);
            if (mag < 0.001) mag = 1.0;
            double dx = (s.Vx / mag) * len * 0.5;
            double dy = (s.Vy / mag) * len * 0.5;

            _brushes[i].Color = Color.FromArgb((byte)(alpha * 255.0), s.Color.R, s.Color.G, s.Color.B);
            _pens[i].Thickness = 1.55 * (1.0 - s.Life * 0.40);
            dc.DrawLine(_pens[i], new Point(cx - dx, cy - dy), new Point(cx + dx, cy + dy));
        }
    }

    private double NextDouble()
    {
        uint x = _rng;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rng = x == 0 ? 0x6D2B79F5u : x;
        return (x & 0x00FFFFFFu) / 16777216.0;
    }
}
