using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MiyaIsland.Controls;
using MiyaIsland.Models;
namespace MiyaIsland.Windows.Tests;

// text.2: outlines at every DPI. text.1's Auto threshold handed small
// physical sizes to WPF grayscale, and the owner rejected it on a real
// screen — Miya Round has no hinting and the windows format Ideal, so
// native text only added gamma/contrast weight, not clarity. These tests
// pin the reversal across the whole font x system-scaling x island-size
// matrix, the settings migration (nobody stays in text.1 thick text), the
// pixel-snapped baseline that survived, and the TextBox template shape.
// Real keyboard focus is deliberately not simulated: headless focus is
// flaky, so the focused state is covered by inspecting the template
// trigger (native editor hidden only while unfocused) instead.
public class IslandTextRenderingTests
{
    [Fact]
    public void OutlineIsTheDefaultAtEveryPhysicalSize()
    {
        foreach (var font in new[] { 11d, 12d, 14d, 18d, 24d })
        foreach (var system in new[] { 1d, 1.25, 1.5, 1.75, 2d })
        foreach (var island in new[] { 0.70, 1d, 1.30, 1.60 })
        {
            // Including the exact text.1 grayscale cases: 14 DIP at
            // 100%/125%, 11 DIP hints, a shrunk island on a high-DPI screen.
            Assert.True(IslandText.UseOutline(IslandTextMode.Outline, font, system, island));
            Assert.True(IslandText.UseOutline(IslandTextMode.Auto, font, system, island));
            Assert.False(IslandText.UseOutline(IslandTextMode.Grayscale, font, system, island));
        }
    }

    [Fact]
    public void OnlyExplicitGrayscaleParsesAsGrayscale()
    {
        Assert.Equal(IslandTextMode.Grayscale, IslandText.ParseMode("Grayscale"));
        Assert.Equal(IslandTextMode.Outline, IslandText.ParseMode("Outline"));
        Assert.Equal(IslandTextMode.Outline, IslandText.ParseMode("Auto"));
        Assert.Equal(IslandTextMode.Outline, IslandText.ParseMode(""));
        Assert.Equal(IslandTextMode.Outline, IslandText.ParseMode(null));
        Assert.Equal(IslandTextMode.Outline, IslandText.ParseMode("nonsense"));
    }

