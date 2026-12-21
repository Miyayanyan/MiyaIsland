using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace MiyaIsland.Controls;

// String content in a control goes through IslandText, never WPF's built-in
// string template. That template is a native TextBlock (or AccessText), and
// Miya Round ships without hinting, so grayscale rendering fattens its
// strokes next to the thin IslandText labels around it — the same window
// ends up with two different-looking fonts. An implicit DataTemplate for
// System.String in Style.Resources did not fix this: that is what Buttons.xaml
// had, and button labels still came out native — implicit-template lookup from
// a ContentPresenter inside a control template, through a BasedOn chain (every
// derived button style, and the app-level implicit Button BasedOn Button.Glass),
// is not a route worth trusting. A ContentTemplateSelector setter
// is inherited through BasedOn like any other setter, so it cannot be missed.
//
// Returning null for anything that is not a string is the whole safety story.
// ContentPresenter.ChooseTemplate tries ContentTemplate first, then the
// selector, and only if both come back null does it fall through to WPF's
// default selector — implicit DataTemplate lookup, then the UIElement
// use-content template. So icons, StackPanel rows and any explicit
// ContentTemplate/ItemTemplate keep rendering exactly as before, and only
// plain strings change hands.
//
// Access keys are deliberately not supported: no label in the app uses "_X"
// (checked every Content/Header string), and RecognizesAccessKey has been
// removed from the templates, so an underscore in a network name or a task
// title now shows literally instead of being eaten as a mnemonic marker.
// ContentStringFormat/ItemStringFormat are likewise unused and would be
// ignored for strings, since the selector wins over the formatting template.
//
// Nothing here sets a font. FontFamily/FontSize/FontWeight/FontStyle/
// FontStretch and Foreground are inheritable TextElement properties, and
// IslandText is a Control with no local values for them, so it picks up
// whatever the hosting control (or a trigger on it) already says.
public static class IslandContent
{
    // One line, ellipsis when the control is too narrow: buttons, combo box
    // rows and the closed selection box, toggles, segments, menu headers.
    // Per thread, not one static template: a DataTemplate is a
    // DispatcherObject, so a template sealed on one UI thread throws
    // "different thread owns it" on another (CI's STA tests proved it, and
    // a second UI thread in the app would hit the same thing).
    [ThreadStatic] private static DataTemplateSelector? _ellipsis;
    public static DataTemplateSelector Ellipsis =>
        _ellipsis ??= new StringSelector(TextTrimming.CharacterEllipsis, TextWrapping.NoWrap);

    // ToolTips are the one place a long string (a task title, a share-link
    // warning) must stay readable instead of being cut off, so they wrap
    // inside the ToolTip style's MaxWidth.
    [ThreadStatic] private static DataTemplateSelector? _wrapping;
    public static DataTemplateSelector Wrapping =>
        _wrapping ??= new StringSelector(TextTrimming.None, TextWrapping.Wrap);

    private sealed class StringSelector : DataTemplateSelector
    {
        private readonly DataTemplate _template;

        public StringSelector(TextTrimming trimming, TextWrapping wrapping)
        {
            var text = new FrameworkElementFactory(typeof(IslandText));
            // The ContentPresenter makes the content itself the DataContext,
            // so a pathless binding is the string.
            text.SetBinding(IslandText.TextProperty, new Binding());
            text.SetValue(IslandText.TextTrimmingProperty, trimming);
            text.SetValue(IslandText.TextWrappingProperty, wrapping);
            text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            _template = new DataTemplate { VisualTree = text };
        }

        public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
            item is string ? _template : null;
    }
}
