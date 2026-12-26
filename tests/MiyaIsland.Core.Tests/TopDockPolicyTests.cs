using MiyaIsland.Models;
using MiyaIsland.Services;

namespace MiyaIsland.Core.Tests;

public sealed class TopDockPolicyTests
{
    [Fact]
    public void ClampHelpersEnforceSafeBoundsAndSanitizeNonFiniteValues()
    {
        Assert.Equal(TopDockPolicy.MinDockWidth, TopDockPolicy.ClampWidth(40));
        Assert.Equal(TopDockPolicy.MaxDockWidth, TopDockPolicy.ClampWidth(900));
        Assert.Equal(228, TopDockPolicy.ClampWidth(double.NaN));

        Assert.Equal(TopDockPolicy.MinDockHeight, TopDockPolicy.ClampHeight(10));
        Assert.Equal(TopDockPolicy.MaxDockHeight, TopDockPolicy.ClampHeight(100));
        Assert.Equal(34, TopDockPolicy.ClampHeight(double.PositiveInfinity));

        Assert.Equal(0, TopDockPolicy.ClampShoulder(-8));
        Assert.Equal(TopDockPolicy.MaxShoulderRadius, TopDockPolicy.ClampShoulder(60));
        Assert.Equal(14, TopDockPolicy.ClampShoulder(double.NaN));
    }

    [Fact]
    public void ComputeGeometryFitsWithinFixedMainWindowCanvasEvenAtMaxWidthAndShoulder()
    {
        var expanded = TopDockPolicy.ComputeGeometry(430, 352, TopDockPolicy.MaxShoulderRadius, 29, dockFactor: 1.0);
        Assert.Equal(22, expanded.EarRadius);
        Assert.True(expanded.TotalWidth <= 478, $"TotalWidth {expanded.TotalWidth} must fit inside 478 DIP canvas");
        Assert.Equal(22, expanded.BodyLeft);
        Assert.Equal(452, expanded.BodyRight);

        // Short height clamps ear radius to <= 48% of height so concave arcs never overlap.
        var thin = TopDockPolicy.ComputeGeometry(148, 26, 22, 13, dockFactor: 1.0);
        Assert.True(thin.EarRadius <= 26 * 0.48 + 0.001);
        Assert.Equal(thin.BodyWidth + 2 * thin.EarRadius, thin.TotalWidth, 5);
    }

    [Fact]
    public void LiquidDragTethersBelowThresholdPopsAboveThresholdAndSnapsNearTopCenter()
    {
        var area = new WorkArea(0, 0, 1920, 1040);

        // Pulling 24 DIP downward from docked state stays tethered with elastic damping.
        var tethered = TopDockPolicy.EvaluateDrag(
            rawCenterX: 1020, rawIslandTop: 24, area,
            altPressed: false, wasDocked: true, pullDownDelta: 24, liquidDragEnabled: true);
        Assert.True(tethered.Docked);
        Assert.True(tethered.IsTethered);
        Assert.False(tethered.JustDetached);
        Assert.InRange(tethered.IslandTop, 6, 12);
        Assert.True(Math.Abs(tethered.CenterX - area.Center) < Math.Abs(1020 - area.Center));

        // Pulling >= 52 DIP pops cleanly off the top edge.
        var popped = TopDockPolicy.EvaluateDrag(
            rawCenterX: 1020, rawIslandTop: 60, area,
            altPressed: false, wasDocked: true, pullDownDelta: 60, liquidDragEnabled: true);
        Assert.False(popped.Docked);
        Assert.False(popped.IsTethered);
        Assert.True(popped.JustDetached);

        // Dragging free near top-center enters magnetic capture zone only when top-dock snap is allowed.
        var snapped = TopDockPolicy.EvaluateDrag(
            rawCenterX: area.Center + 45, rawIslandTop: 18, area,
            altPressed: false, wasDocked: false, pullDownDelta: 0, liquidDragEnabled: true, allowTopDockSnap: true);
        Assert.True(snapped.Docked);
        Assert.True(snapped.NearSnapZone);
        Assert.True(Math.Abs(snapped.CenterX - area.Center) < 30);

        // When Top Dock is turned off (allowTopDockSnap: false), dragging to top-center stays floating.
        var floatingAtTop = TopDockPolicy.EvaluateDrag(
            rawCenterX: area.Center, rawIslandTop: 8, area,
            altPressed: false, wasDocked: false, pullDownDelta: 0, liquidDragEnabled: true, allowTopDockSnap: false);
        Assert.False(floatingAtTop.Docked);
        Assert.False(floatingAtTop.IsTethered);
        Assert.False(floatingAtTop.NearSnapZone);
        Assert.Equal(area.Center, floatingAtTop.CenterX);
        Assert.Equal(8, floatingAtTop.IslandTop);

        // Holding Alt bypasses both liquid tether and top-center magnetic snap.
        var bypassed = TopDockPolicy.EvaluateDrag(
            rawCenterX: area.Center, rawIslandTop: 6, area,
            altPressed: true, wasDocked: true, pullDownDelta: 10, liquidDragEnabled: true);
        Assert.False(bypassed.Docked);
        Assert.False(bypassed.IsTethered);
        Assert.False(bypassed.NearSnapZone);
    }