    [Fact]
    public void SettingsMigrateWithoutLeavingAnyoneInText1ThickText()
    {
        // Fresh and pre-text.1 defaults
        Assert.Equal("Outline", new AppearanceSettings().EffectiveTextStrokeMode);
        Assert.Equal("Outline", new AppearanceSettings { TextStrokeMode = "" }.EffectiveTextStrokeMode);
        // text.1 Auto, whatever the legacy flag says
        Assert.Equal("Outline", new AppearanceSettings { TextStrokeMode = "Auto" }.EffectiveTextStrokeMode);
        Assert.Equal("Outline", new AppearanceSettings { TextStrokeMode = "Auto", UseOutlineText = false }.EffectiveTextStrokeMode);
        // Explicit choices always win, old and new
        Assert.Equal("Grayscale", new AppearanceSettings { UseOutlineText = false }.EffectiveTextStrokeMode);
        Assert.Equal("Grayscale", new AppearanceSettings { TextStrokeMode = "Grayscale", UseOutlineText = true }.EffectiveTextStrokeMode);
        Assert.Equal("Outline", new AppearanceSettings { TextStrokeMode = "Outline", UseOutlineText = false }.EffectiveTextStrokeMode);
        // Unknown values fall back to the legacy flag rather than inventing a mode
        Assert.Equal("Outline", new AppearanceSettings { TextStrokeMode = "nonsense" }.EffectiveTextStrokeMode);
        Assert.Equal("Grayscale", new AppearanceSettings { TextStrokeMode = "nonsense", UseOutlineText = false }.EffectiveTextStrokeMode);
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

    [Fact]
    public void TextBoxShowsIslandTextUnfocusedAndKeepsTheNativeEditorUnderneath()
    {
        RunSta(() =>
        {
            Assert.Equal(IslandTextMode.Outline, IslandText.GetMode(new IslandText()));

            var root = new Grid();
            // Tokens fully loaded first: TextBox.xaml StaticResources Radius.*
            // across dictionaries and merged dictionaries load lazily.
            foreach (var source in new[] { "Themes/Tokens.xaml", "Themes/Controls/TextBox.xaml" })
            {
                var dictionary = new ResourceDictionary
                    { Source = new Uri("pack://application:,,,/MiyaIsland;component/" + source) };
                root.Resources.MergedDictionaries.Add(dictionary);
                _ = dictionary.Count;
                if (source.Contains("Tokens")) _ = root.Resources["Radius.S"];
            }
            var single = new TextBox { Text = "音乐 任务 互传 09:00", Width = 180 };
            Placeholder.SetText(single, "添加任务…");
            var empty = new TextBox { Width = 180 };
            Placeholder.SetText(empty, "添加任务…");
            // SettingsWindow's VPS install command shape
            var readOnly = new TextBox { Text = "curl -fsSL https://example.invalid/install.sh | sudo bash",
                IsReadOnly = true, Width = 172, FontSize = 11 };
            // TransferView's multiline draft shape
            var multiline = new TextBox { Text = "第一行\n第二行", AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap, Height = 42, Width = 180 };
            Placeholder.SetText(multiline, "输入或粘贴文字");
            root.Children.Add(new StackPanel { Children = { single, empty, readOnly, multiline } });
            root.Measure(new Size(320, 240));
            root.Arrange(new Rect(0, 0, 320, 240));

            IslandText Part(TextBox box, string name) =>
                Assert.IsType<IslandText>(box.Template.FindName(name, box));
            ScrollViewer Host(TextBox box) =>
                Assert.IsType<ScrollViewer>(box.Template.FindName("PART_ContentHost", box));

            // Single-line, unfocused: thin overlay, native editor invisible
            // but present and laid out, so clicks/focus/caret stay native.
            var display = Part(single, "DisplayText");
            Assert.Equal(Visibility.Visible, display.Visibility);
            Assert.Equal(single.Text, display.Text);
            Assert.False(display.IsHitTestVisible);
            Assert.Equal(TextTrimming.CharacterEllipsis, display.TextTrimming);
            Assert.Equal(single.FontSize, display.FontSize);
            Assert.Equal(single.FontFamily.Source, display.FontFamily.Source);
            Assert.Equal(single.FontWeight, display.FontWeight);
            Assert.Same(single.Foreground, display.Foreground);
            Assert.Equal(Visibility.Visible, Host(single).Visibility);
            Assert.Equal(0d, Host(single).Opacity);
            Assert.Equal(Visibility.Collapsed, Part(single, "PlaceholderText").Visibility);
            single.Text = "改过的字";
            Assert.Equal("改过的字", display.Text);

            // Placeholder is IslandText too, in the quiet ink
            var placeholder = Part(empty, "PlaceholderText");
            Assert.Equal(Visibility.Visible, placeholder.Visibility);
            Assert.Equal("添加任务…", placeholder.Text);
            Assert.False(placeholder.IsHitTestVisible);
            Assert.Equal(0d, Host(empty).Opacity);

            // Read-only still gets the overlay and stays focusable for copy
            Assert.Equal(Visibility.Visible, Part(readOnly, "DisplayText").Visibility);
            Assert.Equal(11d, Part(readOnly, "DisplayText").FontSize);
            Assert.True(readOnly.Focusable);
            Assert.Equal(Visibility.Visible, Host(readOnly).Visibility);

            // Multiline keeps native wrap/scroll: no content overlay at all
            Assert.Equal(Visibility.Collapsed, Part(multiline, "DisplayText").Visibility);
            Assert.Equal(1d, Host(multiline).Opacity);

            // The window-level mode reaches inside the template, so choosing
            // 原版灰阶 in settings is not silently outline in text boxes.
            IslandText.SetMode(root, IslandTextMode.Grayscale);
            Assert.Equal(IslandTextMode.Grayscale, IslandText.GetMode(display));

            // Focused state, without faking focus: the only trigger that
            // hides the native editor requires IsKeyboardFocusWithin=False
            // (and single-line), so gaining focus must restore it and
            // collapse the overlay — caret, selection and IME are native.
            var hiding = single.Template.Triggers.OfType<MultiTrigger>().Where(t => t.Setters
                .OfType<Setter>().Any(s => s.TargetName == "PART_ContentHost")).ToArray();
            var trigger = Assert.Single(hiding);
            Assert.Contains(trigger.Conditions,
                c => c.Property == UIElement.IsKeyboardFocusWithinProperty && Equals(c.Value, false));
            Assert.Contains(trigger.Conditions,
                c => c.Property == TextBox.AcceptsReturnProperty && Equals(c.Value, false));
            Assert.Contains(trigger.Setters.OfType<Setter>(),
                s => s.TargetName == "DisplayText" && Equals(s.Value, Visibility.Visible));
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The WPF template test timed out.");
        // CI logs are not readable from the agent side; an MSBuild-shaped
        // error line in the failure message surfaces as a run annotation.
        if (failure is not null)
            throw new Exception("\n" + "IslandTextRenderingTests.cs" + "(1,1): error TEST001: "
                + failure.SourceException.ToString().Replace("\r", " ").Replace("\n", " | "),
                failure.SourceException);
    }
}
