using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MiyaIsland.Controls;
using MiyaIsland.Services;
using static MiyaMotion.Tokens;

namespace MiyaMotion;

public partial class Stage : Window
{
    static ResourceDictionary Theme(string name) => new()
    {
        Source = new Uri($"/MiyaMotion;component/Theme/{name}.xaml", UriKind.Relative)
    };

    [STAThread]
    public static void Main()
    {
        try
        {
            var app = new Application();
            InputModality.Initialize();
            var resources = app.Resources.MergedDictionaries;
            var tokens = Theme("Tokens");
            tokens["Font.UI"] = tokens["Font.Display"] = new FontFamily(new Uri("pack://application:,,,/"),
                "./Assets/Fonts/#Miya Round, Microsoft YaHei UI, Segoe UI");
            resources.Add(tokens);
            foreach (string key in new[] { "Icons", "Focus", "LiveButtons", "LiveSlider", "LiveToggle", "TaskSegment", "LiveComboBox" })
                resources.Add(Theme(key));
            var window = new Stage();
            if (Environment.GetCommandLineArgs().Contains("--smoke"))
                window.Loaded += (_, _) => window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(window.Smoke));
            app.Run(window);
        }
        catch (Exception ex)
        {
            if (Environment.GetCommandLineArgs().Contains("--smoke"))
                File.WriteAllText("smoke.txt", ex.ToString());
            else MessageBox.Show(ex.ToString(), "Miya Motion");
            Environment.ExitCode = 1;
        }
    }

    readonly ResourceDictionary original = new();
    readonly Tokens tune = new();
    readonly FrameLoop frames;
    readonly List<Action> setup = new();
    readonly List<Action> defaults = new();
    readonly string[] songs = { "暮色漫游", "月光航线", "午后小憩", "雨夜来信" };
    readonly Axis play = new(), locked = new();
    int taps, song;
    bool classic, silent;
    bool Live => !classic && !silent;

    public Stage()
    {
        InitializeComponent();
        Viewport.MaxHeight = Math.Max(280, SystemParameters.WorkArea.Height - 70);
        Viewport.MaxWidth = Math.Max(340, SystemParameters.WorkArea.Width - 42);
        foreach (string key in new[] { "Buttons", "Toggle", "Slider", "ComboBox" })
            original.MergedDictionaries.Add(Theme(key));
        frames = new FrameLoop(message => Stats.Text = message);
        Closed += (_, _) => frames.Stop();
        Classic.Click += (_, _) => Select(true);
        Modern.Click += (_, _) => Select(false);
        Reduce.IsChecked = !SystemParameters.ClientAreaAnimation;
        Reduce.Click += (_, _) => Select(Classic.IsChecked == true);
        Quiet.Click += (_, _) => Select(Classic.IsChecked == true);
        Knob("时长倍率", .55, 1.8, 1, .05, v => tune.Time = v, v => $"{v:F2} ×");
        Knob("阻尼比", .76, 1.12, .88, .01, v => tune.Damping = v, v => $"{v:F2}");
        Knob("形变幅度", 0, 1.5, 1, .05, v => tune.Strain = v);
        Knob("回弹幅度", 0, 1.5, 1, .05, v => tune.Rebound = v);
        Knob("错峰间隔", 0, 70, 40, 5, v => tune.Stagger = v, v => $"{v:0} ms");
        Knob("材质反馈", 0, 1.5, 1, .05, v => tune.Light = v);
        Reset.Click += (_, _) => defaults.ForEach(reset => reset());
        Tap.Click += (_, _) => { Count.Text = $"× {++taps}"; ShowToast(true); };
        Hint.Click += (_, _) => ShowToast(toast.Target == 0);
        Bell.Click += (_, _) => Flip(locked, Locked, Unlocked);
        Play.Click += (_, _) => Flip(play, PauseSign, PlaySign);
        Previous.Click += (_, _) => Skip(-1);
        Next.Click += (_, _) => Skip(1);
        ConnectButtons();
        ConnectSelectors();
        ConnectReveals();
        ConnectIsland();
        Loaded += (_, _) => { Select(false); SetRows(true); };
    }

    void Knob(string label, double min, double max, double value, double step,
        Action<double> change, Func<double,string>? format = null)
    {
        var panel = new Grid { Height = 58 };
        var readout = new IslandText { HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Foreground = (Brush)FindResource("Brush.Lyric") };
        var slider = new Slider { Maximum = max, Minimum = min, Value = value, TickFrequency = step,
            SmallChange = step, LargeChange = step * 3, IsSnapToTickEnabled = true,
            Height = 28, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0,20,0,0) };
        System.Windows.Automation.AutomationProperties.SetName(slider, label);
        void Update()
        {
            change(slider.Value);
            readout.Text = format?.Invoke(slider.Value) ?? $"{slider.Value * 100:0} %";
            if (IsLoaded && Live) { frames.Wake(); ModeNote.Text = $"小岛展开 {Expand * tune.Time:0} ms  ·  按压 {Press * tune.Time:0} ms"; }
        }
        slider.ValueChanged += (_, _) => Update();
        Update();
        defaults.Add(() => slider.Value = value);
        panel.Children.Add(new IslandText { Text = label, VerticalAlignment = VerticalAlignment.Top });
        panel.Children.Add(readout);
        panel.Children.Add(slider);
        Parameters.Children.Add(panel);
    }

    void Select(bool baseline)
    {
        frames.Stop();
        Classic.IsChecked = baseline;
        Modern.IsChecked = !baseline;
        silent = Reduce.IsChecked == true || Quiet.IsChecked == true;
        classic = baseline && !silent;
        Parameters.IsEnabled = Reset.IsEnabled = Live;
        Parameters.Opacity = Live ? 1 : .54;
        ModeNote.Text = silent ? "已停用形变、错峰和高光跟随" :
            classic ? "原版模板  ·  参数暂时停用" : $"小岛展开 {Expand * tune.Time:0} ms  ·  按压 {Press * tune.Time:0} ms";
        Status.Text = (shader == null ? "基础玻璃" : "Liquid Glass") + "    /    " +
            (silent ? "静态反馈" : classic ? "原版对照" : "实时预览") + "    ·    不更改系统音量与正式版设置";
        Stats.Text = silent ? "静态" : "等待操作";
        foreach (var apply in setup) apply();
        DrawIcons(0, true);
    }

    void Apply(Control control, object key)
    {
        control.Style = (Style)(classic ? original[key] : Application.Current.FindResource(key));
        control.ApplyTemplate();
    }

    static T Part<T>(Control owner, string name) where T : class =>
        owner.Template.FindName(name, owner) as T ?? throw new InvalidOperationException($"{owner.Name}: {name}");

    bool Advance(Axis axis, double dt, double time, double damping = 0)
    {
        if (!Live) axis.Snap(axis.Target);
        else axis.Step(dt, time * tune.Time, damping > 0 ? damping : tune.Damping);
        return axis.Active;
    }

    void Skip(int direction)
    {
        song = (song + direction + songs.Length) % songs.Length;
        TitleLabel.Text = songs[song];
    }

    void Flip(Axis state, UIElement on, UIElement off)
    {
        state.Aim(1 - state.Target);
        if (Live) frames.Wake();
        else
        {
            state.Snap(state.Target);
            on.Opacity = state.X;
            off.Opacity = 1 - state.X;
        }
    }

    bool DrawIcons(double dt, bool reset = false)
    {
        if (!reset && !play.Active && !locked.Active) return false;
        if (reset) { play.Snap(play.Target); locked.Snap(locked.Target); }
        bool moving = Advance(play, dt, Glyph, .94) | Advance(locked, dt, Glyph, .94);
        PauseSign.Opacity = Unit(play.X);
        PlaySign.Opacity = 1 - PauseSign.Opacity;
        Locked.Opacity = Unit(locked.X);
        Unlocked.Opacity = 1 - Locked.Opacity;
        return moving;
    }

    void Smoke()
    {
        UpdateLayout();
        var snapshot = new RenderTargetBitmap((int)Viewport.ActualWidth, (int)Viewport.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        snapshot.Render(Viewport);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(snapshot));
        using (var stream = File.Create("stage.png")) png.Save(stream);
        foreach (bool baseline in new[] { true, false })
        {
            Select(baseline);
            UpdateLayout();
            foreach (var button in new ButtonBase[] { Island, Play, Bell, Tap, Fold, Hint })
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Switch.IsChecked = true;
            Volume.Value = 19;
            Menu.IsDropDownOpen = true;
            UpdateLayout();
            Menu.IsDropDownOpen = false;
        }
        Reduce.IsChecked = true;
        Select(false);
        if (taps != 2 || Volume.Value != 19 || Transport.IsEnabled || !silent)
            throw new InvalidOperationException("State mismatch");
        File.WriteAllText("smoke.txt", "PASS  " + Status.Text);
        Close();
    }
}
