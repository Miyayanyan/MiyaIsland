using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MiyaIsland;
using MiyaIsland.Controls;
using MiyaIsland.Models;
using MiyaIsland.Services;
[assembly: CollectionBehavior(DisableTestParallelization=true)]
namespace MiyaIsland.Windows.Tests;
public class GlassInteractionTests
{
    private sealed class TestApp:App {protected override void OnStartup(StartupEventArgs e){}}
    [Fact]
    public void ThemeQuietModeCenteredLyricsHeaderAndQueuedGreetingWorkTogether()
    {
        Exception? error=null;
        // 记录每一步的耗时：CI 机器偶尔很慢，超时的时候能看出卡在哪一步
        var steps=new System.Collections.Concurrent.ConcurrentQueue<string>();var watch=System.Diagnostics.Stopwatch.StartNew();
        void Step(string name)=>steps.Enqueue($"{watch.Elapsed.TotalSeconds:0.0}s {name}");
        var thread=new Thread(()=>
        {
            var data=Path.Combine(Path.GetTempPath(),"Miya-Windows-Test-"+Guid.NewGuid());
            TestApp? app=null;MainWindow? island=null;FloatingLyricsWindow? lyrics=null;
            try
            {
                app=new TestApp();foreach(var name in new[]{"Tokens","Icons","Controls"})app.Resources.MergedDictionaries.Add(new ResourceDictionary {Source=new Uri("/MiyaIsland;component/Themes/"+name+".xaml",UriKind.Relative)});
                using var music=new MusicSession();var prefs=new AppearanceSettings {Title="Home",Nickname="Miya",AutoCollapse=false,BreathingEnabled=false};
                MiyaMotion.Host.Settings=prefs;SetApp(app,"_appearance",prefs);SetApp(app,"_settings",new AppearanceSettingsService(data));
                island=new MainWindow(music,prefs,data,false);SetApp(app,"_island",island);island.Show();island.Left=island.Top=-20000;
                lyrics=new FloatingLyricsWindow(null,null,false,music,null,prefs);SetApp(app,"_lyrics",lyrics);lyrics.Show();lyrics.Left=lyrics.Top=-20000;
                Step("windows shown");
                CheckMotion02(island,prefs);
                // IslandText visual-tree tests need this Application thread:
                // template StaticResources resolve through Application.Resources.
                new IslandControlTextTests().ButtonStringsAreIslandTextInEveryStyleAndIconsAreUntouched();
                new IslandControlTextTests().ComboBoxStringsAreIslandTextClosedAndOpenAndPresetRowsStillClone();
                new IslandControlTextTests().ToggleSegmentMenuToolTipAndListBoxStringsAreIslandText();
                new IslandTextRenderingTests().TextBoxShowsIslandTextUnfocusedAndKeepsTheNativeEditorUnderneath();
                Step("island text controls");
                var pagePrefs = new AppearanceSettings { BackgroundBlur = true };
                ThemeService.Apply(pagePrefs);
                var pages = new SettingsWindow(pagePrefs, () => {});
                try
                {
                    pages.Show();
                    pages.Left = pages.Top = -20000;
                    pages.UpdateLayout();
                    var settingsSurface = (Grid)pages.FindName("SettingsSurface");
                    var shadow = Assert.IsType<System.Windows.Media.Effects.DropShadowEffect>(((Border)pages.FindName("SettingsShadow")).Effect);
                    Assert.InRange(settingsSurface.ActualWidth, 727d, 729d);
                    Assert.InRange(settingsSurface.ActualHeight, 487d, 489d);
                    Assert.True(settingsSurface.Margin.Bottom >= shadow.BlurRadius + shadow.ShadowDepth);
                    Assert.True(settingsSurface.Margin.Left >= shadow.BlurRadius);
                    Assert.Null(pages.FindName("BackdropImage"));
                    Assert.Null(pages.FindName("BackdropLayer"));
                    var settingsBase = (Border)pages.FindName("SettingsShadow");
                    var material = ((SolidColorBrush)settingsBase.Background).Color;
                    Assert.Equal(byte.MaxValue, material.A);
                    Assert.True(pagePrefs.BackgroundBlur);
                    pagePrefs.BackgroundBlur = false;
                    ThemeService.Apply(pagePrefs);
                    pages.ApplyCapturePreference();
                    Assert.Equal(material, ((SolidColorBrush)settingsBase.Background).Color);
                    pagePrefs.BackgroundBlur = true;
                    ThemeService.Apply(pagePrefs);
                    Assert.Equal(material, ((SolidColorBrush)settingsBase.Background).Color);
                    Assert.NotNull(island.FindName("BackdropImage"));
                    Assert.NotNull(lyrics.FindName("BackdropImage"));
                    var names = new HashSet<string>();
                    var navHost = (Grid)pages.FindName("NavigationHost");
                    var navIndicator = (Border)pages.FindName("NavigationIndicator");
                    var navOffset = (TranslateTransform)pages.FindName("NavigationIndicatorOffset");
                    var navGlass = Assert.Single(navHost.Children.OfType<MiyaMotion.LiquidSurface>());
                    Assert.Equal(new Thickness(0), navIndicator.BorderThickness);
                    foreach (var index in Enumerable.Range(0, 9))
                    {
                        pages.ShowPage(index);
                        pages.UpdateLayout();
                        Assert.NotEmpty(((StackPanel)pages.FindName("Page")).Children.Cast<UIElement>());
                        Assert.True(names.Add(((IslandText)pages.FindName("PageName")).Text));
                        Assert.Equal(FontWeights.Normal, ((IslandText)pages.FindName("PageName")).FontWeight);
                        var menu = (StackPanel)pages.FindName("Navigation");
                        var buttons = menu.Children.OfType<Button>().ToArray();
                        Assert.Equal(9, buttons.Length);
                        Assert.All(buttons, b =>
                        {
                            Assert.Equal(new Thickness(0), b.BorderThickness);
                            Assert.Equal(FontWeights.Normal, b.FontWeight);
                        });
                        var activeBtn = Assert.Single(buttons, b => System.Windows.Automation.AutomationProperties.GetName(b) == ((IslandText)pages.FindName("PageName")).Text);
                        Assert.Same(navGlass, Assert.Single(navHost.Children.OfType<MiyaMotion.LiquidSurface>()));
                        Assert.Equal(1d, navGlass.Opacity);
                        Assert.Same(navHost, navIndicator.Parent);
                        Assert.NotNull(activeBtn);
                    }
                    Pump(350);
                    pages.ShowPage(0);
                    pages.ShowPage(6);
                    pages.ShowPage(4);
                    Pump(620);
                    var navButtonsNow = ((StackPanel)pages.FindName("Navigation")).Children.OfType<Button>().ToArray();
                    var tasksBtn = Assert.Single(navButtonsNow, b => System.Windows.Automation.AutomationProperties.GetName(b) == "任务提醒");
                    Assert.InRange(navOffset.Y, tasksBtn.TranslatePoint(default, navHost).Y - 1.5, tasksBtn.TranslatePoint(default, navHost).Y + 1.5);
                    Assert.Equal(1d, ((StackPanel)pages.FindName("Page")).Opacity);
                    Assert.DoesNotContain("手机互传", names);
                    CheckExpandableSettingsToggles(pages, pagePrefs);
                    Assert.Null(island.FindName("NavDownload"));
                    Assert.NotNull(island.FindName("NavTransfer"));
                    Assert.NotNull(island.FindName("NavSettings"));
                    Assert.NotNull(island.FindName("NavScreenshot"));
                }
                finally { pages.Close(); ThemeService.Apply(prefs); }
                Step("settings navigation");
                AssertEmbeddedFont(island.FontFamily);
                AssertEmbeddedFont(((IslandText)island.FindName("CompactText")).FontFamily);
                AssertEmbeddedFont(((IslandText)lyrics.FindName("CurrentLyricText")).FontFamily);
                Assert.Equal(TextRenderingMode.Grayscale, TextOptions.GetTextRenderingMode(island));
                Assert.Equal(TextHintingMode.Fixed, TextOptions.GetTextHintingMode(island));
                Assert.Equal(TextFormattingMode.Ideal, TextOptions.GetTextFormattingMode(island));
                foreach (var name in new[] { "SongTitle", "SongArtist", "CurrentLyricText", "FloatingLyricsLabel" })
                {
                    var label = (IslandText)island.FindName(name);
                    Assert.Equal(FontWeights.Normal, label.FontWeight);
                    AssertEmbeddedFont(label.FontFamily);
                }
                // Toggle both paths against the same arranged text at three display scales.
                foreach (var factor in new[] {1d, 1.5, 2d})
                {
                    var sample = new IslandText { FontFamily = island.FontFamily, Foreground = Brushes.Black,
                        Text = "音乐 任务 互传 Miya Island 09:00", FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
                    Size? measured = null;
                    foreach (var outline in new[] {true,false})
                    {
                        IslandText.SetMode(sample, outline ? IslandTextMode.Outline : IslandTextMode.Grayscale);
                        sample.Measure(new Size(310, 32));
                        if (measured.HasValue) Assert.Equal(measured.Value, sample.DesiredSize);
                        measured = sample.DesiredSize;
                        sample.Arrange(new Rect(0,0,310,32));
                        sample.UpdateLayout();
                        var image = new RenderTargetBitmap((int)(310*factor),(int)(32*factor),96*factor,96*factor,PixelFormats.Pbgra32);
                        image.Render(sample);
                        var ink = new byte[image.PixelWidth*image.PixelHeight*4];
                        image.CopyPixels(ink, image.PixelWidth*4, 0);
                        Assert.Contains(ink,b=>b!=0);
                    }
                }
                app.SetIslandVisible(false);
                Assert.True(prefs.ShowIslandOnStartup);
                app.SetIslandVisible(true);
                island.Left=island.Top=-20000;
                Step("typography and visibility");

                foreach(var name in GlassPalette.Names)
                {prefs.GlassPreset=name;app.ApplySharedSettings();Pump(40);Assert.Equal(((SolidColorBrush)app.FindResource("Brush.Ink")).Color,((SolidColorBrush)((IslandText)lyrics.FindName("CurrentLyricText")).Foreground).Color);}
                Step("presets");
                Call(island,"ConfigureLucent",true,true,0d);
                var lens = (System.Windows.Shapes.Rectangle)island.FindName("LucentImage");
                var surface = (Image)island.FindName("BackdropImage");
                surface.Source = BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{0,0,0,255},4);
                Pump(60);
                var brush = Assert.IsType<ImageBrush>(lens.Fill);
                Assert.Same(surface.Source,brush.ImageSource);
                Assert.Equal(96d,lens.Height);
                Assert.Equal(lens.Height/400,brush.Viewbox.Height);
                Assert.IsType<RectangleGeometry>(((Grid)island.FindName("LucentBody")).Clip);
                Assert.False((bool)Field(island,"_animateGlass")!);
                Assert.False((bool)Field(island,"_lucentRendering")!);
                Call(island,"ConfigureLucent",false,false,0d);
                surface.Source = null;
                Step("idle Lucent");prefs.QuietMode=true;island.RefreshAppearance();Pump(400);Assert.Equal("Normal",prefs.RestStyle);Assert.True(prefs.GreetingEnabled);Assert.Equal(32,((Grid)island.FindName("IslandHost")).Width);
                prefs.QuietMode=false;island.RefreshAppearance();Pump(400);Assert.Equal(210,((Grid)island.FindName("IslandHost")).Width);
                CheckNormalBarResize(island, prefs);
                Step("quiet mode and bar resize");foreach(var next in new[]{false,true})foreach(var cover in new[]{false,true})
                {prefs.LyricShowNext=next;prefs.LyricShowCover=cover;lyrics.ApplyPreferences();Pump(300);var area=(StackPanel)lyrics.FindName("LyricTextArea");Assert.InRange(area.TranslatePoint(new Point(area.ActualWidth/2,0),(Grid)lyrics.FindName("LyricHost")).X,279.5,280.5);}
                Step("lyric layouts");Call(island,"Expand");Pump(400);Assert.Contains("Miya",((IslandText)island.FindName("CompactText")).Text);Pump(3300);Assert.Equal("Home",((IslandText)island.FindName("CompactText")).Text);
                Step("header greeting");foreach(var name in new[]{"Music","Tasks","Transfer"})
                {Call(island,"ShowPanel",(Grid)island.FindName(name=="Tasks"?"ReminderPanel":name+"Panel"));Assert.True(((IconView)island.FindName("Nav"+name+"Icon")).Filled);}
                var transfer = (TransferView)island.FindName("TransferSurface");
                Assert.False(transfer.HoldOpen);
                Assert.Null(Field(transfer, "_session"));
                Assert.Equal(Visibility.Visible, ((Grid)island.FindName("TransferPanel")).Visibility);
                CheckTransferLayout(transfer);
                Step("tabs");Call(island,"Collapse");Pump(400);
                var task=new TaskItem {Title="Reminder first"};((List<TaskItem>)Field(island,"_tasks")!).Add(task);((Queue<(TaskItem Task,DateTime Occurrence)>)Field(island,"_reminderQueue")!).Enqueue((task,DateTime.Now));Call(island,"ShowNextReminder");island.BeginStartupGreeting();Pump(1800);Assert.False((bool)Field(island,"_greetingVisible")!);Call(island,"ResolveReminder","已完成",null!);Pump(1800);Assert.True((bool)Field(island,"_greetingVisible")!);Assert.NotNull(prefs.LastGreetingAt);
                Step("reminder then greeting");BackdropCaptureTests.VerifyLifecycle();Step("backdrop");
                SaveAppearanceReview(island, prefs);
                Step("appearance review");
            }
            catch(Exception ex){error=ex;}
            finally
            {
                if(app is not null){typeof(App).GetField("<IsExiting>k__BackingField",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(app,true);lyrics?.Close();island?.Close();app.Shutdown();}
                if(Directory.Exists(data))Directory.Delete(data,true);Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        // 正常约 15 秒；给慢机器留足余量，真卡住时仍会失败并列出走到了哪一步
        Assert.True(thread.Join(TimeSpan.FromSeconds(90)),"窗口测试超时，已完成的步骤：\n"+string.Join("\n",steps));
        Console.WriteLine(string.Join("\n",steps));if(error is not null)ExceptionDispatchInfo.Capture(error).Throw();
    }
    private static void AssertEmbeddedFont(FontFamily family)
    {
        var face = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        Assert.True(face.TryGetGlyphTypeface(out var glyphs));
        Assert.Contains("MiyaRound-Regular", glyphs.FontUri.OriginalString, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(FontWeights.Normal, glyphs.Weight);
        Assert.True(glyphs.CharacterToGlyphMap.ContainsKey('A'));
        Assert.True(glyphs.CharacterToGlyphMap.ContainsKey('字'));
    }

    private static void CheckTransferLayout(TransferView view)
    {
        // Render the configured page without a network, real credentials or a running service.
        var body = (StackPanel)Field(view, "_body")!;
        var scroll = (ScrollViewer)Field(view, "_scroll")!;
        var client = typeof(TransferView).GetField("_vps", BindingFlags.NonPublic | BindingFlags.Instance)!;
        body.Children.Clear();
        client.SetValue(view, new MiyaIsland.Transfer.VpsClient("https://example.invalid", ""));
        Call(view, "BuildRelayPanel");
        view.UpdateLayout();
        Assert.True(scroll.ViewportHeight > 0);
        Assert.True(scroll.ScrollableHeight < 1, $"Transfer height {scroll.ExtentHeight}/{scroll.ViewportHeight}");
        var send = Assert.IsType<Button>(Field(view, "_vpsUploadButton"));
        Assert.True(send.ActualWidth >= 200);
        var toggle = Assert.IsType<CheckBox>(Field(view, "_clipSwitch"));
        Assert.Equal(RelayService.Shared.ClipboardEnabled, toggle.IsChecked == true);
        var files = (List<MiyaIsland.Transfer.VpsFile>)Field(view, "_vpsList")!;
        files.Add(new MiyaIsland.Transfer.VpsFile { Name = new string('字', 180), Direction = "phone" });
        typeof(TransferView).GetField("_vpsListed", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(view, true);
        Call(view, "RenderVpsFiles");
        view.UpdateLayout();
        var list = (StackPanel)Field(view, "_vpsFilesPanel")!;
        var row = Assert.IsType<DockPanel>(Assert.Single(list.Children.Cast<UIElement>()));
        var words = Assert.IsType<StackPanel>(row.Children[row.Children.Count - 1]);
        var name = Assert.IsType<IslandText>(words.Children[0]);
        Assert.Equal(TextTrimming.CharacterEllipsis, name.TextTrimming);
        Assert.True(name.ActualWidth > 50 && name.ActualWidth < scroll.ViewportWidth);
        foreach (var action in row.Children.OfType<Button>())
        {
            var left = action.TranslatePoint(new Point(), row).X;
            Assert.True(left >= 0 && left + action.ActualWidth <= row.ActualWidth + 1);
        }
        files.Clear();
        Call(view, "OpenLocal");
        view.UpdateLayout();
        Assert.False(view.HoldOpen);
        Assert.Null(Field(view, "_session"));
        Assert.Same(scroll, view.Children[0]);
        client.SetValue(view, null);
    }

    private static void SaveAppearanceReview(MainWindow island, AppearanceSettings prefs)
    {
        prefs.GlassPreset = "Lavender";
        prefs.BackgroundBlur = false;
        Call(island, "Collapse");
        Pump(400);
        Call(island, "Expand");
        Call(island, "ShowPanel", (Grid)island.FindName("MusicPanel"));
        ThemeService.Apply(prefs);
        Pump(450);
        var heading = (IslandText)island.FindName("SongArtist");
        Assert.Equal(((SolidColorBrush)Application.Current.FindResource("Brush.Ink2")).Color, ((SolidColorBrush)heading.Foreground).Color);
        Assert.Equal(FontWeights.Normal, heading.FontWeight);
        AssertEmbeddedFont(heading.FontFamily);
        var controls = new Control[] {
            (Control)island.FindName("NavTransfer"),
            (Control)island.FindName("NavMusic")
        };
        foreach (var control in controls)
        {
            Assert.Equal(heading.FontSize, control.FontSize);
            Assert.Equal(heading.FontWeight, control.FontWeight);
            AssertEmbeddedFont(control.FontFamily);
        }
        Assert.Equal(heading.FontSize, ((IslandText)island.FindName("CompactText")).FontSize);
        foreach (var key in new[] { "Brush.Ink", "Brush.Ink2", "Brush.Ink3" })
            Assert.Equal(byte.MaxValue, ((SolidColorBrush)Application.Current.FindResource(key)).Color.A);

        var path = Environment.GetEnvironmentVariable("MIYA_APPEARANCE_REVIEW");
        if (string.IsNullOrWhiteSpace(path)) return;

        var settings = new SettingsWindow(prefs, () => { });
        try
        {
            settings.Show();
            settings.Left = settings.Top = -20000;
            Pump(200);
            prefs.BackgroundBlur = true;
            ThemeService.Apply(prefs);
            settings.Refresh();
            Pump(80);

            var width = (int)Math.Ceiling(Math.Max(settings.ActualWidth, island.ActualWidth));
            var height = (int)Math.Ceiling(settings.ActualHeight + island.ActualHeight);
            var wallpaper = new DrawingVisual();
            using (var dc = wallpaper.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(30, 42, 86), Color.FromRgb(118, 70, 96), 45),
                    null, new Rect(0, 0, width, height));
                var bands = new Pen(new SolidColorBrush(Color.FromArgb(155, 230, 215, 255)), 8);
                for (var i = -height; i < width; i += 72)
                    dc.DrawLine(bands, new Point(i, 0), new Point(i + height, height));
            }
            var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            image.Render(wallpaper);
            image.Freeze();

            var islandPosition = new Rect((width - island.ActualWidth) / 2, settings.ActualHeight, island.ActualWidth, island.ActualHeight);
            var settingsPosition = new Rect(0, 0, settings.ActualWidth, settings.ActualHeight);
            SetReviewBackdrop(island, image, islandPosition);

            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
            {
                dc.DrawImage(image, new Rect(0, 0, width, height));
                DrawWindowAtNativeSize(dc, settings, settingsPosition);
                DrawWindowAtNativeSize(dc, island, islandPosition);
            }
            var frame = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            frame.Render(drawing);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = File.Create(path);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(frame));
            png.Save(file);
        }
        finally
        {
            settings.Close();
        }
    }

    private static void DrawWindowAtNativeSize(DrawingContext dc, Window window, Rect destination)
    {
        var content = (FrameworkElement)window.Content;
        var offset = content.TranslatePoint(default, window);
        var brush = new VisualBrush(content)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(-offset.X, -offset.Y, destination.Width, destination.Height),
            Stretch = Stretch.None
        };
        dc.DrawRectangle(brush, null, destination);
    }

    private static void SetReviewBackdrop(Window window, BitmapSource wallpaper, Rect bounds)
    {
        var image = (Image)window.FindName("BackdropImage");
        image.Source = new CroppedBitmap(wallpaper, new Int32Rect((int)Math.Round(bounds.X),
            (int)Math.Round(bounds.Y), (int)Math.Round(bounds.Width), (int)Math.Round(bounds.Height)));
        image.Visibility = Visibility.Visible;
        ((Grid)window.FindName("BackdropLayer")).Visibility = Visibility.Visible;
        Assert.IsType<System.Windows.Media.Effects.BlurEffect>(image.Effect);
        window.UpdateLayout();
    }

    private static object? Field(object target,string name)=>target.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(target);
    private static void SetApp(App app,string name,object value)=>typeof(App).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(app,value);
    private static void Call(object target,string name,params object[] args)=>target.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(target,args);
    private sealed class ProbeButton : Button
    {
        public void Press(bool down) => IsPressed = down;
    }

    private static void CheckMotion02(MainWindow island,AppearanceSettings prefs)
    {
        var stage=new Window {Width=320,Height=220,ShowInTaskbar=false,Left=-20000,Top=-20000};
        var button=new ProbeButton {Content="Glass",Style=(Style)island.FindResource("Button.Glass")};
        var toggle=new CheckBox {Style=(Style)island.FindResource("ToggleSwitch")};
        var slider=new Slider {Maximum=100};
        var menu=new ComboBox {ItemsSource=new[]{"One","Two","Three"}};
        stage.Content=new StackPanel {Children={button,toggle,slider,menu}};
        try
        {
            stage.Show();Pump(70);
            var root=(Grid)button.Template.FindName("Root",button);
            var glass=Assert.Single(root.Children.OfType<MiyaMotion.LiquidSurface>());
            var thumb=(System.Windows.Controls.Primitives.Thumb)slider.Template.FindName("SliderThumb",slider);
            thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0,0));
            for(int i=0;i<12;i++)
            {
                button.Press(i%2==0);toggle.IsChecked=i%2==0;
                slider.Value=i%2==0?90:10;
                Assert.Equal(i%2==0?90d:10d,slider.Value);
                stage.Width=320+i;Pump(18);
            }
            thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(0,0,true));
            var longMenu = new ComboBox
            {
                Width = 160,
                ItemsSource = Enumerable.Range(1, 14).Select(n => $"Font {n:00}").ToArray()
            };
            ((StackPanel)stage.Content).Children.Add(longMenu);
            Pump(40);
            longMenu.IsDropDownOpen = true;
            Pump(20);
            var popupRoot = (Grid)longMenu.Template.FindName("PopupRoot", longMenu);
            var popupGlass = (Grid)longMenu.Template.FindName("PopupGlass", longMenu);
            var shadowBorder = popupGlass.Children.OfType<Border>().First(b => b.Effect is System.Windows.Media.Effects.DropShadowEffect);
            var shadow = (System.Windows.Media.Effects.DropShadowEffect)shadowBorder.Effect!;
            // Margin must exceed shadow diffusion on every side so Popup HWND never hard-clips the shadow.
            Assert.True(popupRoot.Margin.Left >= shadow.BlurRadius * 0.75);
            Assert.True(popupRoot.Margin.Right >= shadow.BlurRadius * 0.75);
            Assert.True(popupRoot.Margin.Bottom >= shadow.ShadowDepth + shadow.BlurRadius * 0.75);
            // Wait for full staggered reveal across all visible rows (> 8 items) and verify every realized row settles to Opacity 1.
            Pump(650);
            for (int idx = 0; idx < 11; idx++)
            {
                if (longMenu.ItemContainerGenerator.ContainerFromIndex(idx) is ComboBoxItem cbi &&
                    cbi.Template?.FindName("Root", cbi) is FrameworkElement rowRoot)
                {
                    Assert.Equal(1d, rowRoot.Opacity);
                }
            }
            longMenu.IsDropDownOpen = false;
            menu.IsDropDownOpen=true;Pump(40);menu.IsDropDownOpen=false;
            prefs.ReduceMotion=true;toggle.IsChecked=true;Pump(100);
            Assert.Equal(1d,((Border)toggle.Template.FindName("OnTrack",toggle)).Opacity);
            Assert.Equal(0d,glass.Shape.Top);
            prefs.ReduceMotion=false;
            prefs.QuietMode=true;
            toggle.IsChecked=false;
            Assert.Equal(0d,((Border)toggle.Template.FindName("OnTrack",toggle)).Opacity);
            button.Background=System.Windows.Media.Brushes.Coral;
            Pump(30);
            Assert.Same(button.Background,glass.GetValue(MiyaMotion.LiquidSurface.FillProperty));
            prefs.QuietMode=false;
            Call(island,"Expand");Pump(75);
            Assert.True(((MiyaMotion.FrameLoop)Field(island,"_bodyClock")!).Running);
            Call(island,"Collapse");Pump(35);
            Call(island,"Expand");Pump(75);Call(island,"Collapse");Pump(950);
            Assert.Equal(210d,((Grid)island.FindName("IslandHost")).Width);
            Assert.False((bool)Field(island,"_morphing")!);
            Assert.False(((MiyaMotion.FrameLoop)Field(island,"_bodyClock")!).Running);
        }
        finally {stage.Close();prefs.ReduceMotion=false;}
    }

    private static void CheckExpandableSettingsToggles(SettingsWindow pages, AppearanceSettings prefs)
    {
        var prevSettings = MiyaMotion.Host.Settings;
        MiyaMotion.Host.Settings = prefs;
        try
        {
            var pageRoot = (StackPanel)pages.FindName("Page");

            // Page 0: Top Dock toggle must remain mounted and keep its Motion 0.2 surface alive while expanding child options.
            pages.ShowPage(0);
            Pump(40);
            var topDock = FindByAutomationName<CheckBox>(pageRoot, "顶部居中吸附（刘海模式）");
            Assert.NotNull(topDock);
            var navBefore = ((StackPanel)pages.FindName("Navigation")).Children[0];
            bool unloaded = false;
            topDock!.Unloaded += (_, _) => unloaded = true;
            topDock.IsChecked = true;
            Pump(45);
            Assert.False(unloaded);
            Assert.True(topDock.IsLoaded);
            Assert.Same(topDock, FindByAutomationName<CheckBox>(pageRoot, "顶部居中吸附（刘海模式）"));
            Assert.Same(navBefore, ((StackPanel)pages.FindName("Navigation")).Children[0]);
            var widthSlider = FindByAutomationName<Slider>(pageRoot, "收起宽度");
            Assert.NotNull(widthSlider);
            Assert.True(widthSlider!.IsVisible);
            var notchSegs = FindAll<Grid>(pageRoot).Where(g => MiyaMotion.Host.GetKind(g) == "Segments").ToArray();
            var notchSeg = Assert.Single(notchSegs);
            Assert.Single(notchSeg.Children.OfType<MiyaMotion.LiquidSurface>());
            var notchRadios = FindAll<RadioButton>(notchSeg).ToArray();
            Assert.Equal(3, notchRadios.Length);
            notchRadios[2].IsChecked = true;
            Pump(45);
            Assert.Equal(348d, prefs.TopDockWidth);
            Assert.Equal(348d, widthSlider.Value);
            Assert.False(unloaded);
            topDock.IsChecked = false;
            Pump(45);
            Assert.False(unloaded);
            Assert.False(widthSlider.IsVisible);

            // Page 2: Show Avatar & Breathing Animation toggles keep identity and toggle subordinate controls in-place.
            pages.ShowPage(2);
            Pump(40);
            var avatarToggle = FindByAutomationName<CheckBox>(pageRoot, "显示头像");
            var breathToggle = FindByAutomationName<CheckBox>(pageRoot, "呼吸动画");
            Assert.NotNull(avatarToggle);
            Assert.NotNull(breathToggle);
            avatarToggle!.IsChecked = !avatarToggle.IsChecked;
            breathToggle!.IsChecked = !breathToggle.IsChecked;
            Pump(45);
            Assert.True(avatarToggle.IsLoaded);
            Assert.True(breathToggle.IsLoaded);
            Assert.Same(avatarToggle, FindByAutomationName<CheckBox>(pageRoot, "显示头像"));
            Assert.Same(breathToggle, FindByAutomationName<CheckBox>(pageRoot, "呼吸动画"));
            avatarToggle.IsChecked = !avatarToggle.IsChecked;
            breathToggle.IsChecked = !breathToggle.IsChecked;

            // Page 6: Show Greetings toggle keeps identity.
            pages.ShowPage(6);
            Pump(40);
            var greetToggle = FindByAutomationName<CheckBox>(pageRoot, "显示问候");
            Assert.NotNull(greetToggle);
            greetToggle!.IsChecked = !greetToggle.IsChecked;
            Pump(45);
            Assert.True(greetToggle.IsLoaded);
            Assert.Same(greetToggle, FindByAutomationName<CheckBox>(pageRoot, "显示问候"));
            greetToggle.IsChecked = !greetToggle.IsChecked;

            // Page 8: Enable Visualizer toggle keeps identity and preview surface selector uses spaced Motion 0.2 Segments.
            pages.ShowPage(8);
            Pump(40);
            var visSeg = Assert.Single(FindAll<Grid>(pageRoot), g => MiyaMotion.Host.GetKind(g) == "Segments");
            Assert.Single(visSeg.Children.OfType<MiyaMotion.LiquidSurface>());
            var visRadios = FindAll<RadioButton>(visSeg).ToArray();
            Assert.Equal(3, visRadios.Length);
            double r0Right = visRadios[0].TranslatePoint(new Point(visRadios[0].ActualWidth, 0), visSeg).X;
            double r1Left = visRadios[1].TranslatePoint(new Point(0, 0), visSeg).X;
            double r1Right = visRadios[1].TranslatePoint(new Point(visRadios[1].ActualWidth, 0), visSeg).X;
            double r2Left = visRadios[2].TranslatePoint(new Point(0, 0), visSeg).X;
            Assert.True(r1Left - r0Right >= 4.0, $"Visualizer preview buttons 0-1 gap too tight: {r1Left - r0Right:F1}");
            Assert.True(r2Left - r1Right >= 4.0, $"Visualizer preview buttons 1-2 gap too tight: {r2Left - r1Right:F1}");
            visRadios[0].IsChecked = true;
            Pump(45);
            var visToggle = FindByAutomationName<CheckBox>(pageRoot, "启用音乐可视化");
            Assert.NotNull(visToggle);
            visToggle!.IsChecked = !visToggle.IsChecked;
            Pump(45);
            Assert.True(visToggle.IsLoaded);
            Assert.Same(visToggle, FindByAutomationName<CheckBox>(pageRoot, "启用音乐可视化"));
            visToggle.IsChecked = !visToggle.IsChecked;
            pages.ShowPage(4);
        }
        finally
        {
            MiyaMotion.Host.Settings = prevSettings;
        }
    }

    private static void CheckNormalBarResize(MainWindow island, AppearanceSettings prefs)
    {
        var host = (Grid)island.FindName("IslandHost");
        var border = (Border)island.FindName("IslandBorder");
        var header = (Grid)island.FindName("HeaderContent");
        var title = (IslandText)island.FindName("CompactText");
        var leftHandle = (Border)island.FindName("BarResizeLeft");
        var rightHandle = (Border)island.FindName("BarResizeRight");

        Assert.Equal(210d, host.Width);
        Assert.Equal(42d, host.Height);
        Assert.Equal(new CornerRadius(21), border.CornerRadius);
        Assert.Equal(Visibility.Visible, leftHandle.Visibility);
        Assert.Equal(Visibility.Visible, rightHandle.Visibility);
        Assert.True(leftHandle.IsHitTestVisible);
        Assert.True(rightHandle.IsHitTestVisible);
        Assert.Equal(System.Windows.Input.Cursors.SizeWE, leftHandle.Cursor);
        Assert.Equal(System.Windows.Input.Cursors.SizeWE, rightHandle.Cursor);

        double fontBefore = title.FontSize;
        double centerBefore = island.Left + island.Width / 2;
        island.ApplyLiveNormalBarResize(320, centerBefore, moveFast: false);
        Assert.Equal(320d, host.Width);
        Assert.Equal(320d, header.Width);
        Assert.Equal(42d, host.Height);
        Assert.Equal(new CornerRadius(21), border.CornerRadius);
        Assert.Equal(fontBefore, title.FontSize);
        Assert.Same(title, island.FindName("CompactText"));

        // Switching to Pill / Orb disables resize handles and preserves NormalBarWidth.
        prefs.RestStyle = "Pill";
        island.RefreshAppearance();
        Pump(350);
        Assert.Equal(Visibility.Collapsed, leftHandle.Visibility);
        Assert.False(leftHandle.IsHitTestVisible);
        Assert.Equal(320d, prefs.NormalBarWidth);

        prefs.RestStyle = "Orb";
        island.RefreshAppearance();
        Pump(350);
        Assert.Equal(Visibility.Collapsed, rightHandle.Visibility);
        Assert.False(rightHandle.IsHitTestVisible);

        // Switching back to Normal Bar restores saved width and re-enables handles.
        prefs.RestStyle = "Normal";
        island.RefreshAppearance();
        Pump(350);
        Assert.Equal(320d, host.Width);
        Assert.Equal(Visibility.Visible, leftHandle.Visibility);
        Assert.True(leftHandle.IsHitTestVisible);

        // Locked or Expanded disables handles cleanly.
        prefs.IslandLocked = true;
        Call(island, "UpdateIslandLockVisual");
        Assert.Equal(Visibility.Collapsed, leftHandle.Visibility);
        Assert.False(leftHandle.IsHitTestVisible);
        prefs.IslandLocked = false;
        Call(island, "UpdateIslandLockVisual");
        Assert.Equal(Visibility.Visible, leftHandle.Visibility);

        Call(island, "Expand");
        Pump(400);
        Assert.Equal(Visibility.Collapsed, leftHandle.Visibility);
        Call(island, "Collapse");
        Assert.False((bool)Field(island, "_barEdgeEntered")!);
        Assert.False((bool)Field(island, "_expanded")!);
        Pump(850);
        Assert.False((bool)Field(island, "_expanded")!);
        Assert.InRange(host.Width, 319.5, 320.5);
        Assert.Equal(Visibility.Visible, leftHandle.Visibility);

        // Reset to default 210 DIP for remaining test steps.
        island.ApplyLiveNormalBarResize(NormalBarWidthPolicy.DefaultWidth, centerBefore, moveFast: false);
        Assert.Equal(210d, host.Width);
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            foreach (var child in FindAll<T>(VisualTreeHelper.GetChild(root, i)))
                yield return child;
        }
    }

    private static T? FindByAutomationName<T>(DependencyObject root, string name) where T : DependencyObject
    {
        if (root is T match && System.Windows.Automation.AutomationProperties.GetName(match) == name)
            return match;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var found = FindByAutomationName<T>(VisualTreeHelper.GetChild(root, i), name);
            if (found is not null) return found;
        }
        return null;
    }

    private static void Pump(int ms){var frame=new DispatcherFrame();var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(ms)};timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame);}
}
