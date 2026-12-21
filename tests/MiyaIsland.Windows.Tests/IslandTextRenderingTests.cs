using System.Windows;
using System.Windows.Media;
using MiyaIsland.Controls;
using MiyaIsland.Models;
namespace MiyaIsland.Windows.Tests;

// Plan B: outlines only where glyphs are physically large enough. The
// decision is a pure function of FontSize x PixelsPerDip x effective visual
// scale, so the whole system-scaling x island-size matrix is testable
// without a real monitor. What these cannot prove is how Miya Round's
// hinting looks — that is the 1080p / 3.1K real-device comparison.
public class IslandTextRenderingTests
{
    private static bool Auto(double font, double system, double island = 1) =>
        IslandText.UseOutline(IslandTextMode.Auto, font, system, island);

    [Fact]
    public void BodyTextSwitchesByPhysicalSizeNotSystemPercentageAlone()
    {
        // 14 DIP body/button text, island at 100%
        Assert.False(Auto(14, 1.00));   // 14.0px grayscale
        Assert.False(Auto(14, 1.25));   // 17.5px grayscale
        Assert.True(Auto(14, 1.50));    // 21.0px outline
        Assert.True(Auto(14, 2.00));    // 28.0px outline
        // Same 100% system scaling, bigger island: glyphs really are bigger
        Assert.False(Auto(14, 1.00, 0.70));
        Assert.False(Auto(14, 1.00, 1.00));
        Assert.True(Auto(14, 1.00, 1.30));  // 18.2px
        Assert.True(Auto(14, 1.00, 1.60));  // 22.4px
        // High-DPI screen but island shrunk: physical size wins over the badge
        Assert.False(Auto(14, 1.50, 0.70)); // 14.7px
        Assert.True(Auto(14, 2.00, 0.70));  // 19.6px
        Assert.False(Auto(14, 1.25, 0.70));
        Assert.True(Auto(14, 1.25, 1.60));  // 28.0px
    }

    [Fact]
    public void SmallAndLargeTextFollowTheSameThreshold()
    {
        Assert.False(Auto(11, 1.00));
        Assert.False(Auto(11, 1.50));   // 16.5px
        Assert.True(Auto(11, 2.00));    // 22.0px
        Assert.False(Auto(12, 1.25));   // 15.0px hints
        Assert.True(Auto(12, 1.50));    // exactly 18.0px
        Assert.True(Auto(18, 1.00));    // lyrics keep outlines at 100%
        Assert.False(Auto(18, 1.00, 0.70)); // 12.6px on a shrunk island
        Assert.False(Auto(24, 1.00, 0.70)); // 16.8px: even a title hints when shrunk that far
        Assert.True(Auto(24, 1.00));
    }

    [Fact]
    public void ManualModesAlwaysWin()
    {
        foreach (var system in new[] { 1d, 1.25, 1.5, 2d })
        foreach (var island in new[] { 0.70, 1d, 1.30, 1.60 })
        {
            Assert.True(IslandText.UseOutline(IslandTextMode.Outline, 11, system, island));
            Assert.False(IslandText.UseOutline(IslandTextMode.Grayscale, 24, system, island));
        }
    }

    [Fact]
    public void OldSettingsMigrateWithoutLosingAnExplicitChoice()
    {
        Assert.Equal("Auto", new AppearanceSettings().EffectiveTextStrokeMode);
        Assert.Equal("Grayscale", new AppearanceSettings { UseOutlineText = false }.EffectiveTextStrokeMode);
        Assert.Equal("Outline", new AppearanceSettings { TextStrokeMode = "Outline", UseOutlineText = false }.EffectiveTextStrokeMode);
        Assert.Equal("Auto", new AppearanceSettings { TextStrokeMode = "nonsense" }.EffectiveTextStrokeMode);
    }

    [Fact]
    public void EffectiveScaleUsesTheCompressedAxis()
    {
        Assert.Equal(1.6, IslandText.EffectiveScale(new Matrix(1.6, 0, 0, 1.6, 40, 9)), 6);
        Assert.Equal(0.7, IslandText.EffectiveScale(new Matrix(1.6, 0, 0, 0.7, 0, 0)), 6);
        Assert.Equal(1, IslandText.EffectiveScale(Matrix.Identity), 6);
    }

    [Fact]
    public void OriginSnapsToWholeDevicePixelsInRootSpace()
    {
        // 100%: half-pixel baseline lands on a whole pixel
        var snapped = IslandText.SnapOriginToDevicePixels(new Point(0.4, 10.5), Matrix.Identity, 1.0);
        Assert.Equal(0, snapped.X, 6);
        Assert.True(snapped.Y is 10 or 11);
        // 150% system x 130% island, offset parent: root-space result must be
        // a whole device pixel even though local coordinates stay fractional
        var toRoot = new Matrix(1.3, 0, 0, 1.3, 37.25, 12.75);
        var local = IslandText.SnapOriginToDevicePixels(new Point(0, 9.37), toRoot, 1.5);
        var root = toRoot.Transform(local);
        Assert.Equal(Math.Round(root.X * 1.5), root.X * 1.5, 6);
        Assert.Equal(Math.Round(root.Y * 1.5), root.Y * 1.5, 6);
    }
}
