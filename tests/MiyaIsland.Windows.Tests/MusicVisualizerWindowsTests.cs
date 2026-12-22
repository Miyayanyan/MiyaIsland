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
                (Name: "MainIsland", Surface: VisualizerSurface.MainIsland, W: 210, H: 42),
                (Name: "MusicPanel", Surface: VisualizerSurface.MusicPanel, W: 376, H: 220),
                (Name: "FloatingLyrics", Surface: VisualizerSurface.FloatingLyrics, W: 560, H: 44)
            };

            foreach (var theme in AllThemes)
            {
                foreach (var (name, surface, w, h) in sizes)
                {
                    var view = new MusicVisualizerView { Surface = surface };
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
    public void FloatingLyricsCenterCorridorRemainsReadableOnLightAndDarkGlass()
    {
        RunSta(() =>
        {
            var demo = new VisualizerDemoSignal();
            var activeFrame = new VisualizerFrame();
            for (int i = 0; i < 30; i++) demo.Sample(1.0 / 60.0, 1.0, activeFrame);

            const int w = 560, h = 44;
            var presets = new[] { "Smoke", "Milk" };
            foreach (var preset in presets)
            {
                var glass = GlassPalette.Resolve(new AppearanceSettings { GlassPreset = preset });
                var palette = VisualizerColorResolver.ResolveThemePalette(glass);

                foreach (var theme in AllThemes)
                {
                    var view = new MusicVisualizerView { Surface = VisualizerSurface.FloatingLyrics };
                    var options = new VisualizerRenderOptions(true, theme, VisualizerColorMode.Theme, "#FF8B7CFF", 1.0, 1.0, 0.72, 0.72, 60);
                    view.RenderSnapshotForTest(activeFrame, options, palette);
                    var pixels = RenderPixels(view, w, h);

                    // Inspect center lyrics corridor (x in [110, 450], y in [8, 36]):
                    // ensure visualizer stays translucent and never washes out thin Miya Round text with opaque glare.
                    double alphaSum = 0;
                    int opaqueWhiteCount = 0;
                    int sampleCount = 0;
                    for (int y = 8; y < 36; y++)
                    {
                        for (int x = 110; x < 450; x++)
                        {
                            int idx = (y * w + x) * 4;
                            byte b = pixels[idx], g = pixels[idx + 1], r = pixels[idx + 2], a = pixels[idx + 3];
                            alphaSum += a / 255.0;
                            if (a > 225 && r > 225 && g > 225 && b > 225) opaqueWhiteCount++;
                            sampleCount++;
                        }
                    }

                    double avgAlpha = alphaSum / sampleCount;
                    double whiteRatio = (double)opaqueWhiteCount / sampleCount;
                    Assert.True(avgAlpha < 0.76, $"Theme {theme} ({preset}) FloatingLyrics avg alpha too heavy: {avgAlpha:F3}");
                    Assert.True(whiteRatio < 0.02, $"Theme {theme} ({preset}) FloatingLyrics had harsh opaque white glare ratio: {whiteRatio:P2}");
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
            var view = new MusicVisualizerView { Surface = VisualizerSurface.MusicPanel };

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

                long memBefore = GC.GetTotalMemory(false);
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
                long memDeltaKb = Math.Max(0, (GC.GetTotalMemory(false) - memBefore) / 1024);
                double avgMs = sw.Elapsed.TotalMilliseconds / framesPerTheme;
                output.WriteLine($"[WPF Software Render] {theme,-10} ({w}x{h}): avg={avgMs:F2} ms/frame, managedDelta={memDeltaKb} KB");
                // Generous CI ceiling for software RenderTargetBitmap + GPU BlurEffect fallback on virtualized runner.
                Assert.True(avgMs < 30.0, $"Theme {theme} software render averaged {avgMs:F2} ms/frame");
            }
        });
    }

    [Fact]
    public void BackgroundAudioWokeNeverThrowsCrossThreadAndRenderDeviceSelectionPrefersActiveOutput()
    {
        // Verify multi-device render endpoint selection logic (never fabricates on all-silent remote playback).
        var allSilent = new (string Id, string Name, float Peak)[]
        {
            ("dev-default", "Speakers", 0f),
            ("dev-usb", "USB DAC", 0f)
        };
        Assert.Equal("dev-default", AudioVisualizerService.SelectBestRenderDeviceId("dev-default", 0f, allSilent));

        var otherActive = new (string Id, string Name, float Peak)[]
        {
            ("dev-default", "Monitor HDMI", 0f),
            ("dev-headset", "USB Headset", 0.18f)
        };
        Assert.Equal("dev-headset", AudioVisualizerService.SelectBestRenderDeviceId("dev-default", 0f, otherActive));

        var defaultActive = new (string Id, string Name, float Peak)[]
        {
            ("dev-default", "Speakers", 0.09f),
            ("dev-other", "Virtual Cable", 0.25f)
        };
        Assert.Equal("dev-default", AudioVisualizerService.SelectBestRenderDeviceId("dev-default", 0.09f, defaultActive));

        // Verify AudioWoke fired from a background thread (like NAudio's CaptureThread) never throws InvalidOperationException on WPF!
        RunSta(() =>
        {
            using var service = new AudioVisualizerService();
            var view = new MusicVisualizerView(service) { Surface = VisualizerSurface.MusicPanel };
            var window = new Window
            {
                Width = 300,
                Height = 120,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                Content = view
            };

            var loadedFrame = new System.Windows.Threading.DispatcherFrame();
            view.Loaded += (_, _) => loadedFrame.Continue = false;

            try
            {
                window.Show();
                window.Left = window.Top = -20000;
                window.UpdateLayout();

                if (!view.IsLoaded)
                {
                    var guard = new System.Windows.Threading.DispatcherTimer(
                        TimeSpan.FromSeconds(2),
                        System.Windows.Threading.DispatcherPriority.Background,
                        (_, _) => loadedFrame.Continue = false,
                        window.Dispatcher);
                    guard.Start();
                    try { System.Windows.Threading.Dispatcher.PushFrame(loadedFrame); }
                    finally { guard.Stop(); }
                }

                var glass = GlassPalette.Resolve(new AppearanceSettings { GlassPreset = "Smoke" });
                var options = new VisualizerRenderOptions(true, VisualizerTheme.Aurora, VisualizerColorMode.Theme, "#FF8B7CFF", 1.0, 1.0, 0.72, 0.72, 45);
                view.Configure(options, glass, isActive: true, useDemoSignal: false);

                Assert.True(view.IsLoaded, "Expected MusicVisualizerView to be loaded after Window.Show + UpdateLayout");
                Assert.True(view.IsAudioAcquired, "Expected MusicVisualizerView to acquire audio service once loaded and active");

                // Invoke AudioWoke from a non-UI thread (exact NAudio CaptureThread scenario).
                Exception? bgException = null;
                var bg = new Thread(() =>
                {
                    try { service.RaiseAudioWokeForTest(); }
                    catch (Exception ex) { bgException = ex; }
                }) { IsBackground = true };
                bg.Start();
                Assert.True(bg.Join(TimeSpan.FromSeconds(5)));
                Assert.Null(bgException);

                // Pump Normal priority (higher than Render=7) so BeginInvoke wake handler executes
                // and starts the render loop without yet running a silent CI CompositionTarget.Rendering tick.
                var wakeFrame = new System.Windows.Threading.DispatcherFrame();
                window.Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Normal,
                    new Action(() => wakeFrame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(wakeFrame);

                Assert.True(view.IsRendering, "View should wake and start rendering after background AudioWoke signal");
                var diag = service.GetDiagnostics();
                Assert.DoesNotContain("AudioWoke 订阅者异常", diag.RecentLogs);
            }
            finally
            {
                window.Close();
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
