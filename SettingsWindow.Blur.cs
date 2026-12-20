using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class SettingsWindow
{
    // Screenshot visibility is independent of the glass renderer. Settings never samples the desktop.
    private bool? _captureHidden;
    public void ApplyCapturePreference()
    {
        if (!BackdropCapture.IsSupported) return;
        var handle = new WindowInteropHelper(this).Handle;
        var hide = _settings.HideFromCapture;
        if (handle == IntPtr.Zero || _captureHidden == hide) return;
        if (SetWindowDisplayAffinity(handle, hide ? 0x11u : 0u))
            _captureHidden = hide;
        else
            System.Diagnostics.Trace.TraceWarning("Settings capture affinity: " + Marshal.GetLastWin32Error());
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    partial void BuildBlur(StackPanel panel)
    {
        if (BackdropCapture.IsSupported)
        {
            int current = !_settings.BackgroundBlur ? 0 : !_settings.LiquidRefraction ? 1 : _settings.LucentGlass ? 3 : 2;
            Choice(panel,"小岛与歌词背景效果",["关闭","柔和模糊","经典折射","Lucent 液态玻璃"],current,i =>
            {
                _settings.BackgroundBlur = i != 0;
                if (i != 0) { _settings.LiquidRefraction = i >= 2; _settings.LucentGlass = i == 3; }
                Dispatcher.InvokeAsync(Refresh);
            });
            if (_settings.BackgroundBlur)
            {
                Percent(panel,"磨砂程度",0,100,_settings.BlurStrength,v=>_settings.BlurStrength=v);
                Choice(panel,"渲染模式",["高画质","均衡","省电"],
                    _settings.GlassQuality=="High"?0:_settings.GlassQuality=="Eco"?2:1,
                    i=>_settings.GlassQuality=new[]{"High","Balanced","Eco"}[i]);
                panel.Children.Add(Hint("只改变背景采样频率；呼吸、展开和悬停动画始终跟随屏幕刷新。背景没变化时不会重复上传。"));
            }
            if (_settings.BackgroundBlur && _settings.LiquidRefraction && _settings.LucentGlass)
            {
                // 材质编辑器：100% 就是升级前的固定光学参数，旧样式不受影响。
                Percent(panel,"折射强度",0,200,_settings.GlassRefraction,v=>_settings.GlassRefraction=v);
                Percent(panel,"色散",0,200,_settings.GlassDispersion,v=>_settings.GlassDispersion=v);
                Percent(panel,"边缘高光",0,200,_settings.GlassHighlight,v=>_settings.GlassHighlight=v);
                Percent(panel,"饱和度",0,200,_settings.GlassSaturation,v=>_settings.GlassSaturation=v);
                Row(panel,"材质",ActionButton("恢复默认材质",()=>{
                    _settings.GlassRefraction=_settings.GlassDispersion=_settings.GlassHighlight=_settings.GlassSaturation=100;
                    Changed();Refresh();
                },"Button.Ghost"));
            }
        }
        else panel.Children.Add(Hint("背景采样需要 Windows 10 2004 或更新版本。"));
        panel.Children.Add(Hint("设置窗口使用静态材质，不进行实时桌面采样。"));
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
