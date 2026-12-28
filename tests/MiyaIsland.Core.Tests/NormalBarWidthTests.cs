using MiyaIsland.Models;
using MiyaIsland.Services;

namespace MiyaIsland.Core.Tests;

public class NormalBarWidthTests
{
    [Fact]
    public void DefaultWidthMatchesLegacyCollapsedWidthAndClampsOutOfRangeValues()
    {
        Assert.Equal(210, NormalBarWidthPolicy.DefaultWidth);
        Assert.Equal(210, new AppearanceSettings().NormalBarWidth);
        Assert.Equal(210, AppearanceSettingsMigration.Deserialize("{}").NormalBarWidth);
        Assert.Equal(NormalBarWidthPolicy.MinWidth, AppearanceSettingsMigration.Deserialize("{\"NormalBarWidth\":40}").NormalBarWidth);
        Assert.Equal(NormalBarWidthPolicy.MaxWidth, AppearanceSettingsMigration.Deserialize("{\"NormalBarWidth\":999}").NormalBarWidth);
        Assert.Equal(210, NormalBarWidthPolicy.Clamp(double.NaN));
        Assert.Equal(210, NormalBarWidthPolicy.Clamp(double.PositiveInfinity));
    }

    [Fact]
    public void RightEdgeResizeKeepsLeftEdgePinnedAndClampsAtScreenRight()
    {
        var area = new WorkArea(0, 0, 1920, 1040);
        var grown = NormalBarWidthPolicy.ComputeResize(210, 960, screenDeltaX: 90, fromLeftEdge: false, area, scale: 1.0);
        Assert.Equal(300, grown.Width, 6);
        Assert.Equal(960 - 105, grown.CenterX - grown.Width / 2, 6);

        // Near right screen edge: cannot push right edge past area.Right.
        var nearRight = NormalBarWidthPolicy.ComputeResize(210, 1800, screenDeltaX: 250, fromLeftEdge: false, area, scale: 1.0);
        Assert.Equal(1800 - 105, nearRight.CenterX - nearRight.Width / 2, 6);
        Assert.True(nearRight.CenterX + nearRight.Width / 2 <= area.Right + 1e-6);
        Assert.Equal(225, nearRight.Width, 6);
    }

    [Fact]
    public void LeftEdgeResizeKeepsRightEdgePinnedAndWorksOnMultiMonitorNegativeCoordinates()
    {
        // Secondary monitor to the left of primary: [-1920, 0].
        var leftMonitor = new WorkArea(-1920, 0, 1920, 1040);
        var grown = NormalBarWidthPolicy.ComputeResize(210, -960, screenDeltaX: -80, fromLeftEdge: true, leftMonitor, scale: 1.0);
        Assert.Equal(290, grown.Width, 6);
        Assert.Equal(-960 + 105, grown.CenterX + grown.Width / 2, 6);

        // Dragging further left than monitor's Left boundary clamps cleanly.
        var clamped = NormalBarWidthPolicy.ComputeResize(210, -1800, screenDeltaX: -300, fromLeftEdge: true, leftMonitor, scale: 1.0);
        Assert.Equal(-1800 + 105, clamped.CenterX + clamped.Width / 2, 6);
        Assert.True(clamped.CenterX - clamped.Width / 2 >= leftMonitor.Left - 1e-6);
        Assert.Equal(225, clamped.Width, 6);
    }

    [Fact]
    public void ResizeRespectsIslandScaleAndMinMaxBounds()
    {
        var area = new WorkArea(0, 0, 1920, 1040);
        // At 150% scale, +75 screen DIP = +50 unscaled DIP.
        var scaled = NormalBarWidthPolicy.ComputeResize(210, 960, screenDeltaX: 75, fromLeftEdge: false, area, scale: 1.5);
        Assert.Equal(260, scaled.Width, 6);
        Assert.Equal(960 - 210 * 1.5 / 2, scaled.CenterX - scaled.Width * 1.5 / 2, 6);

        var shrunk = NormalBarWidthPolicy.ComputeResize(210, 960, screenDeltaX: -500, fromLeftEdge: false, area, scale: 1.0);
        Assert.Equal(NormalBarWidthPolicy.MinWidth, shrunk.Width, 6);

        var maxed = NormalBarWidthPolicy.ComputeResize(210, 960, screenDeltaX: 800, fromLeftEdge: false, area, scale: 1.0);
        Assert.Equal(NormalBarWidthPolicy.MaxWidth, maxed.Width, 6);
    }

    [Fact]
    public void CustomWidthPersistsRoundTripThroughAppearanceSettingsService()
    {
        var dir = Path.Combine(Path.GetTempPath(), "miya-bar-width-" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new AppearanceSettingsService(dir);
            var saved = new AppearanceSettings { NormalBarWidth = 312, RestStyle = "Pill" };
            svc.Save(saved);

            var loaded = svc.Load();
            Assert.Equal(312, loaded.NormalBarWidth);
            Assert.Equal("Pill", loaded.RestStyle);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
