using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static MiyaMotion.Tokens;

namespace MiyaMotion;

public partial class Host
{
    // A single, persistent contour moves along each rail. Native template parts
    // underneath remain arranged and continue to own keyboard and pointer input.
    sealed class Runner
    {
        readonly SurfaceKind kind;
        readonly Contact load = new();
        readonly Flow liquid = new();
        readonly Axis pull = new(), hover = new(), cursor = new();
        readonly TranslateTransform offset = new();
        public LiquidSurface? Art { get; private set; }
        public FlowState Flow => liquid.State;
        public bool Moving => liquid.Active || load.Active || pull.Active || hover.Active || cursor.Active;

        public Runner(SurfaceKind kind) => this.kind = kind;
        public void Rest()
        {
            load.Reset();
            liquid.Reset();
            pull.Snap(0);
            hover.Snap(0);
            cursor.Snap(0);
        }

        public void Mount(Host owner, FrameworkElement part, Brush fill)
        {
            Art = new LiquidSurface(fill, kind != SurfaceKind.Segment)
            {
                Width = part.Width, Height = part.Height, Margin = part.Margin,
                HorizontalAlignment = part.HorizontalAlignment, VerticalAlignment = part.VerticalAlignment,
                RenderTransform = offset
            };
            owner.Overlay((Panel)VisualTreeHelper.GetParent(part), part, Art);
        }

        public void Contact(bool down, double bias = 0)
        {
            if (down) pull.Aim(bias);
            load.Set(down);
        }

        public void TrackLight(Host owner, FrameworkElement input)
        {
            System.Windows.Input.MouseEventHandler move = (_, e) =>
            {
                if (!Kinetic || Art == null) return;
                var p = e.GetPosition(Art);
                double aim = Dynamics.Signed(2 * p.X / Art.Width - 1);
                if (hover.Target == 1 && cursor.Target == aim) return;
                hover.Aim(1);
                cursor.Aim(aim);
                owner.frames.Wake();
            };
            System.Windows.Input.MouseEventHandler leave = (_, _) =>
            {
                if (!Kinetic || hover.Target == 0) return;
                hover.Aim(0);
                cursor.Aim(0);
                owner.frames.Wake();
            };
            input.MouseMove+=move;input.MouseLeave+=leave;
            owner.cleanup.Add(()=>{input.MouseMove-=move;input.MouseLeave-=leave;});
        }

        public void Step(double dt, Tokens tune)
        {
            if (load.Active) load.Step(dt, tune);
            pull.Step(dt, 82 * tune.Time, 1);
            hover.Step(dt, Glyph * tune.Time, 1);
            cursor.Step(dt, 100 * tune.Time, 1);
        }

        public void Follow(Axis axis, double dt, double damping, Tokens tune)
        {
            bool isSwitch = kind == SurfaceKind.Switch;
            liquid.Follow(axis, dt, isSwitch ? Toggle : Segment, damping,
                isSwitch ? 16 : 80, isSwitch ? Dynamics.SwitchSpeed : Dynamics.SegmentSpeed, tune);
            Step(dt, tune);
        }

        public void Paint(double position, double length, FlowState f, Tokens tune, double? width = null)
        {
            if (Art == null) return;
            bool volume = kind == SurfaceKind.Volume;
            double inset = kind == SurfaceKind.Segment ? .7 : 1.65;
            // Preserve a fraction of overshoot without letting a fast second
            // reversal hit the end squarely or move the slider's grab point.
            double x = position < 0 ? -Dynamics.Reach(-position, .52) :
                position > length ? length + Dynamics.Reach(position - length, .52) : position;
            offset.X = volume ? 0 : x;
            var shape = Outline.Moving(kind, width ?? Art.Width, Art.Height, f, load.Pressure, pull.X,
                volume ? 12 : x + inset, volume ? 12 : length - x + inset, tune);
            double light = tune.Material;
            double push = Unit(load.Depth);
            double energy = light * (.46 * f.Energy + .54 * push);
            double lag = f.Tail * light;
            double sheen = hover.X * tune.Light;
            double spot = .36 + .3 * cursor.X * hover.X +
                          light * (.23 * f.Front - .13 * f.Tail + .09 * pull.X * push);
            Art.Paint(shape, Unit(spot), .11 + .24 * energy, .13 + .34 * energy + .11 * sheen,
                .25 + .53 * energy + .13 * sheen, -1.65 * lag - .45 * cursor.X * sheen,
                1.5 + .62 * Math.Abs(lag) - .93 * push * light, .17 + .09 * energy);
        }
    }

}
