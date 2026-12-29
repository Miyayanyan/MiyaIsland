using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.ComponentModel;
using MiyaIsland.Models;
using static MiyaMotion.Tokens;

namespace MiyaMotion;

public partial class Host
{
    internal static AppearanceSettings? Settings;
    internal static readonly Tokens tune = new();
    static bool Kinetic => Settings?.CanAnimateMicroInteractions() ?? true;
    readonly FrameLoop frames = new();
    readonly List<Action> cleanup = new();
    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
        "Kind", typeof(string), typeof(Host), new PropertyMetadata(null, Attached));
    public static string GetKind(DependencyObject o) => (string)o.GetValue(KindProperty);
    public static void SetKind(DependencyObject o,string value) => o.SetValue(KindProperty,value);

    static void Attached(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Grid root) return;
        Host? host = null;
        root.Loaded += (_,_) =>
        {
            if (host != null) return;
            if (GetKind(root) == "Segments")
            {
                host = new Host();
                host.Segments(root);
                return;
            }
            if (root.TemplatedParent is not Control control) return;
            host = new Host();
            host.Connect(root,control,GetKind(root));
        };
        root.Unloaded += (_,_) => { host?.Dispose(); host = null; };
    }

    internal void Dispose()
    {
        frames.Stop();
        foreach(var action in cleanup) action();
        cleanup.Clear();
    }

    void Overlay(Panel panel,FrameworkElement native,FrameworkElement art)
    {
        native.Opacity = 0;
        panel.Children.Insert(panel.Children.IndexOf(native),art);
        cleanup.Add(()=> { panel.Children.Remove(art); native.ClearValue(UIElement.OpacityProperty); });
    }

    void Pressure(ButtonBase b,Action<bool> change)
    {
        var prop = DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty,b.GetType());
        EventHandler listener = (_,_) => change(b.IsPressed);
        prop.AddValueChanged(b,listener);
        cleanup.Add(()=>prop.RemoveValueChanged(b,listener));
    }

    void Connect(Grid root,Control c,string kind)
    {
        T Part<T>(string key) where T:class => (T)c.Template.FindName(key,c);
        if(c is Button button)
        {
            var layer = Part<Border>("BackgroundLayer");
            var art = new LiquidSurface(button.Background);
            art.SetBinding(LiquidSurface.FillProperty, new System.Windows.Data.Binding("Background") { Source = button });
            Overlay(root,layer,art);
            bool icon = kind=="Icon" || kind=="Lens";
            var pointer = new Axis(.5);
            var y = new Axis(.5);
            var light = new Axis();
            var contact = new Contact();
            var glyph = new TranslateTransform();
            if(icon && root.Children.OfType<ContentPresenter>().FirstOrDefault() is {} presenter)
            {
                presenter.RenderTransform = glyph;
                cleanup.Add(()=>presenter.ClearValue(UIElement.RenderTransformProperty));
            }
            void Draw()
            {
                if(root.ActualWidth < 1 || root.ActualHeight < 1) return;
                double u=2*pointer.X-1,v=2*y.X-1;
                var shape=Outline.Button(root.ActualWidth,root.ActualHeight,u,v,contact,icon,tune,kind=="Lens");
                var f=contact.Flow;
                double load=Unit(contact.Depth),hover=Unit(light.X);
                double reaction=.58*load+.42*f.Energy;
                art.Paint(shape,.5+.42*u,.32+.28*v+.22*reaction,.13*hover+.21*reaction,
                    (icon?.068:.16)+.23*hover+.31*reaction,-u*(.47*hover+.73*load),
                    2.25-1.83*load-.48*f.Tail,icon||kind=="Ghost"?.085*hover:.2-.09*load);
                glyph.X=u*(.58*hover+.52*load);
                glyph.Y=.48*v*hover+.94*contact.Pressure-.67*f.Tail;
            }
            bool Update(double dt)
            {
                if(!Kinetic)
                {
                    contact.Reset(); light.Snap(button.IsPressed?1:button.IsMouseOver?.55:0);
                    pointer.Snap(.5); y.Snap(.5);
                }
                else
                {
                    contact.Step(dt,tune,icon);
                    light.Step(dt,Glyph,1); pointer.Step(dt,104,1); y.Step(dt,104,1);
                }
                Draw();
                return contact.Active||light.Active||pointer.Active||y.Active;
            }
            void Wake(){ if(Kinetic) frames.Wake(); else Update(0); }
            Pressure(button,down=>{contact.Set(down);if(!down&&Kinetic)frames.Prime();Wake();});
            System.Windows.Input.MouseEventHandler move=(_,e)=>{
                if(!Kinetic)return;
                var pt=e.GetPosition(root);
                pointer.Aim(Unit(pt.X/Math.Max(1,root.ActualWidth)));
                y.Aim(Unit(pt.Y/Math.Max(1,root.ActualHeight)));Wake();
            };
            System.Windows.Input.MouseEventHandler enter=(_,_)=>{light.Aim(1);Wake();};
            System.Windows.Input.MouseEventHandler leave=(_,_)=>{light.Aim(0);pointer.Aim(.5);y.Aim(.5);Wake();};
            SizeChangedEventHandler size=(_,_)=>Draw();
            root.MouseMove+=move; root.MouseEnter+=enter; root.MouseLeave+=leave; root.SizeChanged+=size;
            cleanup.Add(()=>{root.MouseMove-=move;root.MouseEnter-=enter;root.MouseLeave-=leave;root.SizeChanged-=size;});
            frames.Add(Update);
            Draw();
        }
        else if(c is CheckBox box)
        {
            var runner=new Runner(SurfaceKind.Switch);
            runner.Mount(this,Part<Grid>("SwitchThumb"),Pearl());
            runner.TrackLight(this,root);
            var fill=Part<Border>("OnTrack");
            var pos=new Axis();var color=new Axis();
            void Snap()
            {
                pos.Snap(box.IsChecked==true?1:0);color.Snap(pos.X);
                runner.Rest();
                runner.Paint(16*pos.X,16,default,tune);fill.Opacity=color.X;
            }
            RoutedEventHandler changed=(_,_)=>{
                if(!Kinetic){Snap();return;}
                pos.Aim(box.IsChecked==true?1:0);color.Aim(pos.Target);frames.Prime();frames.Wake();
            };
            box.Checked+=changed;box.Unchecked+=changed;
            cleanup.Add(()=>{box.Checked-=changed;box.Unchecked-=changed;});
            Pressure(box,down=>{if(Kinetic){runner.Contact(down,pos.Target==1?-1:1);frames.Wake();}});
            frames.Add(dt=>{
                if(!Kinetic){Snap();return false;}
                runner.Follow(pos,dt,tune.Damping,tune);color.Step(dt,Toggle+Follow,1);
                runner.Paint(pos.X*16,16,runner.Flow,tune);fill.Opacity=Unit(color.X);
                return runner.Moving||pos.Active||color.Active;
            });
            Snap();
        }
        else if(c is Slider slider)
        {
            var thumb=Part<Thumb>("SliderThumb");
            thumb.ApplyTemplate();
            if(thumb.Template.FindName("Knob",thumb) is not Grid knob)return;
            var runner=new Runner(SurfaceKind.Volume);
            runner.Mount(this,knob,Pearl());runner.TrackLight(this,root);
            var direct=new DirectMotion();
            RoutedPropertyChangedEventHandler<double> change=(_,e)=>{
                if(!Kinetic||slider.Maximum<=slider.Minimum)return;
                direct.Travel(Math.Max(0,slider.ActualWidth-thumb.ActualWidth)*(e.NewValue-e.OldValue)/(slider.Maximum-slider.Minimum));
                frames.Wake();
            };
            DragStartedEventHandler start=(_,_)=>{if(Kinetic){runner.Contact(true);frames.Wake();}};
            DragCompletedEventHandler end=(_,_)=>{runner.Contact(false);frames.Wake();};
            slider.ValueChanged+=change; thumb.DragStarted+=start;thumb.DragCompleted+=end;
            cleanup.Add(()=>{slider.ValueChanged-=change;thumb.DragStarted-=start;thumb.DragCompleted-=end;});
            frames.Add(dt=>{
                if(!Kinetic){direct.Reset();runner.Rest();}
                else {direct.Step(dt,tune);runner.Step(dt,tune);}
                runner.Paint(0,0,direct.State,tune);
                return runner.Moving||direct.Active;
            });
            runner.Paint(0,0,default,tune);
        }
        else if(c is ComboBox menu) Menu(menu);
        else if(c is ToolTip && Kinetic)
        {
            var a=new Axis();a.Aim(1);
            var lift=new TranslateTransform(0,6);root.RenderTransform=lift;root.Opacity=0;
            frames.Add(dt=>{
                if(Kinetic)a.Step(dt,Card,1);else a.Snap(1);
                root.Opacity=Unit(a.X);lift.Y=Math.Round(6*(1-root.Opacity));return a.Active;
            });
            cleanup.Add(()=>{root.Opacity=1;root.ClearValue(UIElement.RenderTransformProperty);});
            frames.Wake();
        }
    }

    static Brush Pearl()=>new LinearGradientBrush(Colors.White,Color.FromRgb(218,210,249),76);
}
