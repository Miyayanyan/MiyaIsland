using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using MiyaIsland.Services;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace MiyaIsland.Controls;

/// <summary>
/// Pure native WPF geometry & micro-interaction helpers:
/// concave-shoulder notch geometry, blur/decrypt text reveal, icon morph swap,
/// cover pulse, animated list rows, and pointer-tracking border glow.
/// </summary>
public static class MicroInteractions
{
    private const string DecryptGlyphs = "·∘✧○◇◦∆≈∗";

    private sealed class DecryptState
    {
        public DispatcherTimer? Timer;
        public int Generation;
    }

    private static readonly ConditionalWeakTable<IslandText, DecryptState> DecryptStates = new();

    /// <summary>
    /// Builds a closed StreamGeometry for a top-docked notch with smooth concave top shoulders
    /// and rounded bottom corners, or falls back to a rounded capsule when EarRadius &lt;= 0.4.
    /// </summary>
    public static StreamGeometry CreateNotchGeometry(double x, double y, TopDockGeometry geo)
    {
        double w = geo.BodyWidth;
        double h = geo.Height;
        double e = geo.EarRadius;
        double rb = geo.BottomRadius;
        double totalW = geo.TotalWidth;

        var result = new StreamGeometry();
        using (var ctx = result.Open())
        {
            if (e > 0.4)
            {
                var earArc = new Size(e, e);
                var botArc = new Size(rb, rb);
                ctx.BeginFigure(new Point(x, y), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(x + totalW, y), isStroked: true, isSmoothJoin: false);
                ctx.ArcTo(new Point(x + totalW - e, y + e), earArc, 0, false, SweepDirection.Counterclockwise, true, true);
                ctx.LineTo(new Point(x + totalW - e, y + h - rb), isStroked: true, isSmoothJoin: false);
                ctx.ArcTo(new Point(x + totalW - e - rb, y + h), botArc, 0, false, SweepDirection.Clockwise, true, true);
                ctx.LineTo(new Point(x + e + rb, y + h), isStroked: true, isSmoothJoin: false);
                ctx.ArcTo(new Point(x + e, y + h - rb), botArc, 0, false, SweepDirection.Clockwise, true, true);
                ctx.LineTo(new Point(x + e, y + e), isStroked: true, isSmoothJoin: false);
                ctx.ArcTo(new Point(x, y), earArc, 0, false, SweepDirection.Counterclockwise, true, true);
            }
            else
            {
                var botArc = new Size(rb, rb);
                ctx.BeginFigure(new Point(x, y), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(x + w, y), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(new Point(x + w, y + h - rb), isStroked: true, isSmoothJoin: false);
                ctx.ArcTo(new Point(x + w - rb, y + h), botArc, 0, false, SweepDirection.Clockwise, true, true);
                ctx.LineTo(new Point(x + rb, y + h), isStroked: true, isSmoothJoin: false);
                ctx.ArcTo(new Point(x, y + h - rb), botArc, 0, false, SweepDirection.Clockwise, true, true);
            }
        }
        result.Freeze();
        return result;
    }

    /// <summary>
    /// Builds an open rim path tracing the concave shoulders, sides, and bottom edge
    /// while leaving the flush top edge unstroked so it fuses seamlessly with the screen bezel.
    /// </summary>
    public static StreamGeometry CreateNotchRimGeometry(double x, double y, TopDockGeometry geo, double inset = 0.65)
    {
        double w = geo.BodyWidth;
        double h = geo.Height;
        double e = geo.EarRadius;
        double rb = Math.Max(2.0, geo.BottomRadius - inset);
        double totalW = geo.TotalWidth;

        var result = new StreamGeometry();
        using (var ctx = result.Open())
        {
            if (e > 0.4)
            {
                var earArc = new Size(e, e);
                var botArc = new Size(rb, rb);
                ctx.BeginFigure(new Point(x + totalW - inset, y + inset), isFilled: false, isClosed: false);
                ctx.ArcTo(new Point(x + totalW - e - inset, y + e + inset), earArc, 0, false, SweepDirection.Counterclockwise, true, true);
                ctx.LineTo(new Point(x + totalW - e - inset, y + h - rb - inset), isStroked: true, isSmoothJoin: false);
                ctx.ArcTo(new Point(x + totalW - e - rb - inset, y + h - inset), botArc, 0, false, SweepDirection.Clockwise, true, true);
                ctx.LineTo(new Point(x + e + rb + inset, y + h - inset), isStroked: true, isSmoothJoin: false);
                ctx.ArcTo(new Point(x + e + inset, y + h - rb - inset), botArc, 0, false, SweepDirection.Clockwise, true, true);
                ctx.LineTo(new Point(x + e + inset, y + e + inset), isStroked: true, isSmoothJoin: false);
                ctx.ArcTo(new Point(x + inset, y + inset), earArc, 0, false, SweepDirection.Counterclockwise, true, true);
            }
            else
            {
                var botArc = new Size(rb, rb);
                ctx.BeginFigure(new Point(x + w - inset, y + inset), isFilled: false, isClosed: false);
                ctx.LineTo(new Point(x + w - inset, y + h - rb - inset), isStroked: true, isSmoothJoin: false);
                ctx.ArcTo(new Point(x + w - rb - inset, y + h - inset), botArc, 0, false, SweepDirection.Clockwise, true, true);
                ctx.LineTo(new Point(x + rb + inset, y + h - inset), isStroked: true, isSmoothJoin: false);
                ctx.ArcTo(new Point(x + inset, y + h - rb - inset), botArc, 0, false, SweepDirection.Clockwise, true, true);
                ctx.LineTo(new Point(x + inset, y + inset), isStroked: true, isSmoothJoin: false);
            }
        }
        result.Freeze();
        return result;
    }

    /// <summary>
    /// Animates text updates using either soft Blur reveal, delicate frosted Decrypt shimmer,
    /// or instant assignment when reduced motion or "None" mode is active.
    /// Clears any temporary BlurEffect immediately on completion to preserve crisp Miya Round strokes.
    /// </summary>
    public static void RevealText(IslandText target, string finalText, string mode, bool reduced)
    {
        var state = DecryptStates.GetOrCreateValue(target);
        state.Timer?.Stop();
        state.Generation++;

        if (reduced || mode == "None" || string.IsNullOrEmpty(finalText))
        {
            target.BeginAnimation(UIElement.OpacityProperty, null);
            target.Opacity = 1;
            target.Effect = null;
            if (target.RenderTransform is TranslateTransform tt) { tt.BeginAnimation(TranslateTransform.YProperty, null); tt.Y = 0; }
            target.Text = finalText;
            return;
        }

        if (mode == "Decrypt")
        {
            int gen = state.Generation;
            int len = finalText.Length;
            int totalSteps = Math.Min(16, Math.Max(7, len + 4));
            int step = 0;
            var chars = new char[len];

            state.Timer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(24) };
            EventHandler? handler = null;
            handler = (_, _) =>
            {
                if (state.Generation != gen)
                {
                    state.Timer.Stop();
                    if (handler is not null) state.Timer.Tick -= handler;
                    return;
                }
                step++;
                int reveal = (int)Math.Floor((double)step / totalSteps * len);
                for (int i = 0; i < len; i++)
                {
                    char c = finalText[i];
                    if (i < reveal || char.IsWhiteSpace(c)) chars[i] = c;
                    else if (i < reveal + 3) chars[i] = DecryptGlyphs[(step + i * 3) % DecryptGlyphs.Length];
                    else chars[i] = '·';
                }
                target.Text = step >= totalSteps ? finalText : new string(chars);
                if (step >= totalSteps)
                {
                    state.Timer.Stop();
                    if (handler is not null) state.Timer.Tick -= handler;
                }
            };
            state.Timer.Tick += handler;
            target.Opacity = 1;
            target.Effect = null;
            state.Timer.Start();
            handler(null, EventArgs.Empty);
            return;
        }

        // Default: soft Blur + upward glide reveal (auto-detaches BlurEffect when done)
        target.Text = finalText;
        int blurGen = state.Generation;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(235);

        if (target.RenderTransform is not TranslateTransform shift)
        {
            shift = new TranslateTransform();
            target.RenderTransform = shift;
        }
        var shiftAnim = WithHighRefresh(new DoubleAnimation(4.5, 0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        shift.BeginAnimation(TranslateTransform.YProperty, shiftAnim);
        shift.Y = 0;

        var fadeAnim = WithHighRefresh(new DoubleAnimation(0.18, 1, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        target.BeginAnimation(UIElement.OpacityProperty, fadeAnim);
        target.Opacity = 1;

        var blur = new BlurEffect { Radius = 5.0, RenderingBias = RenderingBias.Performance };
        target.Effect = blur;
        var blurAnim = WithHighRefresh(new DoubleAnimation(5.0, 0.0, dur) { EasingFunction = ease });
        blurAnim.Completed += (_, _) =>
        {
            if (state.Generation == blurGen && ReferenceEquals(target.Effect, blur))
                target.Effect = null;
        };
        blur.BeginAnimation(BlurEffect.RadiusProperty, blurAnim);
    }

    public static void PulseCover(UIElement cover, bool reduced)
    {
        if (reduced) return;
        if (cover.RenderTransform is not ScaleTransform scale)
        {
            scale = new ScaleTransform(1, 1);
            cover.RenderTransform = scale;
            cover.RenderTransformOrigin = new Point(0.5, 0.5);
        }
        var ease = new SpringEase { DampingRatio = 0.72, AngularFrequency = 14.0 };
        var dur = TimeSpan.FromMilliseconds(320);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, WithHighRefresh(new DoubleAnimation(0.86, 1.0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop }));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, WithHighRefresh(new DoubleAnimation(0.86, 1.0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop }));
    }

    public static void MorphIcon(UIElement icon, bool reduced)
    {
        if (reduced) return;
        if (icon.RenderTransform is not TransformGroup group || group.Children.Count < 2 ||
            group.Children[0] is not ScaleTransform scale || group.Children[1] is not RotateTransform rot)
        {
            scale = new ScaleTransform(1, 1);
            rot = new RotateTransform(0);
            group = new TransformGroup { Children = { scale, rot } };
            icon.RenderTransform = group;
            icon.RenderTransformOrigin = new Point(0.5, 0.5);
        }

        var ease = new SpringEase { DampingRatio = 0.74, AngularFrequency = 15.0 };
        var dur = TimeSpan.FromMilliseconds(260);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, WithHighRefresh(new DoubleAnimation(0.56, 1.0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop }));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, WithHighRefresh(new DoubleAnimation(0.56, 1.0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop }));
        rot.BeginAnimation(RotateTransform.AngleProperty, WithHighRefresh(new DoubleAnimation(-26.0, 0.0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop }));
        icon.BeginAnimation(UIElement.OpacityProperty, WithHighRefresh(new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop }));
    }

    public static void AnimateListEntry(FrameworkElement row, int index, bool reduced)
    {
        if (reduced || index > 8) return;
        var delay = TimeSpan.FromMilliseconds(Math.Min(index * 24, 160));
        var dur = TimeSpan.FromMilliseconds(210);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (row.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            row.RenderTransform = tt;
        }
        tt.Y = 6;
        row.Opacity = 0;

        var fade = WithHighRefresh(new DoubleAnimation(0, 1, dur) { BeginTime = delay, EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        fade.Completed += (_, _) => row.Opacity = 1;
        var slide = WithHighRefresh(new DoubleAnimation(6, 0, dur) { BeginTime = delay, EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        slide.Completed += (_, _) => tt.Y = 0;
        row.BeginAnimation(UIElement.OpacityProperty, fade);
        tt.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private static T WithHighRefresh<T>(T timeline) where T : Timeline
    {
        Timeline.SetDesiredFrameRate(timeline, 120);
        return timeline;
    }

    /// <summary>
    /// Attaches a zero-idle-CPU, frame-throttled pointer-tracking glass border glow
    /// to a host surface and overlay Border. Never restarts opacity animations per MouseMove.
    /// </summary>
    public static void AttachPointerBorderGlow(
        FrameworkElement hitSurface,
        Border glowOverlay,
        Func<bool> isEnabled,
        Func<bool> isLightSurface)
    {
        var borderBrush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            RadiusX = 115,
            RadiusY = 115,
            GradientStops = new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(195, 224, 238, 255), 0.0),
                new GradientStop(Color.FromArgb(88, 178, 152, 255), 0.45),
                new GradientStop(Color.FromArgb(0, 178, 152, 255), 1.0)
            }
        };
        var fillBrush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            RadiusX = 135,
            RadiusY = 135,
            GradientStops = new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(30, 255, 255, 255), 0.0),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0)
            }
        };

        glowOverlay.BorderBrush = borderBrush;
        glowOverlay.Background = fillBrush;
        glowOverlay.Opacity = 0;

        bool isGlowing = false;
        bool? lastLight = null;
        Point lastPt = new(double.NaN, double.NaN);
        long lastMoveTick = 0;
        long minIntervalTicks = Math.Max(1, System.Diagnostics.Stopwatch.Frequency / 80); // ~12.5 ms cap

        void FadeOut(bool instant)
        {
            if (!isGlowing && glowOverlay.Opacity <= 0.005) return;
            isGlowing = false;
            lastPt = new Point(double.NaN, double.NaN);
            if (instant)
            {
                glowOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                glowOverlay.Opacity = 0;
            }
            else
            {
                glowOverlay.BeginAnimation(UIElement.OpacityProperty,
                    WithHighRefresh(new DoubleAnimation(0, TimeSpan.FromMilliseconds(200))));
            }
        }

        hitSurface.MouseMove += (_, e) =>
        {
            if (!isEnabled())
            {
                FadeOut(instant: true);
                return;
            }

            long nowTick = System.Diagnostics.Stopwatch.GetTimestamp();
            var pt = e.GetPosition(glowOverlay);
            if (isGlowing)
            {
                if (nowTick - lastMoveTick < minIntervalTicks) return;
                double dx = pt.X - lastPt.X;
                double dy = pt.Y - lastPt.Y;
                if ((dx * dx + dy * dy) < 6.25) return; // < 2.5 DIP jitter skip
            }

            lastMoveTick = nowTick;
            lastPt = pt;
            borderBrush.Center = borderBrush.GradientOrigin = pt;
            fillBrush.Center = fillBrush.GradientOrigin = pt;

            bool light = isLightSurface();
            if (lastLight != light)
            {
                lastLight = light;
                borderBrush.GradientStops[0].Color = light ? Color.FromArgb(220, 255, 255, 255) : Color.FromArgb(185, 222, 236, 255);
                borderBrush.GradientStops[1].Color = light ? Color.FromArgb(92, 146, 176, 245) : Color.FromArgb(82, 184, 154, 255);
                fillBrush.GradientStops[0].Color = light ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(26, 230, 226, 255);
            }

            if (!isGlowing)
            {
                isGlowing = true;
                glowOverlay.BeginAnimation(UIElement.OpacityProperty,
                    WithHighRefresh(new DoubleAnimation(1, TimeSpan.FromMilliseconds(160))));
            }
        };

        hitSurface.MouseLeave += (_, _) => FadeOut(instant: false);
    }
}