    [Fact]
    public void CollapsedDensityTiersAndMicroInteractionSettingsRespectReduceMotionAndQuietMode()
    {
        Assert.Equal(0, TopDockPolicy.CollapsedDensityTier(148));
        Assert.Equal(1, TopDockPolicy.CollapsedDensityTier(228));
        Assert.Equal(2, TopDockPolicy.CollapsedDensityTier(348));

        var settings = new AppearanceSettings();
        Assert.True(settings.CanAnimateMicroInteractions());
        Assert.Equal("Blur", settings.EffectiveTextRevealMode);

        settings.TextRevealMode = "Decrypt";
        Assert.Equal("Decrypt", settings.EffectiveTextRevealMode);

        settings.TextRevealMode = "UnknownValue";
        Assert.Equal("Blur", settings.EffectiveTextRevealMode);

        settings.ReduceMotion = true;
        Assert.False(settings.CanAnimateMicroInteractions());

        settings.ReduceMotion = false;
        settings.QuietMode = true;
        Assert.False(settings.CanAnimateMicroInteractions());
    }

    [Fact]
    public void SilkScrollUnfurlAndRollUpFollowTwoPhaseZeroDriftChoreography()
    {
        // Expand start & end boundaries
        var start = TopDockPolicy.EvaluateSilkScroll(0.0, expanding: true);
        Assert.Equal(0.0, start.WidthFactor, 5);
        Assert.Equal(0.0, start.HeightFactor, 5);
        Assert.Equal(1.0, start.CollapsedOpacity, 5);
        Assert.Equal(0.0, start.LipOpacity, 5);

        // Phase 1 (~25%): width has mostly widened while height has barely begun unfurling,
        // and the pinned collapsed rest bar has already faded out to prevent horizontal text drift.
        var phase1 = TopDockPolicy.EvaluateSilkScroll(0.25, expanding: true);
        Assert.True(phase1.WidthFactor > 0.85, $"Expected top axis widened early, got {phase1.WidthFactor}");
        Assert.True(phase1.HeightFactor < 0.35, $"Expected scroll height still early, got {phase1.HeightFactor}");
        Assert.Equal(0.0, phase1.CollapsedOpacity, 5);

        // Phase 2 (~55%): top bands reveal ahead of bottom bands, and scroll bottom lip glows.
        var phase2 = TopDockPolicy.EvaluateSilkScroll(0.55, expanding: true);
        Assert.True(phase2.Band1Opacity >= phase2.Band2Opacity);
        Assert.True(phase2.Band2Opacity >= phase2.Band3Opacity);
        Assert.True(phase2.Band3Opacity >= phase2.Band4Opacity);
        Assert.True(phase2.LipOpacity > 0.4);

        var end = TopDockPolicy.EvaluateSilkScroll(1.0, expanding: true);
        Assert.Equal(1.0, end.WidthFactor, 5);
        Assert.Equal(1.0, end.HeightFactor, 5);
        Assert.Equal(0.0, end.CollapsedOpacity, 5);
        Assert.Equal(1.0, end.Band4Opacity, 5);
        Assert.InRange(end.LipOpacity, 0.0, 0.001);

        // Collapse (~38%): bottom band fades out ahead of rising scroll edge while top axis stays wide.
        var rollUp = TopDockPolicy.EvaluateSilkScroll(0.38, expanding: false);
        Assert.Equal(1.0, rollUp.WidthFactor, 5);
        Assert.True(rollUp.HeightFactor < 0.60);
        Assert.True(rollUp.Band4Opacity < rollUp.Band1Opacity);
        Assert.Equal(0.0, rollUp.CollapsedOpacity, 5);

        // Collapse finished: back to rest width/height, rest bar visible, lip off.
        var collapsed = TopDockPolicy.EvaluateSilkScroll(1.0, expanding: false);
        Assert.Equal(0.0, collapsed.WidthFactor, 5);
        Assert.Equal(0.0, collapsed.HeightFactor, 5);
        Assert.Equal(1.0, collapsed.CollapsedOpacity, 5);
        Assert.Equal(0.0, collapsed.LipOpacity, 5);
    }
}
