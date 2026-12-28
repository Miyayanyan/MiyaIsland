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
        public void Reset()
        {
            Art = null;
            load.Reset();
            liquid.Reset();
            pull.Snap(0);
            hover.Snap(0);
            cursor.Snap(0);
        }

        public void Mount(Stage owner, FrameworkElement part, Brush fill)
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

        public void TrackLight(Stage owner, FrameworkElement input)
        {
            input.MouseMove += (_, e) =>
            {
                if (!owner.Kinetic || Art == null) return;
                var p = e.GetPosition(Art);
                double aim = Dynamics.Signed(2 * p.X / Art.Width - 1);
                if (hover.Target == 1 && cursor.Target == aim) return;
                hover.Aim(1);
                cursor.Aim(aim);
                owner.frames.Wake();
            };
            input.MouseLeave += (_, _) =>
            {
                if (!owner.Kinetic || hover.Target == 0) return;
                hover.Aim(0);
                cursor.Aim(0);
                owner.frames.Wake();
            };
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

        public void Paint(double position, double length, FlowState f, Tokens tune)
        {
            if (Art == null) return;
            bool volume = kind == SurfaceKind.Volume;
            double inset = kind == SurfaceKind.Segment ? .7 : 1.65;
            // Preserve a fraction of overshoot without letting a fast second
            // reversal hit the end squarely or move the slider's grab point.
            double x = position < 0 ? -Dynamics.Reach(-position, .52) :
                position > length ? length + Dynamics.Reach(position - length, .52) : position;
            offset.X = volume ? 0 : x;
            var shape = Outline.Moving(kind, Art.Width, Art.Height, f, load.Pressure, pull.X,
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

    readonly Runner segmentGlass = new(SurfaceKind.Segment);
    readonly Runner volumeGlass = new(SurfaceKind.Volume);
    readonly Runner switchGlass = new(SurfaceKind.Switch);
    readonly DirectMotion dragFlow = new();
    readonly Axis position = new(), pigment = new(), segment = new();
    bool scrubbing;

    static void OnPressure(ButtonBase target, Action<bool> change)
    {
        DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, target.GetType())
            .AddValueChanged(target, (_, _) => change(target.IsPressed));
    }

    void ConnectSelectors()
    {
        var drag = new Axis();
        var rail = new TranslateTransform();
        var travel = new TranslateTransform();
        var thumb = new ScaleTransform();
        var knob = new ScaleTransform();
        var pill = new ScaleTransform();
        Stretch(Pill, pill, travel);
        Border? fill = null;
        var tabs = Segments.Children.Cast<ToggleButton>().ToArray();
        bool redraw = false;

        void Paint()
        {
            if (classic || fill == null) return;
            fill.Opacity = Unit(pigment.X);
            if (Kinetic)
            {
                switchGlass.Paint(position.X * 16, 16, switchGlass.Flow, tune);
                segmentGlass.Paint(segment.X * 80, 160, segmentGlass.Flow, tune);
                volumeGlass.Paint(0, 0, dragFlow.State, tune);
                return;
            }
            // Motion 01 reference. Symmetric stretch follows absolute speed.
            double stretch = Unit(Math.Abs(position.V) * tune.Time / 14) * tune.Strain;
            rail.X = position.X * 16;
            thumb.ScaleX = 1 + .19 * stretch;
            thumb.ScaleY = 1 - .083 * stretch;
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
        OnPressure(Switch, down =>
        {
            if (!Kinetic) return;
            switchGlass.Contact(down, position.Target == 1 ? -1 : 1);
            frames.Wake();
        });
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
            OnPressure(tabs[i], down =>
            {
                if (!Kinetic) return;
                segmentGlass.Contact(down, Dynamics.Signed(index - segment.X));
                frames.Wake();
            });
            tabs[i].KeyDown += (_, e) =>
            {
                if (e.Key != Key.Left && e.Key != Key.Right) return;
                int next = (index + (e.Key == Key.Left ? 2 : 1)) % 3;
                Choose(next);
                tabs[next].Focus();
                e.Handled = true;
            };
        }
        segmentGlass.TrackLight(this, SegmentWell);
        switchGlass.TrackLight(this, Switch);
        volumeGlass.TrackLight(this, Volume);
        ConnectVolume(drag);
        refresh.Add(() => redraw = true);
        setup.Add(() =>
        {
            Apply(Switch, "ToggleSwitch");
            Apply(Volume, typeof(Slider));
            segmentGlass.Reset();
            switchGlass.Reset();
            volumeGlass.Reset();
            dragFlow.Reset();
            Pill.Visibility = classic ? Visibility.Hidden : Visibility.Visible;
            foreach (var tab in tabs)
                if (classic) tab.ClearValue(TemplateProperty);
                else tab.Template = (ControlTemplate)FindResource(Kinetic ? "GlassHit" : "Bare");
            if (classic) return;
            fill = Part<Border>(Switch, "OnTrack");
            var switchThumb = Part<Grid>(Switch, "SwitchThumb");
            var inner = Part<Thumb>(Volume, "SliderThumb");
            inner.ApplyTemplate();
            var sliderKnob = Part<Grid>(inner, "Knob");
            if (Kinetic)
            {
                var pearl = new LinearGradientBrush(Colors.White, Color.FromRgb(218, 210, 249), 76);
                pearl.Freeze();
                switchGlass.Mount(this, switchThumb, pearl);
                segmentGlass.Mount(this, Pill, Pill.Background);
                volumeGlass.Mount(this, sliderKnob, pearl);
            }
            else
            {
                Stretch(switchThumb, thumb, rail);
                sliderKnob.RenderTransform = knob;
            }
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
            if (Kinetic)
            {
                // Do not dirty static drawings when an unrelated control moves.
                if (redraw || position.Active || switchGlass.Moving)
                {
                    switchGlass.Follow(position, dt, damping, tune);
                    switchGlass.Paint(position.X * 16, 16, switchGlass.Flow, tune);
                }
                if (redraw || segment.Active || segmentGlass.Moving)
                {
                    segmentGlass.Follow(segment, dt, damping, tune);
                    segmentGlass.Paint(segment.X * 80, 160, segmentGlass.Flow, tune);
                }
                if (redraw || dragFlow.Active || volumeGlass.Moving)
                {
                    dragFlow.Step(dt, tune);
                    volumeGlass.Step(dt, tune);
                    volumeGlass.Paint(0, 0, dragFlow.State, tune);
                }
                redraw = false;
                if (fill != null && pigment.Active)
                {
                    Advance(pigment, dt, Toggle + Follow, 1);
                    fill.Opacity = Unit(pigment.X);
                }
                return position.Active || segment.Active || pigment.Active || switchGlass.Moving ||
                    segmentGlass.Moving || dragFlow.Active || volumeGlass.Moving;
            }
            bool active = Advance(position, dt, Toggle, damping) | Advance(pigment, dt, Toggle + Follow, 1)
                | Advance(segment, dt, Segment, damping) | Advance(drag, dt, drag.Target == 1 ? Drag : Release);
            Paint();
            return active;
        });
    }

    // Absolute mapping also works when multiple input packets arrive between
    // layout passes and the last Thumb offset is still stale.
    void SeekVolume(Track track, double pointer)
    {
        double t = Dynamics.TrackFraction(pointer, track.ActualWidth, track.Thumb.ActualWidth);
        Volume.Value = Volume.Minimum + (Volume.Maximum - Volume.Minimum) * (track.IsDirectionReversed ? 1 - t : t);
    }

    void ConnectVolume(Axis drag)
    {
        VolumeReadout.Text = $"{Volume.Value:0} %";
        Volume.ValueChanged += (_, e) =>
        {
            VolumeReadout.Text = $"{e.NewValue:0} %";
            if (!Kinetic) return;
            double range = Math.Max(0, Volume.ActualWidth - 14);
            dragFlow.Travel(range * (e.NewValue - e.OldValue) / (Volume.Maximum - Volume.Minimum));
            frames.Wake();
        };
        void Grip(bool down)
        {
            if (!Live) return;
            if (Kinetic) volumeGlass.Contact(down);
            else if (down) drag.Aim(1);
            else drag.Release(.57 * tune.Rebound, Release * tune.Time / 1000);
            frames.Wake();
        }
        Volume.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => Grip(true)), true);
        Volume.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => Grip(false)), true);

        // Keep WPF Thumb dragging intact. Motion 02 also permits starting a
        // continuous scrub anywhere on the track with no seek tween.
        void Seek(MouseEventArgs e)
        {
            var track = Part<Track>(Volume, "PART_Track");
            SeekVolume(track, e.GetPosition(track).X);
        }
        void EndScrub()
        {
            if (!scrubbing) return;
            scrubbing = false;
            if (Volume.IsMouseCaptured) Volume.ReleaseMouseCapture();
            Grip(false);
        }
        Volume.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!Kinetic || Part<Thumb>(Volume, "SliderThumb").IsMouseOver) return;
            Volume.Focus();
            if (!Volume.CaptureMouse()) return;
            scrubbing = true;
            Grip(true);
            Seek(e);
            e.Handled = true;
        };
        Volume.PreviewMouseMove += (_, e) =>
        {
            if (scrubbing) { Seek(e); e.Handled = true; }
        };
        Volume.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!scrubbing) return;
            Seek(e);
            EndScrub();
            e.Handled = true;
        };
        Volume.LostMouseCapture += (_, _) => EndScrub();
        setup.Add(() => { if (scrubbing) EndScrub(); });
    }
}
