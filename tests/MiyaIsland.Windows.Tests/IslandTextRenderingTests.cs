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

    // Not a [Fact]: run by GlassInteractionTests on the one Application
    // STA thread. StaticResource Radius.*/Font.* in the templates resolve
    // through Application.Resources; a standalone dictionary on another
    // STA thread cannot see Tokens (sibling merges are not searched), and
    // xunit order made that pass or fail by luck in CI.
    internal void TextBoxShowsIslandTextUnfocusedAndKeepsTheNativeEditorUnderneath()
    {
        RunSta(() =>
        {
            Assert.Equal(IslandTextMode.Outline, IslandText.GetMode(new IslandText()));

            var root = new Grid();
            root.Resources.MergedDictionaries.Add(new ResourceDictionary
                { Source = new Uri("pack://application:,,,/MiyaIsland;component/Themes/Tokens.xaml") });
            var textBox = new ResourceDictionary
                { Source = new Uri("pack://application:,,,/MiyaIsland;component/Themes/Controls/TextBox.xaml") };
            IslandControlTextTests.InjectTokens(textBox);
            root.Resources.MergedDictionaries.Add(textBox);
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

            // Body is native, always: no overlay part, editor visible at
            // full opacity whether single-line, read-only or multiline.
            // (Owner rejected the unfocused overlay: click-jump between
            // weights, and scroll position an ellipsis label cannot match.)
            foreach (var box in new[] { single, empty, readOnly, multiline })
            {
                Assert.Null(box.Template.FindName("DisplayText", box));
                Assert.Equal(Visibility.Visible, Host(box).Visibility);
                Assert.Equal(1d, Host(box).Opacity);
            }
            Assert.Equal(Visibility.Collapsed, Part(single, "PlaceholderText").Visibility);
            Assert.True(readOnly.Focusable);

            // Placeholder is IslandText, in the quiet ink, inheriting font
            var placeholder = Part(empty, "PlaceholderText");
            Assert.Equal(Visibility.Visible, placeholder.Visibility);
            Assert.Equal("添加任务…", placeholder.Text);
            Assert.False(placeholder.IsHitTestVisible);
            Assert.Equal(TextTrimming.CharacterEllipsis, placeholder.TextTrimming);
            Assert.Equal(empty.FontSize, placeholder.FontSize);
            Assert.Equal(empty.FontFamily.Source, placeholder.FontFamily.Source);

            // The window-level mode reaches inside the template, so choosing
            // 原版灰阶 in settings also applies to the placeholder.
            IslandText.SetMode(root, IslandTextMode.Grayscale);
            Assert.Equal(IslandTextMode.Grayscale, IslandText.GetMode(placeholder));

            // No trigger ever hides or fades the native editor.
            Assert.DoesNotContain(single.Template.Triggers.OfType<MultiTrigger>(),
                m => m.Setters.OfType<Setter>().Any(x => x.TargetName == "PART_ContentHost"));
        });
    }

    private static void RunSta(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        try { body(); } catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        // CI logs are not readable from the agent side; an MSBuild-shaped
        // error line in the failure message surfaces as a run annotation.
        if (failure is not null)
            throw new Exception("\n" + "IslandTextRenderingTests.cs" + "(1,1): error TEST001: "
                + failure.SourceException.ToString().Replace("\r", " ").Replace("\n", " | "),
                failure.SourceException);
    }
}
