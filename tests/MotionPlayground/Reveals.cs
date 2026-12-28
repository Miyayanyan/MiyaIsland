using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MiyaIsland.Controls;
using MiyaIsland.Services;
using static MiyaMotion.Tokens;

namespace MiyaMotion;

public partial class Stage
{
    // Only the painted child moves. Its parent owns a fixed hit rectangle.
    sealed class Reveal
    {
        readonly TranslateTransform offset = new();
        readonly FrameworkElement visual;
        readonly Axis axis = new();
        readonly double distance;
        public bool Open => axis.Target == 1;
        public Reveal(FrameworkElement visual, double distance = Travel)
        {
            this.visual = visual;
            this.distance = distance;
            visual.RenderTransform = offset;
        }
        public void Set(bool visible, double delay, bool instant)
        {
            if (instant) axis.Snap(visible ? 1 : 0);
            else axis.Aim(visible ? 1 : 0, delay);
            Draw();
        }
        void Draw()
        {
            visual.Opacity = Unit(axis.X);
            offset.Y = Math.Round((1 - Unit(axis.X)) * distance);
        }
        public bool Tick(Stage stage, double dt, int duration)
        {
            if (!axis.Active) return false;
            bool active = stage.Advance(axis, dt, Open ? duration : Exit, 1);
            Draw();
            return active;
        }
    }

    readonly List<Reveal> rows = new(), items = new();
    readonly Axis toast = new(), popup = new();
    bool listVisible;
    readonly TranslateTransform lift = new(), checkShift = new();
    readonly Flow toastFlow = new(), menuFlow = new();

    void SetRows(bool visible)
    {
        listVisible = visible;
        Fold.Content = visible ? "收起列表" : "展开列表";
        for (int i = 0; i < rows.Count; i++)
            rows[i].Set(visible, visible ? tune.Delay(i) : 0, !Live);
        Rows.BeginAnimation(OpacityProperty, null);
        if (classic && visible) Motion.Reveal(Rows, false);
        if (Live) frames.Wake();
    }

    void ShowToast(bool visible)
    {
        Hint.Content = visible ? "关闭" : "提示";
        toast.Aim(visible ? 1 : 0);
        if (Live) frames.Wake();
        else
        {
            toast.Snap(toast.Target);
            DrawToast();
            if (classic && visible) Motion.Reveal(Toast, false);
            else Toast.BeginAnimation(OpacityProperty, null);
        }
    }

    void DrawToast()
    {
        Toast.Opacity = Unit(toast.X);
        var phase = toastFlow.State;
        checkShift.Y = Kinetic ? tune.Flex * (2.7 * phase.Front - 1.5 * phase.Tail) : 0;
        lift.Y = Live ? Math.Round((1 - Unit(toast.X)) * 6) : 0;
    }

