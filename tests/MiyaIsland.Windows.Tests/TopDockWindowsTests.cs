using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiyaIsland.Controls;
using MiyaIsland.Models;
using MiyaIsland.Services;

namespace MiyaIsland.Windows.Tests;

public sealed class TopDockWindowsTests
{
    [Fact]
    public void NotchGeometryAndRimPathsBuildFrozenNonEmptyContoursAcrossWidths()
    {
        RunSta(() =>
        {
            var cases = new[]
            {
                TopDockPolicy.ComputeGeometry(148, 30, 14, 14),
                TopDockPolicy.ComputeGeometry(228, 34, 14, 16),
                TopDockPolicy.ComputeGeometry(348, 34, 18, 16),
                TopDockPolicy.ComputeGeometry(430, 352, 22, 29),
                TopDockPolicy.ComputeGeometry(228, 34, 0, 16)
            };

            foreach (var geo in cases)
            {
                var fill = MicroInteractions.CreateNotchGeometry(0, 0, geo);
                var rim = MicroInteractions.CreateNotchRimGeometry(0, 0, geo);
                Assert.True(fill.IsFrozen);
                Assert.True(rim.IsFrozen);
                Assert.False(fill.Bounds.IsEmpty);
                Assert.False(rim.Bounds.IsEmpty);
                Assert.InRange(fill.Bounds.Width, geo.TotalWidth - 1.0, geo.TotalWidth + 1.0);
                Assert.InRange(fill.Bounds.Height, geo.Height - 1.0, geo.Height + 1.0);
            }
        });
    }

    [Fact]
    public void ClickSparkOverlayEmitsRendersAndUnhooksOnClear()
    {
        RunSta(() =>
        {
            var overlay = new ClickSparkOverlay { Width = 240, Height = 120 };
            overlay.Measure(new Size(240, 120));
            overlay.Arrange(new Rect(0, 0, 240, 120));
            overlay.UpdateLayout();

            overlay.Emit(new Point(120, 60), count: 10, warmAccent: true, lightGlass: false);
            overlay.SetLiquidTether(true, 120, 0, 28, 220, 0.5, lightGlass: false);
            Assert.True(overlay.IsAnimating);

            var rtb = new RenderTargetBitmap(240, 120, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(overlay);
            var pixels = new byte[240 * 120 * 4];
            rtb.CopyPixels(pixels, 240 * 4, 0);
            int lit = 0;
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] > 0) lit++;
            Assert.True(lit > 30, $"Expected visible tether + spark pixels, got {lit}");

            overlay.Clear();
            Assert.False(overlay.IsAnimating);
        });
    }

    [Fact]
    public void TextRevealModesHandleBlurDecryptAndReduceMotionCleanly()
    {
        RunSta(() =>
        {
            var text = new IslandText();
            MicroInteractions.RevealText(text, "星屑のメロディ", "Blur", reduced: false);
            Assert.Equal("星屑のメロディ", text.Text);

            MicroInteractions.RevealText(text, "FREAKED OUT", "Decrypt", reduced: false);
            Assert.False(string.IsNullOrEmpty(text.Text));

            MicroInteractions.RevealText(text, "stupid song", "Blur", reduced: true);
            Assert.Equal("stupid song", text.Text);
            Assert.Null(text.Effect);
        });
    }

    [Fact]
    public void ScaledDragAndTetherSmoothnessBudget()
    {
        RunSta(() =>
        {
            var area = new WorkArea(0, 0, 2560, 1440);
            var overlay = new ClickSparkOverlay { Width = 478, Height = 400 };
            overlay.Measure(new Size(478, 400));
            overlay.Arrange(new Rect(0, 0, 478, 400));
            overlay.UpdateLayout();

            // Warm up JIT
            for (int i = 0; i < 10; i++)
            {
                var g = TopDockPolicy.ComputeGeometry(430, 352, 16, 29, 1.0 - i * 0.05);
                _ = MicroInteractions.CreateNotchGeometry(0, 0, g);
                _ = MicroInteractions.CreateNotchRimGeometry(0, 0, g);
                overlay.SetLiquidTether(true, 239, 8, 32, 430, i * 0.08, false);
            }

            const int frames = 120;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < frames; i++)
            {
                double pull = (i % 50);
                var drag = TopDockPolicy.EvaluateDrag(
                    area.Center + Math.Sin(i * 0.2) * 18,
                    area.Top + pull,
                    area,
                    altPressed: false,
                    wasDocked: true,
                    pullDownDelta: pull,
                    liquidDragEnabled: true);
                double pullRatio = drag.IsTethered ? drag.PullAmount / TopDockPolicy.DetachPullThreshold : 0;
                var geo = TopDockPolicy.ComputeGeometry(430, 352, 16, 29, 1.0 - pullRatio * 0.78);
                _ = MicroInteractions.CreateNotchGeometry(0, 0, geo);
                _ = MicroInteractions.CreateNotchRimGeometry(0, 0, geo);
                overlay.SetLiquidTether(drag.IsTethered, 239, 8, 32, 430, pullRatio, false);
            }
            sw.Stop();
            overlay.Clear();

            double avgMs = sw.Elapsed.TotalMilliseconds / frames;
            Assert.True(avgMs < 4.0, $"Expected scaled top-dock drag + notch geometry < 4.0 ms/frame, got {avgMs:F3} ms/frame");
        });
    }

    [Fact]
    public void VisualizerInteractionPauseStopsRenderingWithoutDroppingState()
    {
        RunSta(() =>
        {
            var view = new MusicVisualizerView { Width = 430, Height = 352 };
            view.Measure(new Size(430, 352));
            view.Arrange(new Rect(0, 0, 430, 352));
            view.UpdateLayout();

            var opts = new VisualizerRenderOptions(
                Enabled: true,
                Theme: VisualizerTheme.Heartbeat,
                ColorMode: VisualizerColorMode.Custom,
                CustomColor: "#FF8B7CFF",
                Amplitude: 1.0,
                Speed: 1.0,
                Opacity: 0.72,
                Smoothing: 0.7,
                TargetFps: 45);
            view.Configure(opts, ThemeService.Current, isActive: true, useDemoSignal: true);
            view.SetInteractionPaused(true);
            Assert.False(view.IsRendering);
            view.SetInteractionPaused(false);
        });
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "WPF top-dock STA test timed out.");
        failure?.Throw();
    }
}
