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
