using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MiyaIsland.Services;

// CPU contour shared by the WPF clip, highlight and HLSL normal field. Adapted
// from Lucent Obsidian dropletPx / wavePx (MIT, see THIRD-PARTY/Lucent.txt).
internal sealed class LucentProfile
{
    private readonly WriteableBitmap _map;
    private readonly byte[] _row;
    private readonly double[] _lift;
    private bool _hasLift;
    public ImageBrush Brush { get; }

    public LucentProfile(int width)
    {
        _map = new WriteableBitmap(width, 1, 96, 96, PixelFormats.Bgra32, null);
        _row = new byte[width * 4];
        _lift = new double[width];
        Brush = new ImageBrush(_map) { Stretch = Stretch.Fill };
        Upload();
    }

    public static ImageBrush FlatBrush()
    {
        var flat = new ImageBrush(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32,
            null, new byte[] { 0, 128, 128, 255 }, 4));
        flat.Freeze();
        return flat;
    }

    // One quadrant of the rounded lens. Store the vector multiplied by the
    // refraction curve (RG) and the Fresnel weight (B), shared across all frames.
    internal static readonly Lazy<ImageBrush> Meniscus = new(() =>
    {
        const int size = 256;
        var pixels = new byte[size*size*4];
        for (int y = 0; y < size; ++y)
        for (int x = 0; x < size; ++x)
        {
            double length = Math.Sqrt(x*x + y*y);
            double t = Math.Min(1, length / (size-1));
            double rim = 1 - Math.Sqrt(1 - t*t);
            double bend = Math.Pow(rim, 1.85) / Math.Max(1, length);
            int at = (y*size+x)*4;
            pixels[at] = (byte)Math.Round(255 * rim);
            pixels[at+1] = (byte)Math.Round(255 * y * bend);
            pixels[at+2] = (byte)Math.Round(255 * x * bend);
            pixels[at+3] = 255;
        }
        var brush = new ImageBrush(BitmapSource.Create(size, size, 96, 96,
            PixelFormats.Bgra32, null, pixels, size*4));
        brush.Freeze();
        return brush;
    });

    private void Upload()
    {
        for (int i = 0; i < _lift.Length; i++)
        {
            double slope = .5 * (_lift[Math.Min(i + 1, _lift.Length - 1)] - _lift[Math.Max(0, i - 1)]);
            _row[i*4+1] = (byte)DesktopCompat.Clamp(Math.Round(128 + 128 * slope), 0, 255);
            _row[i*4+2] = (byte)DesktopCompat.Clamp(Math.Round(128 + 8 * _lift[i]), 0, 255);
            _row[i*4+3] = 255;
        }
        _map.WritePixels(new Int32Rect(0, 0, _map.PixelWidth, 1), _row, _row.Length, 0);
    }

    internal double LiftAt(double x)
    {
        double pos = DesktopCompat.Clamp(x - .5, 0, _lift.Length - 1);
        int a = (int)pos;
        return _lift[a] + (_lift[Math.Min(a + 1, _lift.Length - 1)] - _lift[a]) * (pos - a);
    }

    public Geometry Draw(Rect box, double radius, double cursor, double strength, double lean, double peak, double time)
    {
        var r = DesktopCompat.Clamp(radius, 0, Math.Min(box.Width, box.Height) * .5);
        // Music modulates an active hover only. Never leave a residual normal
        // in the shader after returning to the exact rounded rectangle.
        if (strength <= 0)
        {
            if (_hasLift)
            {
                Array.Clear(_lift,0,_lift.Length);
                Upload();
                _hasLift = false;
            }
            return new RectangleGeometry(box, r, r);
        }
        _hasLift = true;
        Array.Clear(_lift,0,_lift.Length);
        double sigma = DesktopCompat.Clamp(box.Width * .115, 8, 32);
        double scale = Math.Min(1, box.Width / 105);
        for (int i = Math.Max(0, (int)box.Left); i < Math.Min(_lift.Length, box.Right); ++i)
        {
            double x = i + .5, dx = x - cursor;
            double u = dx / (sigma * (1 - .3 * lean * Math.Tanh(1.5 * dx / sigma)));
            double bead = 8.5 * Math.Exp(-.5*u*u);
            double wave = 0;
            if (peak > 0)
            {
                double ax = Math.Abs(x - box.Left - box.Width / 2);
                double a = .5 + .5 * Math.Sin(ax / 12 - time * 5.2);
                double b = .5 + .5 * Math.Sin(ax / 24 + time * 3.1);
                wave = peak * 6 * (.6*a*a + .4*b);
            }
            double t = DesktopCompat.Clamp(Math.Min(x-box.Left, box.Right-x) / Math.Max(r, 1), 0, 1);
            // A positive crest only. Its shoulders never indent the rim.
            _lift[i] = scale * t*t*(3-2*t) * 7 * Math.Tanh((bead*strength*.8 + wave) / 7);
        }
        Upload();

        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(box.Left, box.Top+r), true, true);
            void Top(double x, double inset) => path.LineTo(new Point(x, box.Top + inset - LiftAt(x)), true, true);
            for (int i = 1; i <= 16; ++i)
            {
                double a = i * Math.PI / 32;
                Top(box.Left + r*(1-Math.Cos(a)), r*(1-Math.Sin(a)));
            }
            for (double x = box.Left+r+2; x < box.Right-r; x += 2) Top(x, 0);
            for (int i = 0; i <= 16; ++i)
            {
                double a = i * Math.PI / 32;
                Top(box.Right - r*(1-Math.Sin(a)), r*(1-Math.Cos(a)));
            }
            path.LineTo(new Point(box.Right,box.Bottom-r), true, true);
            path.ArcTo(new Point(box.Right-r,box.Bottom), new Size(r,r), 0, false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(box.Left+r,box.Bottom), true, true);
            path.ArcTo(new Point(box.Left,box.Bottom-r), new Size(r,r), 0, false, SweepDirection.Clockwise, true, true);
        }
        geometry.Freeze();
        return geometry;
    }
}
