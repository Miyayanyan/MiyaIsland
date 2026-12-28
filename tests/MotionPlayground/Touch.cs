using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static MiyaMotion.Tokens;

namespace MiyaMotion;

public partial class Stage
{
    void ConnectButtons()
    {
        frames.Add(dt => DrawIcons(dt));
        foreach (var button in new[] { Tap, Bell, Previous, Play, Next, Fold, Hint })
            AttachGlass(button, button == Bell || button == Previous || button == Next || button == Play);
    }

    void AttachGlass(Button button, bool icon)
    {
        var pressure = new Axis();
        var light = new Axis();
        var after = new Axis();
        var x = new Axis(.5);
        var y = new Axis(.5);
        var squeeze = new ScaleTransform();
        var shadowShift = new TranslateTransform();
        var shine = new RadialGradientBrush(Colors.White, Colors.Transparent) { RadiusX = .68, RadiusY = .94 };
        Border? rim = null;
        bool dirty = false;

        void Paint()
        {
            if (classic || rim == null) return;
            double p = silent ? 0 : Math.Max(-.82, Math.Min(1, pressure.X)) * tune.Strain;
            double glow = silent ? .055 * light.Target : Unit(light.X) * tune.Light;
            double load = silent ? pressure.Target : Unit(after.X) * tune.Light;
            // The outline widens at the shoulders while shortening vertically.
            // The highlight moves into the well under load, then travels back.
            squeeze.ScaleX = 1 + (icon ? .009 : .014) * p;
            squeeze.ScaleY = 1 - (icon ? .023 : .036) * p;
            shadowShift.Y = 2 - 1.6 * Unit(load);
            shine.Center = shine.GradientOrigin = silent ? new Point(.5,.5) :
                new Point(.5 + (x.X - .5) * .85, .12 + y.X * .6 + load * .18);
            shine.Opacity = Unit(.105 * glow + .095 * load);
            rim.Opacity = Unit(.045 + .12 * glow + .18 * load);
        }
        setup.Add(() =>
        {
            Apply(button, icon ? "Button.Icon" : button == Fold ? "Button.Ghost" : "Button.Glass");
            pressure.Snap(0);
            after.Snap(0);
            light.Snap(button.IsMouseOver ? 1 : 0);
            if (classic) { rim = null; return; }
            var layer = Part<Border>(button, "BackgroundLayer");
            if (layer.RenderTransform != squeeze)
            {
                layer.RenderTransform = squeeze;
                var stack = (Grid)layer.Child;
                stack.Children.Add(new Border { CornerRadius = layer.CornerRadius, Background = shine, IsHitTestVisible = false });
                rim = new Border { BorderBrush = Brushes.White, BorderThickness = new Thickness(1),
                    CornerRadius = layer.CornerRadius, IsHitTestVisible = false };
                stack.Children.Add(rim);
                if (!icon && button != Fold)
                    Part<Grid>(button, "Root").Children.Insert(0, new Border { CornerRadius = layer.CornerRadius,
                        Background = Brushes.Black, Opacity = .16, RenderTransform = shadowShift, IsHitTestVisible = false });
            }
            Paint();
        });
        void Refresh()
        {
            if (Live) { dirty = true; frames.Wake(); }
            else Paint();
        }
        DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, typeof(Button))
            .AddValueChanged(button, (_, _) =>
            {
                if (classic) return;
                if (button.IsPressed) pressure.Aim(1);
                else pressure.Release(tune.Rebound, Release * tune.Time / 1000);
                after.Aim(button.IsPressed ? 1 : 0);
                Refresh();
            });
        button.MouseEnter += (_, _) => { light.Aim(1); Refresh(); };
        button.MouseLeave += (_, _) => { light.Aim(0); Refresh(); };
        button.MouseMove += (_, e) =>
        {
            if (!Live) return;
            var point = e.GetPosition(button);
            x.Aim(Unit(point.X / Math.Max(1, button.ActualWidth)));
            y.Aim(Unit(point.Y / Math.Max(1, button.ActualHeight)));
            Refresh();
        };
        frames.Add(dt =>
        {
            if (!Live || !dirty) return false;
            int duration = button.IsPressed ? Press : icon ? Glyph : Release;
            dirty = Advance(pressure, dt, duration, button.IsPressed ? 1 : tune.Damping)
                | Advance(light, dt, Glyph, 1) | Advance(after, dt, duration + Follow, 1)
                | Advance(x, dt, 112, 1) | Advance(y, dt, 112, 1);
            Paint();
            return dirty;
        });
    }

    static TransformGroup Stretch(FrameworkElement surface, ScaleTransform scale, TranslateTransform move)
    {
        var group = new TransformGroup { Children = { scale, move } };
        surface.RenderTransformOrigin = new Point(.5, .5);
        surface.RenderTransform = group;
        return group;
    }

    void ConnectSelectors()
    {
        var position = new Axis();
        var pigment = new Axis();
        var segment = new Axis();
        var drag = new Axis();
        var rail = new TranslateTransform();
        var travel = new TranslateTransform();
        var thumb = new ScaleTransform();
        var knob = new ScaleTransform();
        var pill = new ScaleTransform();
        Stretch(Pill, pill, travel);
        Border? fill = null;
        var tabs = Segments.Children.Cast<ToggleButton>().ToArray();
        void Paint()
        {
            if (classic || fill == null) return;
            double stretch = Unit(Math.Abs(position.V) * tune.Time / 14) * tune.Strain;
            rail.X = position.X * 16;
            thumb.ScaleX = 1 + .19 * stretch;
            thumb.ScaleY = 1 - .083 * stretch;
            fill.Opacity = Unit(pigment.X);
            travel.X = segment.X * 80;
            double speed = Unit(Math.Abs(segment.V) * tune.Time / 14) * tune.Strain;
            pill.ScaleX = 1 + .145 * speed;
            pill.ScaleY = 1 - .048 * speed;
            knob.ScaleX = 1 + .135 * drag.X * tune.Strain;
            knob.ScaleY = 1 - .066 * drag.X * tune.Strain;
        }
        void Changed()
        {
            if (Live) frames.Wake();
            else if (silent)
            {
                position.Snap(position.Target);
                pigment.Snap(pigment.Target);
                segment.Snap(segment.Target);
                drag.Snap(0);
                Paint();
            }
        }
        void ToggleChanged(object? sender, RoutedEventArgs e)
        {
            position.Aim(Switch.IsChecked == true ? 1 : 0);
            pigment.Aim(position.Target);
            Changed();
        }
        Switch.Checked += ToggleChanged;
        Switch.Unchecked += ToggleChanged;
        void Choose(int index)
        {
            for (int i = 0; i < tabs.Length; i++) tabs[i].IsChecked = i == index;
            segment.Aim(index);
            Changed();
        }
        for (int i = 0; i < tabs.Length; i++)
        {
            int index = i;
            tabs[i].Click += (_, _) => Choose(index);
            tabs[i].KeyDown += (_, e) =>
            {
                if (e.Key != Key.Left && e.Key != Key.Right) return;
                int next = (index + (e.Key == Key.Left ? 2 : 1)) % 3;
                Choose(next);
                tabs[next].Focus();
                e.Handled = true;
            };
        }
        VolumeReadout.Text = $"{Volume.Value:0} %";
        Volume.ValueChanged += (_, _) => VolumeReadout.Text = $"{Volume.Value:0} %";
        // Track.Value and the native Thumb keep full control of pointer capture.
        Volume.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) =>
        {
            if (Live) { drag.Aim(1); frames.Wake(); }
        }), true);
        Volume.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            if (Live) { drag.Release(.57 * tune.Rebound, Release * tune.Time / 1000); frames.Wake(); }
        }), true);
        setup.Add(() =>
        {
            Apply(Switch, "ToggleSwitch");
            Apply(Volume, typeof(Slider));
            Pill.Visibility = classic ? Visibility.Hidden : Visibility.Visible;
            foreach (var tab in tabs)
                if (classic) tab.ClearValue(TemplateProperty);
                else tab.Template = (ControlTemplate)FindResource("Bare");
            if (classic) return;
            fill = Part<Border>(Switch, "OnTrack");
            Stretch(Part<Grid>(Switch, "SwitchThumb"), thumb, rail);
            var inner = Part<Thumb>(Volume, "SliderThumb");
            inner.ApplyTemplate();
            Part<Grid>(inner, "Knob").RenderTransform = knob;
            position.Snap(Switch.IsChecked == true ? 1 : 0);
            pigment.Snap(position.X);
            segment.Snap(segment.Target);
            drag.Snap(0);
            Paint();
        });
        frames.Add(dt =>
        {
            if (!Live) return false;
            double damping = Math.Max(.78, tune.Damping + .1 * (1 - tune.Rebound));
            bool active = Advance(position, dt, Toggle, damping) | Advance(pigment, dt, Toggle + Follow, 1)
                | Advance(segment, dt, Segment, damping) | Advance(drag, dt, drag.Target == 1 ? Drag : Release);
            Paint();
            return active;
        });
    }
}
