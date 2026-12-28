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
}
