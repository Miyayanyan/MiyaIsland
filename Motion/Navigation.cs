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
        return index=>{axis.Aim(index);frames.Wake();};
    }

    void Segments(Grid root)
    {
        var buttons = ((StackPanel)root.Children[0]).Children.OfType<RadioButton>().ToArray();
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
        void Select(bool animate)
        {
            var tab = buttons.FirstOrDefault(b => b.IsChecked == true);
            if (tab == null || tab.ActualWidth <= 2) return;
            double x = tab.TranslatePoint(new System.Windows.Point(), root).X + 1;
            double w = tab.ActualWidth - 2;
            glass.Art.Width = w;
            if (animate && Kinetic && width.X > 0)
            {
                position.Aim(x);
                width.Aim(w);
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
        System.Windows.SizeChangedEventHandler resize = (_, _) => Select(false);
        foreach (var b in buttons)
        {
            b.ApplyTemplate();
            var surface = (Border)b.Template.FindName("Surface", b);
            surface.Background = Brushes.Transparent;
            b.Checked += changed;
            b.SizeChanged += resize;
            cleanup.Add(() => {
                surface.ClearValue(Border.BackgroundProperty);
                b.Checked -= changed;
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
}
