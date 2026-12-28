using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static MiyaMotion.Tokens;
namespace MiyaMotion;

public partial class Host
{
    void Menu(ComboBox menu)
    {
        var phase=new Axis();
        var flow=new Flow();
        var scale=new ScaleTransform();
        var move=new TranslateTransform();
        var glass=(Grid)menu.Template.FindName("PopupGlass",menu);
        glass.RenderTransform=new TransformGroup{Children={scale,move}};
        var rows=new List<(FrameworkElement view,Axis a,TranslateTransform shift)>();
        void Clear()
        {
            foreach(var row in rows){row.view.Opacity=1;row.view.ClearValue(UIElement.RenderTransformProperty);}
            rows.Clear();
        }
        void Populate()
        {
            if(!menu.IsDropDownOpen||!Kinetic||rows.Count!=0)return;
            for(int i=0;i<Math.Min(8,menu.Items.Count);i++)
            {
                if(menu.ItemContainerGenerator.ContainerFromIndex(i) is not ComboBoxItem item)continue;
                item.ApplyTemplate();
                if(item.Template?.FindName("Root",item) is not Grid grid || grid.Children.Count<2)continue;
                var view=(FrameworkElement)grid.Children[1];
                var a=new Axis(); a.Aim(1,tune.Delay(i));
                var shift=new TranslateTransform(0,-5);
                view.RenderTransform=shift;view.Opacity=0;
                rows.Add((view,a,shift));
            }
        }
        EventHandler opened=(_,_)=>{
            if(!Kinetic)return;
            phase.Aim(1); Populate();frames.Wake();
        };
        EventHandler closed=(_,_)=>{Clear();phase.Aim(0);if(phase.Active)frames.Wake();};
        menu.DropDownOpened+=opened;menu.DropDownClosed+=closed;
        cleanup.Add(()=>{menu.DropDownOpened-=opened;menu.DropDownClosed-=closed;Clear();scale.ScaleX=scale.ScaleY=1;move.Y=0;});
        frames.Add(dt=>{
            if(!Kinetic){Clear();phase.Snap(0);flow.Reset();scale.ScaleX=scale.ScaleY=1;move.Y=0;return false;}
            if(phase.Active)Populate();
            flow.Follow(phase,dt,MenuTime,.98,1,8,tune);
            var f=flow.State;
            scale.ScaleX=1-.026*f.Energy;
            scale.ScaleY=1+.026*f.Front-.016*f.Tail-.12*(1-Unit(phase.X));
            move.Y=-5*(1-Unit(phase.X))-2*f.Tail;
            bool live=phase.Active||flow.Active;
            foreach(var row in rows)
            {
                row.a.Step(dt,MenuTime,1);
                row.view.Opacity=Unit(row.a.X);row.shift.Y=Math.Round(-5*(1-row.view.Opacity));
                live|=row.a.Active;
            }
            return live;
        });
    }
}