    void ConnectReveals()
    {
        Toast.RenderTransform = lift;
        ToastCheck.RenderTransform = checkShift;
        Fold.Click += (_, _) => SetRows(!listVisible);
        var names = new[] { "今日计划", "休息片刻", "旅行准备", "睡前清单" };
        string[][] data =
        {
            new[] { "整理灵感", "回复消息", "完成草图", "备份文件" },
            new[] { "泡一杯茶", "远眺窗外", "伸展肩颈", "散步十分钟" },
            new[] { "确认行程", "整理相机", "带上耳机", "检查车票" },
            new[] { "放下手机", "给猫添水", "定好闹钟", "关上台灯" }
        };
        var labels = new List<IslandText>();
        for (int i = 0; i < names.Length; i++)
        {
            var label = new IslandText { Text = names[i], VerticalAlignment = VerticalAlignment.Center };
            var item = new ComboBoxItem();
            // SelectionBox must not share a UIElement with the open Popup.
            item.Content = names[i];
            Menu.Items.Add(item);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 34 };
            row.Children.Add(new IslandText { Text = $"0{i+1}", Width = 34, Foreground = (Brush)FindResource("Brush.Lyric"),
                FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            labels.Add(label);
            row.Children.Add(label);
            Rows.Children.Add(row);
            rows.Add(new Reveal(row));
        }
        Menu.SelectionChanged += (_, _) =>
        {
            if (Menu.SelectedIndex < 0) return;
            for (int i = 0; i < labels.Count; i++) labels[i].Text = data[Menu.SelectedIndex][i];
        };
        Menu.SelectedIndex = 0;
        var glass = new ScaleTransform();
        var offset = new TranslateTransform();
        var arrow = new RotateTransform();
        void PaintPopup()
        {
            if (Kinetic)
            {
                var phase = menuFlow.State;
                arrow.Angle = 180 * Unit(popup.X) + tune.Flex * 5 * phase.Acceleration;
                glass.ScaleX = 1 - .026 * tune.Flex * phase.Energy;
                glass.ScaleY = 1 + tune.Flex * (.026 * phase.Front - .016 * phase.Tail)
                                  - .12 * (1 - Unit(popup.X)) * tune.Strain;
                offset.Y = -5 * (1 - Unit(popup.X)) - tune.Flex * 2 * phase.Tail;
                return;
            }
            glass.ScaleY = 1 - .12 * (1 - Unit(popup.X)) * tune.Strain;
            offset.Y = -5 * (1 - Unit(popup.X));
        }
        Menu.DropDownOpened += (_, _) =>
        {
            if (!Live) return;
            var background = Part<Grid>(Menu, "PopupGlass");
            Stretch(background, glass, offset);
            background.RenderTransformOrigin = new Point(.5,0);
            popup.Aim(1);
            PaintPopup();
            if (items.Count == 0)
            {
                foreach (ComboBoxItem entry in Menu.Items)
                {
                    entry.ApplyTemplate();
                    var root = Part<Grid>(entry, "Root");
                    items.Add(new Reveal((FrameworkElement)root.Children[1], -5));
                }
            }
            for (int i = 0; i < items.Count; i++) items[i].Set(true, tune.Delay(i), false);
            frames.Wake();
        };
        Menu.DropDownClosed += (_, _) =>
        {
            popup.Aim(0);
            foreach (var item in items) item.Set(false, 0, false);
            if (Live) frames.Wake();
        };
        setup.Add(() =>
        {
            Menu.IsDropDownOpen = false;
            foreach (var item in items) item.Set(true, 0, true);
            items.Clear();
            popup.Snap(0);
            glass.ScaleX = glass.ScaleY = 1;
            toastFlow.Reset();
            menuFlow.Reset();
            offset.Y = 0;
            arrow.Angle = 0;
            Apply(Menu, typeof(ComboBox));
            if (Kinetic)
            {
                var icon = Part<Grid>(Menu, "Root").Children.OfType<IconView>().Single();
                var normal = icon.RenderTransform;
                icon.RenderTransform = arrow;
                detach.Add(() => icon.RenderTransform = normal);
            }
            foreach (ComboBoxItem entry in Menu.Items)
                entry.Style = (Style)(classic ? original[typeof(ComboBoxItem)] : Application.Current.FindResource(typeof(ComboBoxItem)));
            foreach (var row in rows) row.Set(listVisible, 0, true);
            Rows.BeginAnimation(OpacityProperty, null);
            Toast.BeginAnimation(OpacityProperty, null);
            toast.Snap(toast.Target);
            DrawToast();
        });
        frames.Add(dt =>
        {
            if (!Live) return false;
            bool active = false;
            if (toast.Active || toastFlow.Active)
            {
                double duration = toast.Target == 1 ? Card : Exit;
                if (Kinetic)
                {
                    toastFlow.Follow(toast, dt, duration, 1, 1, 8, tune);
                    active |= toast.Active || toastFlow.Active;
                }
                else active |= Advance(toast, dt, duration, 1);
                DrawToast();
            }
            if (popup.Active || menuFlow.Active)
            {
                if (Kinetic)
                {
                    menuFlow.Follow(popup, dt, MenuTime, .98, 1, 8, tune);
                    active |= popup.Active || menuFlow.Active;
                }
                else active |= Advance(popup, dt, MenuTime, .98);
                PaintPopup();
            }
            foreach (var item in items) active |= item.Tick(this, dt, MenuTime);
            foreach (var row in rows) active |= row.Tick(this, dt, Row);
            return active;
        });
    }
}
