using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using MiyaIsland.Controls;
using MiyaIsland.Models;
using MiyaIsland.Services;
namespace MiyaIsland.Windows.Tests;

// String content must reach IslandText in every control, not WPF's native
// TextBlock/AccessText string template (Miya Round has no hinting, so native
// grayscale fattens it next to the thin labels). These are visual-tree tests
// on the real theme dictionaries because every failure mode here is a WPF
// plumbing detail no unit test of the selector alone would catch:
//   * a Style.Resources DataTemplate was not found from inside the button
//     templates through their BasedOn chains (the old bug), setters are;
//   * container preparation binds a ComboBoxItem's ContentTemplateSelector
//     to ItemTemplateSelector, wiping a style value;
//   * ComboBox never calls ItemTemplateSelector for the closed box, and
//     setting one would stop it VisualBrush-cloning UIElement rows;
//   * pinning a selector on a ContentPresenter stops auto-aliasing from
//     supplying ContentTemplate, so explicit templates need their own binding.
// No window is shown: controls are measured/arranged in a root that carries
// the same dictionaries App.xaml merges, and a combo box dropdown is its
// popup child laid out by hand. Virtualization is switched off per combo box
// because a never-opened popup has no real viewport to realize against;
// container preparation and templates are unchanged by that.
public class IslandControlTextTests
{
    // Not a [Fact]: run by GlassInteractionTests on the one Application
    // STA thread. StaticResource Radius.*/Font.* in the templates resolve
    // through Application.Resources; a standalone dictionary on another
    // STA thread cannot see Tokens (sibling merges are not searched), and
    // xunit order made that pass or fail by luck in CI.
    internal void ButtonStringsAreIslandTextInEveryStyleAndIconsAreUntouched()
    {
        RunSta(() =>
        {
            var root = Root();
            Style Key(string key) => (Style)root.FindResource(key);
            var buttons = new Dictionary<string, Button>();
            foreach (var (name, label) in new[]
                     { ("Button.Glass", "选颜色…"), ("Button.Primary", "开启互传"), ("Button.Danger", "删掉"),
                       ("Button.Ghost", "刷新"), ("Button.Icon", "×"), ("Button.Lens", "岛") })
                buttons[name] = new Button { Content = label, Style = Key(name) };
            // No style at all, and App.xaml's shape: an implicit Button that is
            // only BasedOn Button.Glass. The old Style.Resources template was
            // not reached through these routes.
            var plain = new Button { Content = "不提醒" };
            var appShaped = new Button
            {
                Content = "延后 ▾",
                Style = new Style(typeof(Button), Key("Button.Glass"))
                    { Setters = { new Setter(FrameworkElement.MarginProperty, new Thickness(3)) } }
            };
            var underscore = new Button { Content = "月亮_星星", Style = Key("Button.Glass") };
            var small = new Button { Content = "小字", Style = Key("Button.Glass"), FontSize = 11 };
            var icon = new IconView { Width = 15, Height = 15, Data = (Geometry)root.FindResource("Icon.More") };
            var iconButton = new Button { Content = icon, Style = Key("Button.Icon") };
            var navLabel = new IslandText { Text = "音乐", VerticalAlignment = VerticalAlignment.Center };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new IconView { Width = 15, Height = 15, Data = (Geometry)root.FindResource("Icon.Music") });
            row.Children.Add(navLabel);
            var rowButton = new Button { Content = row, Style = Key("Button.Ghost") };
            var changing = new Button { Content = "复制", Style = Key("Button.Glass") };
            var templated = new Button { Content = "自己排版", Style = Key("Button.Glass"), ContentTemplate = NativeTemplate() };
            Add(root, [.. buttons.Values, plain, appShaped, underscore, small, iconButton, rowButton, changing, templated]);
            Layout(root);

            foreach (var pair in buttons)
                AssertIsland(pair.Value, (string)pair.Value.Content, pair.Key);
            AssertIsland(plain, "不提醒", "implicit");
            AssertIsland(appShaped, "延后 ▾", "App.xaml BasedOn shape");
            // No access keys anywhere, so the underscore is a character.
            AssertIsland(underscore, "月亮_星星", "underscore");

            // Nothing sets a font in the template: the control's own values,
            // including a local FontSize and Primary's ink, are inherited.
            var primary = Island(buttons["Button.Primary"], "开启互传");
            Assert.Same(buttons["Button.Primary"].Foreground, primary.Foreground);
            Assert.Equal(buttons["Button.Primary"].FontFamily.Source, primary.FontFamily.Source);
            Assert.Equal(buttons["Button.Primary"].FontSize, primary.FontSize);
            Assert.Equal(buttons["Button.Primary"].FontWeight, primary.FontWeight);
            Assert.Equal(TextTrimming.CharacterEllipsis, primary.TextTrimming);
            Assert.Equal(11d, Island(small, "小字").FontSize);

            // Non-strings fall through to WPF's use-content template, same instances.
            Assert.Same(icon, Assert.Single(Descendants<IconView>(iconButton)));
            Assert.True(!Descendants<IslandText>(iconButton).Any(), "iconButton has IslandText: " + string.Join(",", Descendants<IslandText>(iconButton).Select(t => t.Text)));
            Assert.Same(navLabel, Assert.Single(Descendants<IslandText>(rowButton)));
            Assert.Single(Descendants<IconView>(rowButton));

            // An explicit ContentTemplate still wins over the selector.
            Assert.True(!Descendants<IslandText>(templated).Any(), "templatedButton has IslandText: " + string.Join(",", Descendants<IslandText>(templated).Select(t => t.Text)));
            Assert.Contains(Descendants<TextBlock>(templated), t => t.Text == "自己排版");

            // Screen readers still get the label from the content itself.
            Assert.Equal("选颜色…", UIElementAutomationPeer.CreatePeerForElement(buttons["Button.Glass"]).GetName());

            // Content that changes kind re-selects (copy -> 已复制, swatch buttons).
            AssertIsland(changing, "复制", "before change");
            changing.Content = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6) };
            changing.InvalidateMeasure(); root.InvalidateMeasure(); Layout(root); changing.UpdateLayout();
            Assert.True(!Descendants<IslandText>(changing).Any(), "changingButton has IslandText: " + string.Join(",", Descendants<IslandText>(changing).Select(t => t.Text)));
            changing.Content = "已复制";
            changing.InvalidateMeasure(); root.InvalidateMeasure(); Layout(root); changing.UpdateLayout();
            AssertIsland(changing, "已复制", "after change");
        });
    }

    // Not a [Fact]: run by GlassInteractionTests on the one Application
    // STA thread. StaticResource Radius.*/Font.* in the templates resolve
    // through Application.Resources; a standalone dictionary on another
    // STA thread cannot see Tokens (sibling merges are not searched), and
    // xunit order made that pass or fail by luck in CI.
    internal void ComboBoxStringsAreIslandTextClosedAndOpenAndPresetRowsStillClone()
    {
        RunSta(() =>
        {
            var root = Root();
            // Settings Choice / transfer network shape: ItemsSource strings,
            // one name far wider than the closed box.
            var choice = new ComboBox
            {
                ItemsSource = new[] { "普通条", "家里客厅那个信号很好的路由器_5G", "小圆" },
                SelectedIndex = 1, Width = 160
            };
            // TasksView Preset shape: explicit ComboBoxItems with string content.
            var preset = new ComboBox { Width = 200 };
            foreach (var label in new[] { "不提醒", "今天（下一个整点或半点）", "明天 09:00", "自定义" })
                preset.Items.Add(new ComboBoxItem { Content = label });
            preset.SelectedIndex = 1;
            // A future ItemTemplate must keep winning in rows and the closed box.
            var templated = new ComboBox
            {
                ItemsSource = new[] { "自己排版", "第二行" }, SelectedIndex = 0, Width = 160,
                ItemTemplate = NativeTemplate()
            };
            // The real preset picker: StackPanel rows of swatch + name.
            var picker = ThemeService.PresetPicker(new AppearanceSettings(), () => { });
            foreach (var combo in new[] { choice, preset, templated, picker })
                VirtualizingPanel.SetIsVirtualizing(combo, false);
            Add(root, [choice, preset, templated, picker]);
            Layout(root);

            // Closed box: SelectionBoxItemTemplate is null here, so this is the
            // selection presenter's own selector doing the work.
            Assert.Null(choice.SelectionBoxItemTemplate);
            var closed = Island(choice, "家里客厅那个信号很好的路由器_5G");
            Assert.Equal(TextTrimming.CharacterEllipsis, closed.TextTrimming);
            Assert.True(closed.RenderSize.Width <= 160 - choice.Padding.Left - choice.Padding.Right + 0.5,
                $"long network name should ellipsize inside the box, got {closed.RenderSize.Width}");
            Assert.Equal(choice.FontFamily.Source, closed.FontFamily.Source);
            Assert.Same(choice.Foreground, closed.Foreground);
            AssertIsland(preset, "今天（下一个整点或半点）", "explicit item, closed");

            // Dropdown rows, generated and explicit alike.
            var choiceRows = DropDown(choice);
            foreach (var label in new[] { "普通条", "家里客厅那个信号很好的路由器_5G", "小圆" })
                AssertIsland(choiceRows, label, "generated row");
            Assert.Equal(3, Descendants<ComboBoxItem>(choiceRows).Count());
            var presetRows = DropDown(preset);
            foreach (var label in new[] { "不提醒", "今天（下一个整点或半点）", "明天 09:00", "自定义" })
                AssertIsland(presetRows, label, "explicit row");

            // Not Assert.Empty: the template's editable TextBox legitimately
            // contains IslandText overlays. The item itself must not be one.
            Assert.DoesNotContain(Descendants<IslandText>(templated), t => t.Text == "自己排版");
            Assert.Contains(Descendants<TextBlock>(templated), t => t.Text == "自己排版");
            var templatedRows = DropDown(templated);
            Assert.True(!Descendants<IslandText>(templatedRows).Any(), "templatedRows has IslandText: " + string.Join(",", Descendants<IslandText>(templatedRows).Select(t => t.Text)));
            Assert.Contains(Descendants<TextBlock>(templatedRows), t => t.Text == "第二行");

            // Preset rows are UIElement content: the name is IslandText in the
            // row itself, and the closed box is still WPF's VisualBrush clone
            // of that row — not the row stolen out of the dropdown, which is
            // what an ItemTemplateSelector on the ComboBox would have caused.
            var pickerRows = DropDown(picker);
            foreach (var label in new[] { "烟紫", "Milk", "Rose", "Lavender", "Midnight", "Clear Glass" })
                AssertIsland(pickerRows, label, "preset row");
            Assert.IsType<Rectangle>(picker.SelectionBoxItem);
            Assert.Equal(6, Descendants<ComboBoxItem>(pickerRows).Count());
            Assert.All(Descendants<ComboBoxItem>(pickerRows),
                item => Assert.IsType<StackPanel>(item.Content));
        });
    }

    // Not a [Fact]: run by GlassInteractionTests on the one Application
    // STA thread. StaticResource Radius.*/Font.* in the templates resolve
    // through Application.Resources; a standalone dictionary on another
    // STA thread cannot see Tokens (sibling merges are not searched), and
    // xunit order made that pass or fail by luck in CI.
    internal void ToggleSegmentMenuToolTipAndListBoxStringsAreIslandText()
    {
        RunSta(() =>
        {
            var root = Root();
            Style Key(string key) => (Style)root.FindResource(key);
            // Floating-lyrics preferences shape: the switch carries its label.
            var toggle = new CheckBox { Content = "显示译文", Style = Key("ToggleSwitch"), IsChecked = true, Width = 220 };
            var segment = new RadioButton
                { Content = "不重复", Style = Key("TaskSegment"), GroupName = "IslandControlText", IsChecked = true };
            var weekday = new ToggleButton { Content = "一", Style = Key("TaskSegment") };
            var menuItem = new MenuItem { Header = "明天同一时间" };
            var tip = new ToolTip { Content = "知道链接的人就能下载，24 小时内有效，这一行长到必须在提示框里换行而不是被截断" };
            // A ToolTip cannot have a logical or visual parent, so it carries
            // the dictionaries and implicit style itself and lays out alone.
            // Fresh instances, never the root's: a ResourceDictionary has one
            // owner, and sharing it breaks StaticResource lookup elsewhere.
            LoadThemes(tip.Resources);
            tip.Style = (Style)root.FindResource(typeof(ToolTip));
            var list = new ListBox
                { ItemsSource = new[] { "第一行", "第二行" }, Width = 200, Height = 90, SelectedIndex = 0 };
            VirtualizingPanel.SetIsVirtualizing(list, false);
            Add(root, [toggle, segment, weekday, menuItem, list]);
            Layout(root);
            tip.Measure(new Size(480, 200));
            tip.Arrange(new Rect(tip.DesiredSize));

            AssertIsland(toggle, "显示译文", "ToggleSwitch");
            Assert.Same(toggle.Foreground, Island(toggle, "显示译文").Foreground);
            AssertIsland(segment, "不重复", "TaskSegment radio");
            AssertIsland(weekday, "一", "TaskSegment weekday");
            AssertIsland(menuItem, "明天同一时间", "MenuItem header");

            var tipText = Assert.Single(Descendants<IslandText>(tip));
            Assert.Equal(TextWrapping.Wrap, tipText.TextWrapping);
            Assert.Equal(TextTrimming.None, tipText.TextTrimming);
            Assert.True(tipText.RenderSize.Width <= 320, $"tooltip text escaped its MaxWidth: {tipText.RenderSize.Width}");
            Assert.True(tipText.RenderSize.Height > tipText.FontSize * 1.5,
                $"long tooltip should wrap to more than one line, height {tipText.RenderSize.Height}");
            Assert.DoesNotContain(Descendants<TextBlock>(tip), t => t.Text.Length > 0);

            AssertIsland(list, "第一行", "ListBox row");
            AssertIsland(list, "第二行", "ListBox row");
        });
    }

    private static DataTemplate NativeTemplate()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding());
        return new DataTemplate { VisualTree = text };
    }

    private static IslandText Island(DependencyObject root, string label) =>
        Assert.Single(Descendants<IslandText>(root), t => t.Text == label);

    // AccessText derives from TextBlock, so this also proves no mnemonic
    // template snuck back in for the same string.
    private static void AssertIsland(DependencyObject root, string label, string where)
    {
        Assert.True(Descendants<IslandText>(root).Any(t => t.Text == label),
            $"{where}: no IslandText carrying \"{label}\"");
        Assert.False(Descendants<TextBlock>(root).Any(t => t.Text == label),
            $"{where}: \"{label}\" is still a native TextBlock/AccessText");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var found in Descendants<T>(VisualTreeHelper.GetChild(root, i)))
                yield return found;
    }

    private static FrameworkElement DropDown(ComboBox combo)
    {
        var popup = Assert.IsType<Popup>(combo.Template.FindName("PART_Popup", combo));
        var child = Assert.IsAssignableFrom<FrameworkElement>(popup.Child);
        child.Measure(new Size(340, 420));
        child.Arrange(new Rect(0, 0, 340, 420));
        return child;
    }

    // StaticResource only searches its own dictionary, that dictionary's
    // merges, and Application.Resources -- never a sibling merged dictionary.
    // In the app Application.Resources carries Tokens, so Radius.*/Font.*
    // resolve; in a test with no Application (xunit order is not fixed, and
    // another test owns the one Application on its own STA thread) they do
    // not. So Tokens is merged into every control dictionary, recursively,
    // fresh instance each time.
    private static ResourceDictionary Fresh(string path) => new()
        { Source = new Uri("pack://application:,,,/MiyaIsland;component/" + path) };

    internal static void InjectTokens(ResourceDictionary dictionary)
    {
        var merged = dictionary.MergedDictionaries.ToArray();
        dictionary.MergedDictionaries.Insert(0, Fresh("Themes/Tokens.xaml"));
        foreach (var child in merged) InjectTokens(child);
    }

    private static void LoadThemes(ResourceDictionary target)
    {
        target.MergedDictionaries.Add(Fresh("Themes/Tokens.xaml"));
        target.MergedDictionaries.Add(Fresh("Themes/Icons.xaml"));
        var controls = Fresh("Themes/Controls.xaml");
        InjectTokens(controls);
        target.MergedDictionaries.Add(controls);
    }

    private static Grid Root()
    {
        var root = new Grid();
        LoadThemes(root.Resources);
        root.Children.Add(new StackPanel { Width = 420 });
        return root;
    }

    private static void Add(Grid root, UIElement[] elements)
    {
        var panel = (StackPanel)root.Children[0];
        foreach (var element in elements) panel.Children.Add(element);
    }

    private static void Layout(Grid root)
    {
        root.Measure(new Size(480, 720));
        root.Arrange(new Rect(0, 0, 480, 720));
    }

    private static void RunSta(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        try { body(); } catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        // CI logs are not readable from the agent side; an MSBuild-shaped
        // error line in the failure message surfaces as a run annotation.
        if (failure is not null)
            throw new Exception("\n" + "IslandControlTextTests.cs" + "(1,1): error TEST001: "
                + failure.SourceException.ToString().Replace("\r", " ").Replace("\n", " | "),
                failure.SourceException);
    }
}
