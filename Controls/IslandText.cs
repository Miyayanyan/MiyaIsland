using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;

namespace MiyaIsland.Controls;

// Auto survives only so text.1 settings and callers still compile and parse;
// it is an alias for Outline, never a third rendering path.
public enum IslandTextMode { Auto, Outline, Grayscale }

// Keep layout and glyph shaping identical when switching antialiasing paths.
// Only short, read-only labels use vector outlines. No bitmap cache per frame.
//
// Vector outlines (BuildGeometry + DrawGeometry) draw Miya Round's strokes
// at their designed weight, which is the thin look the island is built
// around — at every DPI, not just high DPI. text.1 tried handing small
// physical sizes to WPF native grayscale (DrawText) on the theory that
// hinting would read clearer at 100%/125%, and the owner rejected it on a
// real screen: Miya Round ships without hinting instructions and the
// windows use Ideal formatting anyway, so native text gains no hinting at
// all — only WPF's grayscale gamma/contrast boost, which fattens light
// strokes on the dark glass and makes the whole island look heavier. The
// honest trade-off of outlines at 100% is that a ~1px stroke between pixels
// renders softer and greyer than boosted native text; the pixel-snapped
// baseline below limits that, and thin-but-soft is the owner's explicit
// preference over thick. Grayscale therefore happens only when the user
// picks 原版灰阶 in settings, plus the long-text/surrogate DrawText
// fallback in OnRender. Measurement is identical on both paths, so
// switching never moves layout.
public sealed class IslandText : Control
{
    public static double EffectivePhysicalSize(double fontSize, double pixelsPerDip, double effectiveScale) =>
        fontSize * Math.Max(0, pixelsPerDip) * Math.Max(0, effectiveScale);

    // Size arguments are kept so call sites and tests state the full
    // font x PixelsPerDip x island-scale matrix and prove no combination
    // flips the path any more: physical size must never decide this again.
    public static bool UseOutline(IslandTextMode mode, double fontSize, double pixelsPerDip, double effectiveScale) =>
        mode != IslandTextMode.Grayscale;

    // "Auto" (text.1), empty and anything unknown all land on Outline, so a
    // settings file written by text.1 can never keep anyone in thick text.
    public static IslandTextMode ParseMode(string? value) =>
        value == "Grayscale" ? IslandTextMode.Grayscale : IslandTextMode.Outline;

