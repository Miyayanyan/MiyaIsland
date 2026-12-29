using System.Windows.Controls;
using System.Windows.Media;
namespace MiyaMotion;

public partial class Host
{
    internal Action<int> Navigation(Grid track, Border lens, int initial)
    {
        var glass = new Runner(SurfaceKind.Segment);
        var axis = new Axis(initial);
        glass.Mount(this,lens,lens.Background);
        glass.Art!.SetBinding(LiquidSurface.FillProperty, new System.Windows.Data.Binding("Background") { Source = lens });
        glass.TrackLight(this,track);
        foreach(var button in track.Children.OfType<Panel>().SelectMany(p=>p.Children.OfType<Button>()))
        {
            var b=button;
            Pressure(b,down=>{
                if(!Kinetic)return;
                glass.Contact(down,Dynamics.Signed((b.TranslatePoint(new System.Windows.Point(),track).X/lens.Width)-axis.X));
                frames.Wake();
            });
        }
        void Draw()
        {
            glass.Art!.Width=lens.Width;
            glass.Paint(axis.X*lens.Width,2*lens.Width,glass.Flow,tune);
        }
        frames.Add(dt=>{
            if(!Kinetic){axis.Snap(axis.Target);glass.Rest();}
            else glass.Follow(axis,dt,tune.Damping,tune);
            Draw();
            return axis.Active||glass.Moving;
        });
        Draw();
        return index=>{axis.Aim(index);frames.Prime();frames.Wake();};
    }

