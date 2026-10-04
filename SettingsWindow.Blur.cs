using System.Windows;
using System.Windows.Controls;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class SettingsWindow
{
    partial void BuildBlur(StackPanel panel)
    {
        var check=new CheckBox {Style=(Style)FindResource("ToggleSwitch"),IsChecked=_settings.ExperimentalBlur,IsEnabled=NativeBlurController.IsSupported,VerticalAlignment=VerticalAlignment.Center};
        check.Checked+=(_,_)=>{_settings.ExperimentalBlur=true;Changed();if(!NativeBlurController.IsSupported)Refresh();};check.Unchecked+=(_,_)=>{_settings.ExperimentalBlur=false;Changed();};
        Row(panel,"真实背景模糊",check,NativeBlurController.IsSupported?"实验功能，开启时不显示外投影":"当前系统不支持");
    }
}
