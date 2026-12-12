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
        _backdrop.SetEnabled(_settings.BackgroundBlur,_settings.HideFromCapture);_backdrop.SetRadius(520,_settings.BlurStrength);
        BackdropLayer.Visibility=_backdrop.Enabled?Visibility.Visible:Visibility.Collapsed;
    }
    partial void BuildBlur(StackPanel panel)
    {
        var check=new CheckBox {Style=(Style)FindResource("ToggleSwitch"),IsChecked=_settings.BackgroundBlur,IsEnabled=BackdropCapture.IsSupported,VerticalAlignment=VerticalAlignment.Center};
        check.Checked+=(_,_)=>{_settings.BackgroundBlur=true;Changed();};check.Unchecked+=(_,_)=>{_settings.BackgroundBlur=false;Changed();};
        Row(panel,"背景模糊",check,BackdropCapture.IsSupported?"柔化小岛背后的桌面画面":"需要 Windows 10 2004 或更新版本");
        var optics = new ComboBox { ItemsSource = new[] { "柔和模糊", "液态折射（经典）", "Lucent 液态玻璃" },
            SelectedIndex = _settings.LiquidRefraction ? (_settings.LucentGlass ? 2 : 1) : 0, Width = 160, IsEnabled = check.IsChecked == true };
        var wave = new CheckBox { Style = (Style)FindResource("ToggleSwitch"), IsChecked = _settings.GlassMusicWave };
        wave.Checked += (_, _) => { _settings.GlassMusicWave = true; Changed(); };
        wave.Unchecked += (_, _) => { _settings.GlassMusicWave = false; Changed(); };
        void SyncWave() => wave.IsEnabled = optics.IsEnabled && optics.SelectedIndex == 2;
        optics.IsEnabledChanged += (_, _) => SyncWave();
        optics.SelectionChanged += (_, _) =>
        {
            _settings.LiquidRefraction = optics.SelectedIndex > 0;
            _settings.LucentGlass = optics.SelectedIndex == 2;
            SyncWave();
            Changed();
        };
        SyncWave();
        check.Checked += (_, _) => optics.IsEnabled = true;
        check.Unchecked += (_, _) => optics.IsEnabled = false;
        Row(panel, "小岛与歌词的玻璃效果", optics);
        Row(panel, "音乐律动", wave, "Lucent 模式下，小岛边缘随系统播放音量起伏。安静模式和减少动态效果会暂停律动。");
        var group=new StackPanel {Orientation=Orientation.Horizontal,IsEnabled=_settings.BackgroundBlur && BackdropCapture.IsSupported};
        var value=new TextBlock {Text=$"{_settings.BlurStrength:0}%",Width=40,VerticalAlignment=VerticalAlignment.Center};value.SetResourceReference(TextBlock.ForegroundProperty,"Brush.Ink2");
        var slider=new Slider {Minimum=0,Maximum=100,Value=_settings.BlurStrength,Width=125};
        slider.ValueChanged+=(_,e)=>{_settings.BlurStrength=Math.Round(e.NewValue);value.Text=$"{_settings.BlurStrength:0}%";Changed();};
        check.Checked+=(_,_)=>group.IsEnabled=true;check.Unchecked+=(_,_)=>group.IsEnabled=false;
        group.Children.Add(slider);group.Children.Add(value);Row(panel,"模糊强度",group);
        var hide=new CheckBox {Style=(Style)FindResource("ToggleSwitch"),IsChecked=_settings.IsHiddenFromCapture(),IsEnabled=BackdropCapture.IsSupported,VerticalAlignment=VerticalAlignment.Center};
        hide.Checked+=(_,_)=>{_settings.SetHiddenFromCapture(true);Changed();};
        hide.Unchecked+=(_,_)=>{var hadBlur=_settings.BackgroundBlur;_settings.SetHiddenFromCapture(false);Changed();if(hadBlur)Dispatcher.BeginInvoke(new Action(Refresh));};
        check.Checked+=(_,_)=>hide.IsChecked=true;
        check.Unchecked+=(_,_)=>hide.IsChecked=_settings.HideFromCapture;
        Row(panel,"截图和录屏时隐藏小岛",hide,"关闭后会暂停实时背景效果，小岛会出现在截图里");
    }
}
