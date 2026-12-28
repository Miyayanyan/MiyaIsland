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
        _backdrop??=new BackdropCapture(this,BackdropImage,()=>_appearance.CaptureFps(_expanded||_greetingVisible||_activeReminder is not null),()=>((App)Application.Current).BackgroundBlurFailed());
        _glassBackdrop ??= new LiquidGlassBackdrop(IslandHost, BackdropImage, _backdrop);
        _backdrop.PauseSampling = _morphing || _islandDragging || _windowSliding || _barResizing;
        _backdrop.SetEnabled(_appearance.BackgroundBlur,_appearance.HideFromCapture);
        var notchGeo = CurrentNotchGeometry(_currentShape);
        double hostWidth = IsTopDocked ? notchGeo.TotalWidth : _currentShape.Width;
        var x = (CanvasWidth - hostWidth) / 2;
        var interactive = _appearance.LiquidRefraction && !_appearance.ReduceMotion && !_appearance.QuietMode;
        var motion = interactive && _bodyClock?.Running == true ? _bodyOptics.X : interactive && _morphing ? Math.Sin(Math.PI * DesktopCompat.Clamp(MorphProgress, 0, 1)) : 0;
        var lucent = ConfigureLucent(_backdrop.Enabled && _appearance.LiquidRefraction && _appearance.LucentGlass,
            interactive, motion);
        _backdrop.SetLucentBlur(_appearance.BlurStrength, lucent, _appearance.GlassQuality);
        bool wasLucent = ClassicFinish.Visibility == Visibility.Collapsed;
        ClassicFinish.Visibility = lucent ? Visibility.Collapsed : Visibility.Visible;
        ShadowPlate.Visibility = !lucent && !IsTopDocked ? Visibility.Visible : Visibility.Collapsed;
        NotchShadowPlate.Visibility = !lucent && IsTopDocked ? Visibility.Visible : Visibility.Collapsed;
        NotchRimPath.Visibility = !lucent && IsTopDocked ? Visibility.Visible : Visibility.Collapsed;
        if (lucent && wasLucent) return;
        if (!lucent) BackdropImage.Margin = new Thickness(-x, -CanvasMargin, 0, 0);
        BackdropLayer.Visibility = !lucent && _backdrop.Enabled ? Visibility.Visible : Visibility.Collapsed;
        _glassBackdrop.Update(new Rect(x, CanvasMargin, hostWidth, _currentShape.Height),
            _currentShape.Radius, _appearance.BlurStrength, !lucent && _appearance.LiquidRefraction, interactive, motion, material: _appearance);
    }
    public void NotifyBackdropFailure() => ShowCompact(L10n.T("背景模糊暂时不可用", "Background blur is temporarily unavailable"));
}
