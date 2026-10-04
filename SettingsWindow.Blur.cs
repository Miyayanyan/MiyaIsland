using System.Windows;
using System.Windows.Controls;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class SettingsWindow
{
    private BackdropCapture? _backdrop;
    public void ApplyBackdrop()
    {
        _backdrop??=new BackdropCapture(this,BackdropImage,()=>_settings.ReduceMotion?4:15,()=>((App)Application.Current).BackgroundBlurFailed());
        _backdrop.SetEnabled(_settings.BackgroundBlur);_backdrop.SetRadius(520);
        BackdropLayer.Visibility=_backdrop.Enabled?Visibility.Visible:Visibility.Collapsed;
    }
    partial void BuildBlur(StackPanel panel)
    {
        var check=new CheckBox {Style=(Style)FindResource("ToggleSwitch"),IsChecked=_settings.BackgroundBlur,IsEnabled=BackdropCapture.IsSupported,VerticalAlignment=VerticalAlignment.Center};
        check.Checked+=(_,_)=>{_settings.BackgroundBlur=true;Changed();};check.Unchecked+=(_,_)=>{_settings.BackgroundBlur=false;Changed();};
        Row(panel,"背景模糊",check,BackdropCapture.IsSupported?"开启后截图和录屏时小岛会隐身，需要截图时可以临时关闭":"需要 Windows 10 2004 或更新版本");
    }
}
