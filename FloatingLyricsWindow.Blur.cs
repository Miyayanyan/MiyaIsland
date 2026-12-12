using System.Windows;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class FloatingLyricsWindow
{
    private BackdropCapture? _backdrop;
    private LiquidGlassBackdrop? _glassBackdrop;
    private void ApplyBlur()
    {
        _backdrop??=new BackdropCapture(this,BackdropImage,()=>_preferences.ReduceMotion?4:_expanded?15:8,()=>((App)Application.Current).BackgroundBlurFailed());
        _glassBackdrop ??= new LiquidGlassBackdrop(LyricHost, BackdropImage, _backdrop);
        _backdrop.SetEnabled(_preferences.BackgroundBlur, _preferences.HideFromCapture);
        _backdrop.SetLucentBlur(_preferences.LiquidRefraction && _preferences.LucentGlass ? _preferences.BlurStrength : 0);
        var height = LyricHost.ActualHeight > 0 ? LyricHost.ActualHeight : CollapsedHeight;
        _glassBackdrop.Update(new Rect(CanvasMargin, CanvasMargin, LyricWidth, height),
            LyricBorder.CornerRadius.TopLeft, _preferences.BlurStrength, _preferences.LiquidRefraction,
            !_preferences.ReduceMotion && !_preferences.QuietMode, lucent: _preferences.LucentGlass);
        BackdropLayer.Visibility=_backdrop.Enabled?Visibility.Visible:Visibility.Collapsed;
        ShadowPlate.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty,"Brush.IslandBase");
    }
}