    void Segments(Grid root)
    {
        var buttons = ((Panel)root.Children[0]).Children.OfType<RadioButton>().ToArray();
        var lens = new Border { Width = 1, Height = 28, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        root.Children.Insert(0, lens);
        var glass = new Runner(SurfaceKind.Segment);
        glass.Mount(this, lens, Brushes.Transparent);
        glass.Art!.SetResourceReference(LiquidSurface.FillProperty, "Brush.Primary");
        glass.TrackLight(this, root);
        cleanup.Add(() => root.Children.Remove(lens));
        var position = new Axis();
        var width = new Axis();
        var flow = new Flow();
        void Draw()
        {
            glass.Paint(position.X, Math.Max(0, root.ActualWidth - width.X), flow.State, tune, width.X);
        }
        void Select(bool animate, bool fromResize = false)
        {
            var tab = buttons.FirstOrDefault(b => b.IsChecked == true);
            if (tab == null)
            {
                glass.Art.Opacity = 0;
                return;
            }
            if (tab.ActualWidth <= 2) return;
            double x = tab.TranslatePoint(new System.Windows.Point(), root).X + 1;
            double w = tab.ActualWidth - 2;
            if (fromResize && width.X > 0 && Math.Abs(x - position.Target) <= 0.5 && Math.Abs(w - width.Target) <= 0.5)
                return;
            bool wasHidden = glass.Art.Opacity < 0.5;
            glass.Art.Opacity = 1;
            glass.Art.Width = w;
            if (animate && Kinetic && width.X > 0 && !wasHidden)
            {
                position.Aim(x);
                width.Aim(w);
                frames.Prime();
                frames.Wake();
            }
            else
            {
                position.Snap(x);
                width.Snap(w);
                flow.Reset();
                glass.Rest();
                Draw();
            }
        }
        System.Windows.RoutedEventHandler changed = (_, _) => Select(true);
        System.Windows.RoutedEventHandler uncheckedHandler = (_, _) =>
        {
            if (buttons.All(b => b.IsChecked != true))
                glass.Art.Opacity = 0;
        };
        System.Windows.SizeChangedEventHandler resize = (_, _) => Select(false, fromResize: true);
        foreach (var b in buttons)
        {
            b.ApplyTemplate();
            var surface = (Border)b.Template.FindName("Surface", b);
            surface.Background = Brushes.Transparent;
            b.Checked += changed;
            b.Unchecked += uncheckedHandler;
            b.SizeChanged += resize;
            cleanup.Add(() => {
                surface.ClearValue(Border.BackgroundProperty);
                b.Checked -= changed;
                b.Unchecked -= uncheckedHandler;
                b.SizeChanged -= resize;
            });
            Pressure(b, down => {
                if (!Kinetic) return;
                glass.Contact(down, Math.Sign(b.TranslatePoint(new System.Windows.Point(), root).X + 1 - position.X));
                frames.Wake();
            });
        }
        frames.Add(dt => {
            if (!Kinetic) { Select(false); return false; }
            flow.Follow(position, dt, Tokens.Segment, tune.Damping, 1, Dynamics.SegmentSpeed, tune);
            width.Step(dt, Tokens.Segment, tune.Damping);
            glass.Step(dt, tune);
            Draw();
            return position.Active || width.Active || flow.Active || glass.Moving;
        });
        Select(false);
    }

    internal Action<Button, bool> VerticalNavigation(Grid host, Border indicator, IReadOnlyList<Button> buttons, TranslateTransform? mirrorOffset = null)
    {
        var offset = new TranslateTransform();
        var art = new LiquidSurface(indicator.Background)
        {
            Height = indicator.Height,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
            VerticalAlignment = System.Windows.VerticalAlignment.Top,
            RenderTransform = offset,
            Opacity = 0
        };
        art.SetBinding(LiquidSurface.FillProperty, new System.Windows.Data.Binding("Background") { Source = indicator });
        Overlay(host, indicator, art);

        var posY = new Axis();
        var flow = new Flow();
        var load = new Contact();
        var pull = new Axis();
        var hover = new Axis();
        var cursorX = new Axis(0.5);
        bool ready = false;
        Button? current = null;
        Button? pressedButton = null;
        var rowShifts = new Dictionary<Button, TranslateTransform>();
        double lastWidth = 0;
        double lastHeight = 0;

        void Draw()
        {
            double w = host.ActualWidth;
            double h = current is { ActualHeight: > 1 } ? current.ActualHeight : indicator.Height;
            if (w < 1 || h < 1) return;
            art.Height = h;
            double maxTop = Math.Max(0, host.ActualHeight - h);
            double y = posY.X < 0 ? -Dynamics.Reach(-posY.X, .52) :
                posY.X > maxTop ? maxTop + Dynamics.Reach(posY.X - maxTop, .52) : posY.X;
            offset.Y = y;
            if (mirrorOffset != null) mirrorOffset.Y = y;
            var f = flow.State;
            var shape = Outline.MovingVertical(w, h, f, load.Pressure, pull.X, y + .7, maxTop - y + .7, tune);
            double light = tune.Material;
            double push = Tokens.Unit(load.Depth);
            double energy = light * (.46 * f.Energy + .54 * push);
            double sheen = hover.X * tune.Light;
            double u = Tokens.Unit(.38 + .32 * (cursorX.X * 2 - 1) * hover.X);
            double v = Tokens.Unit(.24 + .32 * f.Front - .16 * f.Tail + .10 * pull.X * push);
            art.Paint(shape, u, v, .10 + .28 * energy + .10 * sheen,
                .14 + .38 * energy + .10 * sheen, 0,
                1.3 + .52 * Math.Abs(f.Tail * light) - .75 * push * light, .10 + .08 * energy);
            foreach (var pair in rowShifts)
            {
                pair.Value.Y = pair.Key == pressedButton ? .95 * load.Pressure - .45 * load.Flow.Tail : 0;
            }
        }

        void Select(Button target, bool animate)
        {
            current = target;
            if (!host.IsLoaded || host.ActualWidth < 1 || target.ActualHeight < 1)
            {
                host.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (current == target && !ready) Select(target, animate: false);
                }), System.Windows.Threading.DispatcherPriority.Loaded);
                return;
            }
            double targetY = target.TranslatePoint(new System.Windows.Point(0, 0), host).Y;
            art.Opacity = 1;
            if (animate && ready && Kinetic)
            {
                posY.Aim(targetY);
                frames.Prime();
                frames.Wake();
            }
            else
            {
                posY.Snap(targetY);
                flow.Reset();
                load.Reset();
                pull.Snap(0);
                ready = true;
                Draw();
            }
        }

        System.Windows.Input.MouseEventHandler move = (_, e) =>
        {
            if (!Kinetic || host.ActualWidth < 1) return;
            var p = e.GetPosition(host);
            cursorX.Aim(Tokens.Unit(p.X / host.ActualWidth));
            hover.Aim(1);
            frames.Wake();
        };
        System.Windows.Input.MouseEventHandler leave = (_, _) =>
        {
            if (!Kinetic || hover.Target == 0) return;
            hover.Aim(0);
            cursorX.Aim(0.5);
            frames.Wake();
        };
        System.Windows.RoutedEventHandler loaded = (_, _) =>
        {
            if (current != null) Select(current, animate: false);
        };
        System.Windows.SizeChangedEventHandler resized = (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - lastWidth) <= 0.5 && Math.Abs(e.NewSize.Height - lastHeight) <= 0.5) return;
            lastWidth = e.NewSize.Width;
            lastHeight = e.NewSize.Height;
            if (current != null) Select(current, animate: false);
        };

        host.MouseMove += move;
        host.MouseLeave += leave;
        host.Loaded += loaded;
        host.SizeChanged += resized;
        cleanup.Add(() =>
        {
            host.MouseMove -= move;
            host.MouseLeave -= leave;
            host.Loaded -= loaded;
            host.SizeChanged -= resized;
        });

        foreach (var b in buttons)
        {
            var button = b;
            if (button.Content is System.Windows.UIElement content)
            {
                var shift = new TranslateTransform();
                content.RenderTransform = shift;
                rowShifts[button] = shift;
                cleanup.Add(() => content.ClearValue(System.Windows.UIElement.RenderTransformProperty));
            }
            Pressure(button, down =>
            {
                if (!Kinetic || !ready || !host.IsLoaded) return;
                if (down) pressedButton = button;
                double rowY = button.TranslatePoint(new System.Windows.Point(0, 0), host).Y;
                if (down) pull.Aim(Math.Sign(rowY - posY.X));
                load.Set(down);
                frames.Wake();
            });
        }

        frames.Add(dt =>
        {
            if (!Kinetic)
            {
                if (current != null) Select(current, animate: false);
                return false;
            }
            flow.Follow(posY, dt, Tokens.Segment, tune.Damping, 2.0, Dynamics.SegmentSpeed, tune);
            if (load.Active) load.Step(dt, tune);
            pull.Step(dt, 82 * tune.Time, 1);
            hover.Step(dt, Tokens.Glyph * tune.Time, 1);
            cursorX.Step(dt, 100 * tune.Time, 1);
            Draw();
            return posY.Active || flow.Active || load.Active || pull.Active || hover.Active || cursorX.Active;
        });

        return Select;
    }
}
