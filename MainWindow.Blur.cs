using System.Windows;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class MainWindow
{
    private BackdropCapture? _backdrop;
    private LiquidGlassBackdrop? _glassBackdrop;
    private void UpdateBlur()
    {
        if(BackdropImage is null || _appearance is null)return;
        _backdrop??=new BackdropCapture(this,BackdropImage,()=>_appearance.ReduceMotion?4:_expanded||_greetingVisible||_activeReminder is not null?15:8,()=>((App)Application.Current).BackgroundBlurFailed());
        _glassBackdrop ??= new LiquidGlassBackdrop(IslandHost, BackdropImage, _backdrop);
        _backdrop.SetEnabled(_appearance.BackgroundBlur,_appearance.HideFromCapture);
        var x = (CanvasWidth - _currentShape.Width) / 2;
        BackdropImage.Margin = new Thickness(-x, -CanvasMargin, 0, 0);
        var interactive = _appearance.LiquidRefraction && !_appearance.ReduceMotion && !_appearance.QuietMode;
        var motion = interactive && _morphing ? Math.Sin(Math.PI * Math.Clamp(MorphProgress, 0, 1)) : 0;
        var lucent = ConfigureLucent(_backdrop.Enabled && _appearance.LiquidRefraction && _appearance.LucentGlass,
            interactive, motion);
        ClassicFinish.Visibility = ShadowPlate.Visibility = lucent ? Visibility.Collapsed : Visibility.Visible;
        BackdropLayer.Visibility = !lucent && _backdrop.Enabled ? Visibility.Visible : Visibility.Collapsed;
        _glassBackdrop.Update(new Rect(x, CanvasMargin, _currentShape.Width, _currentShape.Height),
            _currentShape.Radius, _appearance.BlurStrength, !lucent && _appearance.LiquidRefraction, interactive, motion);
        ShadowPlate.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty,"Brush.IslandBase");
    }
    public void NotifyBackdropFailure() => ShowCompact("背景模糊暂时不可用");
}
