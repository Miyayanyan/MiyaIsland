# Miya Motion 交互实验室

独立 WPF 预览，基于 MiyaIsland v1.4.4（4930a5c）。在 Windows 10/11 x64 上解压到普通目录，运行 MiyaMotion.exe。需要 .NET Framework 4.8 或 4.8.1，保留同目录的 .config。程序未签名。关闭窗口即可退出，删除目录即可移除。

## 建议先这样试

1. 如果 Windows 已关闭动画，预览会自动勾选「减少动态效果」。在窗口里关掉它和「安静模式」，选择 Miya Motion。所有设置只在本次运行有效。
2. 轻触玻璃，比较快点、按住一秒、移出再松开。计数只记录有效点击。锁形图标可单独切换。提示卡片可点「关闭」退出。
3. 在音乐、任务、传送间来回跳转，反复切换悬浮歌词。按住模拟音量的白色滑块突然反向。读数来自 WPF Slider.Value，系统音量不变。
4. 切换下拉菜单内容，然后收起并展开列表。换内容不会重播错峰。用 Tab、空格、左右方向键、Alt+↓ 和 Esc 复查键盘反馈。
5. 连点岛顶反向展开，展开即可试播放、暂停和上下首。这里仅模拟状态，不播放音频。右侧六条参数实时生效，错峰间隔用于下一次入场。恢复默认不会重置交互状态。
6. 选择「原版 v1.4.4」对照，保留当前值。开启任一静态选项会覆盖两种模式，停用装饰动效。右下角统计最近一段运动回调的平均值和峰值，每 60 次回调或停帧时更新。

## 实现

- Stage.view、Live.xslt 和 MiyaMotion.csproj 只为实验程序生成 XAML。原版直接链接玻璃按钮、图标按钮、ToggleSwitch、TaskSegment、Slider、ComboBox 及键盘焦点模板。实验版在构建时去掉模板内的动画时钟，保留控件、焦点和内容呈现器。原版的列表与提示用 Motion.Reveal 近似，模拟岛沿用普通模式的 340/260 ms 展开与收起曲线。两边共用模拟内容和固定点击区。
- MotionCore.cs 集中时标与错峰，按实际帧间隔解析求解二阶阻尼运动。改目标保留位移和速度，释放叠加短脉冲，按钮只压背景。开关和分段底板用瞬时速度控制横向延伸。滑块保留原生指针捕获，形变仅作用于 Knob。按压、切换、释放、展开分别用不同时间尺度。参数百分比是相对默认强度，时标表示响应速度，静止阈值决定实际停帧时间。
- FrameLoop.cs 只在运动期间订阅 CompositionTarget.Rendering，收敛后解除订阅。输入立即提交状态，无动画完成回调依赖。Reveals.cs 以 40 ms 间隔、最多 150 ms 延迟组织行入场，反向时取消等待。提示用手动关闭，避免超时回调干扰重复点击。
- Island.cs 让同一圆角几何控制窗口内剪裁与玻璃边缘，复用 LiquidGlassEffect 和 LiquidGlass.hlsl。高光和折射跟随速度衰减。固定插画承担采样源，未接入桌面捕获。按钮用径向高光、边缘和阴影层模拟受力，不额外创建模糊管线。Miya Round、IslandText 轮廓及 PerMonitorV2 沿用主工程。
- 无正式程序入口、托盘、联网、开机启动或偏好写入。没有加载主窗口，未接触刘海、顶部吸附、液态拉脱逻辑。实验窗口不会读取正式程序的安静模式偏好。

## 验证与边界

在仓库根目录执行以下命令，构建需要 .NET 8 或更新的 SDK。Windows 下加 --smoke 会写 stage.png 和 smoke.txt 并自动关闭，仅用于测试。

```
dotnet build tests/MotionPlayground/MiyaMotion.csproj -c Release
dotnet run --project tests/MotionPlayground/Probe -c Release
tests\MotionPlayground\bin\Release\net48\MiyaMotion.exe --smoke
```

Probe 用同一份运动内核跑反向输入、长按、延迟取消、收敛与计算耗时。Windows 结果见包内 smoke.txt。回调计时只包含运动计算和 WPF 属性更新，不含后续排版、GPU、显示器或端到端输入延迟。CI 的程序化输入不能代替真机拖动、不同 DPI 和高刷屏手感检查。低矮屏幕会出现滚动条。缺少着色器编译支持时退回基础玻璃。
