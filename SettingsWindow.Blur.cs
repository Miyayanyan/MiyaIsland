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
            Choice(panel, L10n.T("小岛与歌词背景效果", "Backdrop Glass Effect"),
                [L10n.T("关闭", "Off"), L10n.T("柔和模糊", "Soft Blur"), L10n.T("经典折射", "Classic Refraction"), L10n.T("Lucent 液态玻璃", "Lucent Liquid Glass")],
                current, i =>
            {
                _settings.BackgroundBlur = i != 0;
                if (i != 0) { _settings.LiquidRefraction = i >= 2; _settings.LucentGlass = i == 3; }
                Dispatcher.InvokeAsync(Refresh);
            });
            if (_settings.BackgroundBlur)
            {
                Percent(panel, L10n.T("磨砂程度", "Frost Blur"), 0, 100, _settings.BlurStrength, v => _settings.BlurStrength = v);
                Choice(panel, L10n.T("渲染模式", "Render Quality"),
                    [L10n.T("高画质", "High"), L10n.T("均衡", "Balanced"), L10n.T("省电", "Eco")],
                    _settings.GlassQuality == "High" ? 0 : _settings.GlassQuality == "Eco" ? 2 : 1,
                    i => _settings.GlassQuality = new[] { "High", "Balanced", "Eco" }[i]);
                panel.Children.Add(Hint(L10n.T(
                    "改变背景采样频率和采样精细度；呼吸、展开和悬停动画始终跟随屏幕刷新。磨砂是真正的模糊，背景没变化时不会重复计算和上传。",
                    "Adjusts backdrop capture rate and blur sampling; UI animations always run at display refresh rate and skip unchanged frames.")));
            }
            if (_settings.BackgroundBlur && _settings.LiquidRefraction && _settings.LucentGlass)
            {
                // 材质编辑器：100% 就是升级前的固定光学参数，旧样式不受影响。
                Percent(panel, L10n.T("折射强度", "Refraction"), 0, 200, _settings.GlassRefraction, v => _settings.GlassRefraction = v);
                Percent(panel, L10n.T("色散", "Dispersion"), 0, 200, _settings.GlassDispersion, v => _settings.GlassDispersion = v);
                Percent(panel, L10n.T("边缘高光", "Edge Highlight"), 0, 200, _settings.GlassHighlight, v => _settings.GlassHighlight = v);
                Row(panel, L10n.T("材质", "Material"), ActionButton(L10n.T("恢复默认材质", "Reset Material"), () =>
                {
                    _settings.GlassRefraction = _settings.GlassDispersion = _settings.GlassHighlight = _settings.GlassSaturation = 100;
                    Changed(); Refresh();
                }, "Button.Ghost"));
            }
        }
        else panel.Children.Add(Hint(L10n.T("背景采样需要 Windows 10 2004 或更新版本。", "Backdrop sampling requires Windows 10 2004 or newer.")));
        panel.Children.Add(Hint(L10n.T("设置窗口使用静态材质，不进行实时桌面采样。", "Settings uses a static material with no live desktop capture.")));
        Toggle(panel, L10n.T("减少动态效果", "Reduce Motion"), _settings.ReduceMotion, v =>
        {
            _settings.ReduceMotion = v; Dispatcher.InvokeAsync(Refresh);
        }, L10n.T("停止律动和呼吸，简化展开与切换", "Disables waves and breathing, and simplifies transitions"));
        if (_settings.CanAnimateGlass())
            Toggle(panel, L10n.T("音乐律动", "Glass Music Wave"), _settings.GlassMusicWave, v => _settings.GlassMusicWave = v,
                L10n.T("展开后，鼠标悬停时玻璃边缘随音乐起伏", "Subtle edge ripples react to playback on hover"));
        if (BackdropCapture.IsSupported)
            Toggle(panel, L10n.T("截图和录屏时隐藏", "Hide from Screenshots & Recording"), _settings.HideFromCapture, v => _settings.SetHiddenFromCapture(v),
                L10n.T("作用于小岛、歌词和设置。关闭时，背景采样仍可能短暂影响录屏。", "Applies to Island, Lyrics, and Settings windows."));
    }

    partial void BuildMicroInteractions(StackPanel panel)
    {
        if (_settings.ReduceMotion || _settings.QuietMode)
        {
            panel.Children.Add(Hint(_settings.QuietMode
                ? L10n.T("安静模式下已暂停微交互动效", "Micro-interactions are paused in Quiet Mode")
                : L10n.T("已开启「减少动态效果」，微交互动效已简化为静态切换", "Micro-interactions are simplified while Reduce Motion is enabled")));
            return;
        }
        Toggle(panel, L10n.T("液态拖拽黏连", "Liquid Drag Tether"), _settings.LiquidDragEnabled, v => _settings.LiquidDragEnabled = v,
            L10n.T("从屏幕顶边往下拖小岛时带弹性黏连张力，拉过阈值自动弹开脱离", "Elastic liquid tension when pulling down from the top bezel before popping free"));
        Toggle(panel, L10n.T("玻璃边缘随指针微光", "Pointer Border Glow"), _settings.PointerBorderGlowEnabled, v => _settings.PointerBorderGlowEnabled = v,
            L10n.T("鼠标滑过小岛与音乐卡片时，边框顺着指针亮起柔和折射高光", "Soft specular highlight follows your pointer along glass borders"));
        Toggle(panel, L10n.T("轻盈点击星光", "Click Sparks"), _settings.ClickSparkEnabled, v => _settings.ClickSparkEnabled = v,
            L10n.T("点击播放、切歌、勾选任务或磁吸脱离时绽放细微光丝", "Delicate light sparks on playback, task completion, and dock snap"));
        Toggle(panel, L10n.T("滑动胶囊弹簧切换", "Sliding Tab Spring"), _settings.SlidingTabSpringEnabled, v => _settings.SlidingTabSpringEnabled = v,
            L10n.T("切换音乐 / 任务 / 互传时，高亮胶囊带弹性拉伸滑过去", "Spring-eased pill slide when switching Music, Tasks, and Transfer"));
        Choice(panel, L10n.T("切歌与问候文字动效", "Text Reveal Effect"),
            [L10n.T("柔焦浮现", "Soft Blur"), L10n.T("轻解密", "Decrypt"), L10n.T("普通切换", "None")],
            _settings.EffectiveTextRevealMode switch { "Decrypt" => 1, "None" => 2, _ => 0 },
            i => _settings.TextRevealMode = new[] { "Blur", "Decrypt", "None" }[i]);
    }
}
