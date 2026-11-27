using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiyaIsland.Services;

namespace MiyaIsland.Windows.Tests;

public class LiquidGlassTests
{
    private const int Width = 160;
    private const int Height = 96;

    [Fact]
    public void ShaderBendsBackdropPixelsAndReactsToThePointer()
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var effect = new LiquidGlassEffect();
                effect.SetLens(new Size(Width, Height), new Rect(20, 12, 120, 72), 20, 0, 0);

                var rising = Backdrop(y => 2 * y);
                var falling = Backdrop(y => 220 - 2 * y);
                var plain = Render(rising);
                var glass = Render(rising, effect);
                Assert.InRange(glass[48 * Width + 80] - plain[48 * Width + 80], -3, 3);

                // At the rim the same displacement brightens a rising ramp and darkens a falling one.
                // A drawn highlight or translucent tint alone cannot do both.
                var rim = 13 * Width + 80;
                Assert.True(glass[rim] > plain[rim] + 10);
                Assert.True(Render(falling, effect)[rim] < Render(falling)[rim] - 4);

                var gray = Backdrop(_ => 96);
                var center = 48 * Width + 80;
                var idle = Render(gray, effect)[center];
                effect.SetPointer(new Point(80, 48), 1);
                var hovered = Render(gray, effect)[center];
                effect.SetPointer(new Point(80, 48), 1.45);
                var pressed = Render(gray, effect)[center];
                Assert.True(hovered > idle + 8);
                Assert.True(pressed > hovered + 3);
                effect.SetPointer(default, 0);
                Assert.Equal(idle, Render(gray, effect)[center]);
            }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The WPF shader render timed out.");
        failure?.Throw();
    }

    private static BitmapSource Backdrop(Func<int, int> rowLuminance)
    {
        var pixels = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        {
            var value = (byte)rowLuminance(y);
            for (var x = 0; x < Width; x++)
            {
                var at = (y * Width + x) * 4;
                pixels[at] = pixels[at + 1] = pixels[at + 2] = value;
                pixels[at + 3] = 255;
            }
        }
        return BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Pbgra32, null, pixels, Width * 4);
    }

    private static byte[] Render(BitmapSource backdrop, LiquidGlassEffect? effect = null)
    {
        var image = new Image { Source = backdrop, Stretch = Stretch.Fill, Effect = effect };
        image.Measure(new Size(Width, Height));
        image.Arrange(new Rect(0, 0, Width, Height));
        var target = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        target.Render(image);
        var pixels = new byte[Width * Height * 4];
        target.CopyPixels(pixels, Width * 4, 0);
        return Enumerable.Range(0, Width * Height).Select(i => pixels[i * 4 + 2]).ToArray();
    }
}
