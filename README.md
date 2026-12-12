# Miya Island v0.7.2 · Lucent 预览版 2

在「完整设置 → 外观」打开「背景模糊」，将「小岛与歌词的玻璃效果」切换到「Lucent 液态玻璃」。升级保留原来的选择。想看清折射，可以先选 Clear Glass，把小岛移到有明暗交界的壁纸上。

小岛和悬浮歌词按轮廓方向折射桌面。鼠标悬停或按压时，小岛上沿会随指针起伏，播放音乐时还会跟随音量变化。指针移开后，上沿恢复平滑。音乐律动可以单独关闭。开启「减少动态效果」或「安静模式」会暂停液态交互。截图隐藏和背景模糊可以分开设置。

光学算法移植自 [Lucent Obsidian 3.0.10](https://github.com/Ayoub-Yone/Lucent-Obsidian/blob/v3.0.10/crates/lucent-render/src/glass.wgsl)，见 [MIT 许可和版权说明](THIRD-PARTY/Lucent.txt)。WPF 版本沿用 GDI 局部采样，在一张单行纹理中共享上沿高度与斜率，通过单次 HLSL 渲染近似多层折射。文字和交互层独立。

Windows 10/11 桌面上的小岛：音乐、任务与提醒、下载、截图，以及独立的悬浮歌词。外观是 Liquid Glass 风格，支持平滑展开、收起和位置记忆。

## 使用

在 [Releases](../../releases) 页面下载，先退出旧版，再双击打开。单个文件，不用安装。

- **`MiyaIsland.exe`（完整版，推荐）**：约 75 MB，下载后直接就能用。
- **`MiyaIsland-Lite.exe`（轻量版）**：约 27 MB，大约是完整版的三分之一。需要电脑装有 [.NET 8 桌面运行时](https://dotnet.microsoft.com/download/dotnet/8.0)；没装的话，第一次打开时 Windows 会提示并带你去微软官网下载，装一次就好。

- **普通条**：鼠标移上去展开；**小胶囊 / 小圆**：单击展开。鼠标离开后会回到你选的收起样式。
- **音乐**：系统媒体会话，上一首 / 播放 / 下一首，系统音量，在线同步歌词，也可以导入本地 LRC。没找到歌词时，点歌词框可以重新查找。
- **任务**：添加、完成、删除；一次性、每天、每周指定几天提醒。提醒卡可以选完成、延后或忽略。
- **下载**：粘贴直接下载链接，选保存位置，查看进度。
- **截图**：小岛先收起，再打开 Windows 截图工具（也可以按 Win + Shift + S）。
- **悬浮歌词**：独立于小岛，可以单行或双行显示。拖到屏幕中线附近会自动吸附并显示参考线（按住 Alt 不吸附）；「⋯」菜单里有一键「水平居中」、锁定位置、字号、对齐、时钟和封面。
- **外观**：烟紫 / Milk / Rose / Lavender / Midnight / Clear Glass 六种玻璃风格，也可以自定义颜色和浓度；背景模糊和模糊强度；呼吸灯颜色；头像与开机问候；安静模式。
- **截图和录屏时隐藏小岛**：可以在设置或托盘菜单里开关。开启隐藏时，背景持续采样。关闭隐藏时，保留背景模糊和玻璃折射，使用最近一次取景。窗口显示、移动或调整大小后会重新取景，背后的视频和窗口内容不会实时更新。取景的一瞬间窗口会临时从捕获中排除，随后恢复可见。旧版开启模糊但未单独勾选隐藏的用户，升级后截图将能看到小岛。
- **启动**：在「设置 → 启动」选择是否开机自启动，以及启动时是否显示桌面小岛。托盘的临时隐藏由当前窗口记忆。
- **字体**：默认内置 Miya Round 圆体，覆盖界面、英文和常用简体中文。罕用字由 Windows 字体补齐。设置中可以继续为主岛标题和悬浮歌词选择系统字体。
- 找不到窗口时，去任务栏右下角的托盘找小岛图标。

音乐软件需要把正在播放的歌曲告诉 Windows（系统媒体控制）。简单的判断方法：放歌时按一下键盘的音量键，如果音量弹窗里能看到歌名和封面，小岛就能识别。Spotify、浏览器里的网页播放器等都支持；部分音乐软件的旧版本不支持，更新到最新版通常就好了。

## 隐私

任务、设置、头像和歌词缓存都只保存在本机 `%LocalAppData%\MiyaIsland`。实时玻璃的桌面帧只在内存中用于渲染。

查找在线歌词时，会把**歌名、歌手和时长**发给 [LRCLIB](https://lrclib.net)；没找到时，再发给网易云音乐的公开搜索接口。网易云的接口是非官方的，以后可能会失效，失效时小岛会静默跳过它。除此之外不会联网，也不收集任何使用数据。

## 从源码运行

安装 .NET 8 SDK（或 Visual Studio 2022 的“.NET 桌面开发”），打开 `MiyaIsland.sln` 运行。验证与单文件发布：

```powershell
dotnet build -c Release
dotnet test tests/MiyaIsland.Core.Tests -c Release
dotnet publish MiyaIsland.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

`docs/v0.7/` 里是这一版的设计方案、任务说明和验收报告。

## 致谢

- 玻璃效果的视觉参考来自 JoyTaung 的 Figma 社区文件「iOS 26 Liquid Glass Simulation」。本项目的设计稿和代码是另外实现的，没有使用其中的素材。
- Miya Round 是 [975 圆体](https://github.com/lxgw/975Yuan/tree/37b753f408b25d3ab3d25cbddb5dd9dacca0289a) 的 Regular 字重子集，包含常用简体中文、拉丁字母和界面文字，按 [SIL Open Font License 1.1](Assets/Fonts/OFL.txt) 分发。
- 音频控制使用 [NAudio](https://github.com/naudio/NAudio)（MIT）。
- 在线歌词来自 [LRCLIB](https://lrclib.net)。
- 由 Miyayanyan 设计和测试，Claude 与 Codex 协作开发。

### 实时折射实现

评估了 [WPF-Liquid-Glass-Effect](https://github.com/dragosniamtu/WPF-Liquid-Glass-Effect/tree/5351f7c1854a241c04739cd485acb9946d7f370f) 的桌面采集和像素折射。该版本使用 .NET 10、x64 原生预览包和外置 GLSL。其[第三方声明](https://github.com/dragosniamtu/WPF-Liquid-Glass-Effect/blob/5351f7c1854a241c04739cd485acb9946d7f370f/THIRD-PARTY-NOTICES.md)说明了预览包的单独许可证，以及原示例着色器的再分发限制。

MiyaIsland 的 HLSL 在 Windows 上编译为 WPF 支持的 `ps_2_0`，沿用项目现有的 .NET 8、桌面采集和单文件打包。着色器只处理背景图层。若着色器初始化失败，原有背景模糊会接管。如果桌面采集不可用，则使用玻璃预设底色。「减少动效」和「安静模式」保留静态折射，关闭鼠标驱动的折射变化。

## 许可证

[MIT](LICENSE)
