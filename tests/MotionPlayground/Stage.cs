using System.IO;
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

    enum Edition { Original, One, Two }
    Edition edition = Edition.Two;
    bool detailPage = true;
    bool Kinetic => Live && edition == Edition.Two;
    readonly List<Action> refresh = new();
    readonly List<Action> detach = new();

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
        Classic.Click += (_, _) => Select(Edition.Original);
        First.Click += (_, _) => Select(Edition.One);
        Second.Click += (_, _) => Select(Edition.Two);
        DetailTab.Click += (_, _) => SetPage(true);
        BasicTab.Click += (_, _) => SetPage(false);
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key is Key.D0 or Key.D1 or Key.D2)
            {
                Select(e.Key == Key.D0 ? Edition.Original : e.Key == Key.D1 ? Edition.One : Edition.Two);
                e.Handled = true;
            }
        };
        Reduce.IsChecked = !SystemParameters.ClientAreaAnimation;
        Reduce.Click += (_, _) => Select(edition);
        Quiet.Click += (_, _) => Select(edition);
        Knob("动态形变强度", 0, 1.5, 1, .05, v => tune.Dynamic = v, hint: "控制轮廓两端的挤压与拉伸");
        Knob("速度敏感度", 0, 2, 1, .05, v => tune.Sensitivity = v, hint: "调高后，慢拖也会拉出尾迹");
        Knob("尾部惯性", 0, 1.8, 1, .05, v => tune.Inertia = v, hint: "控制急停时后缘收回的节奏");
        Knob("材质联动", 0, 1.5, 1, .05, v => tune.Coupling = v, hint: "让高光、折射和阴影跟随受力");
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
        Loaded += (_, _) => { Select(Edition.Two); SetRows(true); };
    }

    void Knob(string label, double min, double max, double value, double step,
        Action<double> change, Func<double,string>? format = null, string? hint = null)
    {
        var panel = new Grid { Height = hint == null ? 51 : 76 };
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
            if (IsLoaded && Live)
            {
                UpdateNote();
                foreach (var invalidate in refresh) invalidate();
                frames.Wake();
            }
        }
        slider.ValueChanged += (_, _) => Update();
        Update();
        defaults.Add(() => slider.Value = value);
        panel.Children.Add(new IslandText { Text = label, VerticalAlignment = VerticalAlignment.Top });
        panel.Children.Add(readout);
        panel.Children.Add(slider);
        if (hint != null)
            panel.Children.Add(new IslandText { Text = hint, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0,47,0,0), Style = (Style)FindResource("Caption") });
        (hint == null ? BasicControls : DetailControls).Children.Add(panel);
    }

    void SetPage(bool details)
    {
        if (edition == Edition.Two) detailPage = details;
        bool show = edition == Edition.Two && detailPage;
        DetailTab.IsChecked = show;
        BasicTab.IsChecked = !show;
        DetailTab.IsEnabled = edition == Edition.Two;
        DetailControls.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BasicControls.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }

    void UpdateNote()
    {
        double press = Kinetic ? Dynamics.PressMs : Press;
        ModeNote.Text = silent ? "已暂停运动，关闭静态选项可恢复" : classic ? "原版模板  ·  参数暂时停用" :
            $"小岛展开 {Expand * tune.Time:0} ms  ·  按压 {press * tune.Time:0} ms";
    }

    bool initialized;
    void Select(Edition next)
    {
        bool still = Reduce.IsChecked == true || Quiet.IsChecked == true;
        Classic.IsChecked = next == Edition.Original;
        First.IsChecked = next == Edition.One;
        Second.IsChecked = next == Edition.Two;
        if (initialized && edition == next && still == silent) return;
        initialized = true;
        frames.Stop();
        foreach (var remove in detach) remove();
        detach.Clear();
        edition = next;
        silent = still;
        classic = next == Edition.Original && !silent;
        SetPage(detailPage);
        Parameters.IsEnabled = Reset.IsEnabled = Live;
        Parameters.Opacity = Live ? 1 : .54;
        UpdateNote();
        Status.Text = (shader == null ? "基础玻璃" : "Liquid Glass") + "    /    " +
            (silent ? "静态反馈" : classic ? "原版对照" : "实时预览") + "    ·    Ctrl + 1 / 2  快速对照";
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

}
