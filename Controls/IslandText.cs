using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;

namespace MiyaIsland.Controls;

// Keep layout and glyph shaping identical when switching antialiasing paths.
// Only short, read-only labels use vector outlines. No bitmap cache per frame.
public sealed class IslandText : Control
{
    public static readonly DependencyProperty OutlinesProperty = DependencyProperty.RegisterAttached(
        "Outlines", typeof(bool), typeof(IslandText), new FrameworkPropertyMetadata(true,
            FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public static void SetOutlines(DependencyObject root, bool enabled) => root.SetValue(OutlinesProperty, enabled);
    public static bool GetOutlines(DependencyObject element) => (bool)element.GetValue(OutlinesProperty);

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

    public IslandText()
    {
        IsTabStop = false;
        Focusable = false;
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
        var origin = new Point(0, Math.Max(0, (RenderSize.Height - line.Height) / 2));
        if (GetOutlines(this) && Text.Length <= 180 && !Text.Any(char.IsSurrogate))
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
