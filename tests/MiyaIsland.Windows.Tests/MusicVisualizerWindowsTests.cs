using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiyaIsland.Controls;
using MiyaIsland.Models;
using MiyaIsland.Services;
using Xunit.Abstractions;

namespace MiyaIsland.Windows.Tests;

public sealed class MusicVisualizerWindowsTests(ITestOutputHelper output)
{
    private static readonly VisualizerTheme[] AllThemes =
    [
        VisualizerTheme.Ocean,
        VisualizerTheme.Serenity,
        VisualizerTheme.Sunset,
        VisualizerTheme.Ripple,
        VisualizerTheme.Heartbeat,
        VisualizerTheme.Aurora,
        VisualizerTheme.Spectrum,
        VisualizerTheme.Breathe
    ];

    [Fact]
    public void AllEightThemesRenderCleanlyAcrossAllSurfaceAspectRatiosAndClearOnSilence()
    {
        RunSta(() =>
        {
            var demo = new VisualizerDemoSignal();
            var activeFrame = new VisualizerFrame();
            for (int i = 0; i < 30; i++) demo.Sample(1.0 / 60.0, 1.0, activeFrame);

            var silentFrame = new VisualizerFrame();
            silentFrame.ClearToRest();

            var glass = GlassPalette.Resolve(new AppearanceSettings { GlassPreset = "Smoke" });
            var palette = VisualizerColorResolver.ResolveThemePalette(glass);

            var sizes = new[]
            {
                (Name: "MainIsland", W: 210, H: 42),
                (Name: "MusicPanel", W: 376, H: 220),
                (Name: "FloatingLyrics", W: 560, H: 44)
            };

            foreach (var theme in AllThemes)
            {
                foreach (var (name, w, h) in sizes)
                {
                    var view = new MusicVisualizerView();
                    var options = new VisualizerRenderOptions(true, theme, VisualizerColorMode.Theme, "#FF8B7CFF", 1.0, 1.0, 0.72, 0.72, 60);
                    view.RenderSnapshotForTest(activeFrame, options, palette);
                    var pixels = RenderPixels(view, w, h);
                    int litPixels = CountNonTransparentPixels(pixels);
                    Assert.True(litPixels > 40, $"Theme {theme} on {name} ({w}x{h}) rendered only {litPixels} non-transparent pixels");

                    // Settled silence must render completely transparent (zero fabricated spectrum).
                    view.RenderSnapshotForTest(silentFrame, options, palette);
                    var silentPixels = RenderPixels(view, w, h);
                    Assert.Equal(0, CountNonTransparentPixels(silentPixels));
                }
            }
        });
    }

    [Fact]
    public void WpfVisualizerRenderingMeetsFrameTimeBudgetAcrossAllEightThemes()
    {
        RunSta(() =>
        {
            var demo = new VisualizerDemoSignal();
            var frame = new VisualizerFrame();
            var glass = GlassPalette.Resolve(new AppearanceSettings { GlassPreset = "Smoke" });
            var palette = VisualizerColorResolver.ResolveThemePalette(glass);
            var view = new MusicVisualizerView();

            const int w = 376, h = 220;
            const int framesPerTheme = 24;
            var target = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);

            foreach (var theme in AllThemes)
            {
                var options = new VisualizerRenderOptions(true, theme, VisualizerColorMode.Theme, "#FF8B7CFF", 1.0, 1.0, 0.65, 0.72, 60);
                // Warmup 2 frames.
                for (int i = 0; i < 2; i++)
                {
                    demo.Sample(1.0 / 60.0, 1.0, frame);
                    view.RenderSnapshotForTest(frame, options, palette);
                    view.Measure(new Size(w, h));
                    view.Arrange(new Rect(0, 0, w, h));
                    target.Clear();
                    target.Render(view);
                }

                var sw = Stopwatch.StartNew();
                for (int i = 0; i < framesPerTheme; i++)
                {
                    demo.Sample(1.0 / 60.0, 1.0, frame);
                    view.RenderSnapshotForTest(frame, options, palette);
                    view.UpdateLayout();
                    target.Clear();
                    target.Render(view);
                }
                sw.Stop();
                double avgMs = sw.Elapsed.TotalMilliseconds / framesPerTheme;
                output.WriteLine($"[WPF Software Render] {theme,-10} ({w}x{h}): avg={avgMs:F2} ms/frame");
                // Generous CI ceiling for software RenderTargetBitmap on virtualized runner.
                Assert.True(avgMs < 25.0, $"Theme {theme} software render averaged {avgMs:F2} ms/frame");
            }
        });
    }

    private static byte[] RenderPixels(FrameworkElement element, int width, int height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(element);
        var pixels = new byte[width * height * 4];
        rtb.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    private static int CountNonTransparentPixels(byte[] bgra)
    {
        int count = 0;
        for (int i = 3; i < bgra.Length; i += 4)
            if (bgra[i] > 0) count++;
        return count;
    }

    private static void RunSta(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(45)), "WPF visualizer STA test timed out.");
        failure?.Throw();
    }
}
