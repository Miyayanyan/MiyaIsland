using System.Windows;
using System.Windows.Controls;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class SettingsWindow
{
    private BackdropCapture? _backdrop;
    public void ApplyBackdrop()
    {
        _backdrop??=new BackdropCapture(this,BackdropImage,()=>_settings.ReduceMotion?4:8,()=>((App)Application.Current).BackgroundBlurFailed());
        _backdrop.SetEnabled(_settings.BackgroundBlur,_settings.HideFromCapture);
        _backdrop.SetRadius(520,_settings.BlurStrength);
        BackdropLayer.Visibility=_backdrop.Enabled?Visibility.Visible:Visibility.Collapsed;
    }
    partial void BuildBlur(StackPanel panel)
    {
        if (BackdropCapture.IsSupported)
        {
            int current = !_settings.BackgroundBlur ? 0 : !_settings.LiquidRefraction ? 1 : _settings.LucentGlass ? 3 : 2;
            Choice(panel,"背景效果",["关闭","柔和模糊","经典折射","Lucent 液态玻璃"],current,i =>
            {
                _settings.BackgroundBlur = i != 0;
                if (i != 0) { _settings.LiquidRefraction = i >= 2; _settings.LucentGlass = i == 3; }
                Dispatcher.InvokeAsync(Refresh);
            });
            if (_settings.BackgroundBlur)
                Percent(panel,"模糊强度",0,100,_settings.BlurStrength,v=>_settings.BlurStrength=v);
        }
        else panel.Children.Add(Hint("背景采样需要 Windows 10 2004 或更新版本。"));
        Toggle(panel,"减少动态效果",_settings.ReduceMotion,v=>
        {
            _settings.ReduceMotion=v;Dispatcher.InvokeAsync(Refresh);
        },"停止律动和呼吸，简化展开与切换");
        if (_settings.CanAnimateGlass())
            Toggle(panel,"音乐律动",_settings.GlassMusicWave,v=>_settings.GlassMusicWave=v,"展开后，鼠标悬停时玻璃边缘随音乐起伏");
        if (BackdropCapture.IsSupported)
            Toggle(panel,"截图和录屏时隐藏",_settings.HideFromCapture,v=>_settings.SetHiddenFromCapture(v),
                "作用于小岛、歌词和设置。关闭时，背景采样仍可能短暂影响录屏。");
    }
}
