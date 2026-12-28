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
        Border? rim = null, shadow = null;
        var contact = new Contact();
        var glyph = new TranslateTransform();
        LiquidSurface? surface = null;
        bool dirty = false;
        refresh.Add(() => dirty = true);

        void PaintContact()
        {
            if (surface == null) return;
            double u = 2 * x.X - 1, v = 2 * y.X - 1;
            var shell = Outline.Button(button.ActualWidth, button.ActualHeight, u, v, contact, icon, tune);
            var flow = contact.Flow;
            double gain = tune.Material;
            double depth = Unit(contact.Depth);
            double hover = Unit(light.X);
            double reaction = gain * (.58 * depth + .42 * flow.Energy);
            surface.Paint(shell, .5 + .42 * u, .32 + .28 * v + .22 * reaction,
                .13 * hover * tune.Light + .21 * reaction,
                (icon ? .068 : .16) + .23 * hover * tune.Light + .31 * reaction,
                -u * gain * (.47 * hover + .73 * depth),
                2.25 - 1.83 * Unit(depth * gain) - .48 * flow.Tail * gain,
                icon || button == Fold ? .085 * hover : .2 - .09 * Unit(depth * gain));
            if (!icon) return;
            // Icon art has its own translation only. Text has no transform.
            glyph.X = tune.Flex * u * (.58 * hover + .52 * depth);
            glyph.Y = tune.Flex * (.48 * v * hover + .94 * contact.Pressure - .67 * flow.Tail);
        }

        void Paint()
        {
            if (Kinetic) { PaintContact(); return; }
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
            dirty = false;
            surface = null;
            contact.Reset(button.IsPressed);
            pressure.Snap(0);
            after.Snap(0);
            x.Snap(.5);
            y.Snap(.5);
            light.Snap(button.IsMouseOver ? 1 : 0);
            if (classic) { rim = null; return; }
            var layer = Part<Border>(button, "BackgroundLayer");
            if (shadow != null) shadow.Opacity = Kinetic ? 0 : .16;
            if (Kinetic)
            {
                surface = new LiquidSurface(button.Background);
                Overlay(Part<Grid>(button, "Root"), layer, surface);
                if (icon && button.Content is FrameworkElement graphic)
                {
                    graphic.RenderTransform = glyph;
                    detach.Add(() => graphic.ClearValue(RenderTransformProperty));
                }
                PaintContact();
                return;
            }
            if (layer.RenderTransform != squeeze)
            {
                layer.RenderTransform = squeeze;
                var stack = (Grid)layer.Child;
                stack.Children.Add(new Border { CornerRadius = layer.CornerRadius, Background = shine, IsHitTestVisible = false });
                rim = new Border { BorderBrush = Brushes.White, BorderThickness = new Thickness(1),
                    CornerRadius = layer.CornerRadius, IsHitTestVisible = false };
                stack.Children.Add(rim);
                if (!icon && button != Fold)
                    Part<Grid>(button, "Root").Children.Insert(0, shadow = new Border { CornerRadius = layer.CornerRadius,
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
                if (Kinetic)
                {
                    contact.Set(button.IsPressed);
                    Refresh();
                    return;
                }
                if (button.IsPressed) pressure.Aim(1);
                else pressure.Release(tune.Rebound, Release * tune.Time / 1000);
                after.Aim(button.IsPressed ? 1 : 0);
                Refresh();
            });
        button.SizeChanged += (_, _) => { if (Kinetic) PaintContact(); };
        button.MouseEnter += (_, _) => { light.Aim(1); Refresh(); };
        button.MouseLeave += (_, _) =>
        {
            light.Aim(0);
            if (Kinetic) { x.Aim(.5); y.Aim(.5); }
            Refresh();
        };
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
            if (Kinetic)
            {
                contact.Step(dt, tune, icon);
                dirty = contact.Active | Advance(light, dt, Glyph, 1)
                    | Advance(x, dt, 104, 1) | Advance(y, dt, 104, 1);
                PaintContact();
                return dirty;
            }
            int duration = button.IsPressed ? Press : icon ? Glyph : Release;
            dirty = Advance(pressure, dt, duration, button.IsPressed ? 1 : tune.Damping)
                | Advance(light, dt, Glyph, 1) | Advance(after, dt, duration + Follow, 1)
                | Advance(x, dt, 112, 1) | Advance(y, dt, 112, 1);
            Paint();
            return dirty;
        });
    }

    // Keep the native visual arranged for pointer capture, tab order and focus
    // adorners. The overlay is never a hit target, including outside its bounds.
    void Overlay(Panel parent, FrameworkElement native, FrameworkElement art)
    {
        var opacity = native.Opacity;
        var hitTest = native.IsHitTestVisible;
        native.IsHitTestVisible = false;
        native.Opacity = 0;
        parent.Children.Insert(parent.Children.IndexOf(native), art);
        detach.Add(() =>
        {
            parent.Children.Remove(art);
            native.Opacity = opacity;
            native.IsHitTestVisible = hitTest;
        });
    }

    static TransformGroup Stretch(FrameworkElement surface, ScaleTransform scale, TranslateTransform move)
    {
        var group = new TransformGroup { Children = { scale, move } };
        surface.RenderTransformOrigin = new Point(.5, .5);
        surface.RenderTransform = group;
        return group;
    }

}
