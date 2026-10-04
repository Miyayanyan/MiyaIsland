using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class MainWindow
{
    private NativeBlurController? _blur;
    private void UpdateBlur()
    {
        var requested=_appearance.ExperimentalBlur;
        var bounds=new Rect((CanvasWidth-_currentShape.Width)/2*GetScale(),CanvasMargin*GetScale(),_currentShape.Width*GetScale(),_currentShape.Height*GetScale());
        var enabled=requested && (_blur?.Apply(true,bounds,_currentShape.Radius*GetScale())??true);
        if(requested && !enabled){_appearance.ExperimentalBlur=false;_appearanceService.Save(_appearance);}
        if(!enabled)_blur?.Apply(false,bounds,0);
        var background=((Brush)FindResource("Brush.IslandBase")).Clone();background.Opacity=enabled?.55:1;ShadowPlate.Background=background;
        ShadowPlate.Effect=enabled?null:IslandShadow;
    }
}