    public static readonly DependencyProperty ModeProperty = DependencyProperty.RegisterAttached(
        "Mode", typeof(IslandTextMode), typeof(IslandText), new FrameworkPropertyMetadata(IslandTextMode.Outline,
            FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public static void SetMode(DependencyObject root, IslandTextMode mode) => root.SetValue(ModeProperty, mode);
    public static void SetMode(DependencyObject root, string? mode) => root.SetValue(ModeProperty, ParseMode(mode));
    public static IslandTextMode GetMode(DependencyObject element) => (IslandTextMode)element.GetValue(ModeProperty);

    private const FrameworkPropertyMetadataOptions Layout = FrameworkPropertyMetadataOptions.AffectsMeasure
        | FrameworkPropertyMetadataOptions.AffectsRender;
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(IslandText), new FrameworkPropertyMetadata("", Layout));
    public static readonly DependencyProperty TextTrimmingProperty = DependencyProperty.Register(
        nameof(TextTrimming), typeof(TextTrimming), typeof(IslandText), new FrameworkPropertyMetadata(TextTrimming.None, Layout));
    public static readonly DependencyProperty TextAlignmentProperty = DependencyProperty.Register(
        nameof(TextAlignment), typeof(TextAlignment), typeof(IslandText), new FrameworkPropertyMetadata(TextAlignment.Left, Layout));
    public static readonly DependencyProperty TextWrappingProperty = DependencyProperty.Register(
        nameof(TextWrapping), typeof(TextWrapping), typeof(IslandText), new FrameworkPropertyMetadata(TextWrapping.NoWrap, Layout));
    public string Text { get => (string?)GetValue(TextProperty) ?? ""; set => SetValue(TextProperty, value); }
    public TextTrimming TextTrimming { get => (TextTrimming)GetValue(TextTrimmingProperty); set => SetValue(TextTrimmingProperty, value); }
    public TextAlignment TextAlignment { get => (TextAlignment)GetValue(TextAlignmentProperty); set => SetValue(TextAlignmentProperty, value); }
    public TextWrapping TextWrapping { get => (TextWrapping)GetValue(TextWrappingProperty); set => SetValue(TextWrappingProperty, value); }

    // Physical size the last render used; a monitor move or island resize can
    // change DPI/scale without changing this label's own RenderSize, in which
    // case WPF may not re-render it on its own and the baseline would stay
    // snapped to the old display's pixels.
    private double _renderedPhysicalSize = double.NaN;

    public IslandText()
    {
        IsTabStop = false;
        Focusable = false;
        LayoutUpdated += (_, _) =>
        {
            if (double.IsNaN(_renderedPhysicalSize) || !IsVisible) return;
            var physical = EffectivePhysicalSize(FontSize, VisualTreeHelper.GetDpi(this).PixelsPerDip, EffectiveScale(TransformToRoot()));
            if (Math.Abs(physical - _renderedPhysicalSize) > 0.01) InvalidateVisual();
        };
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateVisual();
    }

    private Matrix TransformToRoot()
    {
        Visual root = this;
        while (VisualTreeHelper.GetParent(root) is Visual parent) root = parent;
        if (ReferenceEquals(root, this)) return Matrix.Identity;
        try
        {
            var general = TransformToAncestor(root);
            if (general is Transform transform) return transform.Value;
            // Affine fallback from three mapped points, so a non-Matrix
            // GeneralTransform never silently reads as "no scaling".
            var o = general.Transform(new Point(0, 0));
            var x = general.Transform(new Point(1, 0));
            var y = general.Transform(new Point(0, 1));
            return new Matrix(x.X - o.X, x.Y - o.Y, y.X - o.X, y.Y - o.Y, o.X, o.Y);
        }
        catch (InvalidOperationException) { return Matrix.Identity; }
    }

    // Smaller of the two axis scales. The island scales uniformly, so this
    // is exact there; it now only feeds the redraw-on-DPI/scale-change check.
    internal static double EffectiveScale(Matrix matrix) => Math.Min(
        Math.Sqrt(matrix.M11 * matrix.M11 + matrix.M12 * matrix.M12),
        Math.Sqrt(matrix.M21 * matrix.M21 + matrix.M22 * matrix.M22));

    // Snap the drawing origin (and with it the baseline, which sits at a
    // fixed offset inside the FormattedText) to whole device pixels in root
    // space, then map back. Without this a half-pixel baseline greys the
    // whole line at 100%, on either path.
    internal static Point SnapOriginToDevicePixels(Point origin, Matrix toRoot, double pixelsPerDip)
    {
        if (pixelsPerDip <= 0 || !toRoot.HasInverse) return origin;
        var root = toRoot.Transform(origin);
        var snapped = new Point(
            Math.Round(root.X * pixelsPerDip) / pixelsPerDip,
            Math.Round(root.Y * pixelsPerDip) / pixelsPerDip);
        var inverse = toRoot;
        inverse.Invert();
        return inverse.Transform(snapped);
    }

    private FormattedText Format(double width)
    {
        var text = new FormattedText(Text, CultureInfo.CurrentUICulture, FlowDirection,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize,
            Foreground ?? Brushes.Transparent, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        text.TextAlignment = TextAlignment;
        text.Trimming = TextTrimming;
        if (TextWrapping == TextWrapping.NoWrap) text.MaxLineCount = 1;
        if (width > 0 && width < 65536) text.MaxTextWidth = width;
        return text;
    }

    protected override Size MeasureOverride(Size available)
    {
        var line = Format(available.Width);
        return new Size(Math.Ceiling(line.WidthIncludingTrailingWhitespace), Math.Ceiling(line.Height));
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Text.Length == 0 || RenderSize.Width <= 0 || RenderSize.Height <= 0) return;
        var line = Format(RenderSize.Width);
        var toRoot = TransformToRoot();
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var scale = EffectiveScale(toRoot);
        _renderedPhysicalSize = EffectivePhysicalSize(FontSize, pixelsPerDip, scale);
        var top = Math.Max(0, (RenderSize.Height - line.Height) / 2);
        // Snap the baseline itself, not just the box top: line.Baseline is
        // fractional, so a snapped top can still leave glyphs half a pixel off.
        var baseline = SnapOriginToDevicePixels(new Point(0, top + line.Baseline), toRoot, pixelsPerDip);
        var origin = new Point(baseline.X, baseline.Y - line.Baseline);
        // Over 180 chars (or surrogate pairs) the geometry stops being worth
        // it and DrawText takes over — e.g. a very long unfocused TextBox
        // value shows system-weight text with the same ellipsis.
        if (UseOutline(GetMode(this), FontSize, pixelsPerDip, scale) && Text.Length <= 180 && !Text.Any(char.IsSurrogate))
        {
            try
            {
                var outline = line.BuildGeometry(origin);
                if (!outline.IsEmpty())
                {
                    if (outline.CanFreeze) outline.Freeze();
                    dc.DrawGeometry(Foreground, null, outline);
                    return;
                }
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException
                or System.IO.IOException or System.Runtime.InteropServices.ExternalException)
            { System.Diagnostics.Trace.TraceInformation("Text fallback: " + ex.GetType().Name); }
        }
        dc.DrawText(line, origin);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TextPeer(this);
    private sealed class TextPeer(IslandText text) : FrameworkElementAutomationPeer(text)
    {
        protected override string GetNameCore() => ((IslandText)Owner).Text;
        protected override string GetClassNameCore() => "TextBlock";
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
    }
}
