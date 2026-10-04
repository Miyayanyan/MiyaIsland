using System.Windows;
using System.Windows.Media;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class FloatingLyricsWindow
{
    private NativeBlurController? _blur;
    private System.Windows.Media.Effects.Effect? _originalShadow;
    private void ApplyBlur()
    {
        var height=_preferences.LyricShowNext?ExpandedHeight:CollapsedHeight;
        var bounds=new Rect(CanvasMargin,CanvasMargin,LyricWidth,height);
        var enabled=_preferences.ExperimentalBlur && (_blur?.Apply(true,bounds,_preferences.LyricShowNext?24:22)??true);
        if(!enabled)_blur?.Apply(false,bounds,0);
        if(_preferences.ExperimentalBlur && !enabled)_preferences.ExperimentalBlur=false;
        var background=((Brush)FindResource("Brush.IslandBase")).Clone();background.Opacity=enabled?.55:1;ShadowPlate.Background=background;ShadowPlate.Effect=enabled?null:_originalShadow;
    }
}
