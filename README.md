# Miya Island · Pocket 1.1.0

[下载 Windows 11 x64 便携版（1.1.0）](https://github.com/Miyayanyan/MiyaIsland/releases/download/v1.1.0/MiyaIsland-1.1.0-Pocket.zip) · [更新说明](docs/release-notes/v1.1.0.md)

1.1.0 新增可选的自托管 VPS 中转：手机发文件、电脑自动收到，电脑离线时先暂存、上线补收，还有剪贴板同步和服务器状态。服务器由使用者自己部署，程序不内置任何服务器地址或令牌。注意：电脑到服务器走钉指纹的 HTTPS，但手机网页那一段通常是未加密的 HTTP（Safari / 快捷指令不认自签证书），私密内容请勿走这条路。详见 [VPS 中转说明](docs/vps-relay.md)。不用 VPS 也完全没问题，局域网扫码直传照旧。

完整解压后双击 `MiyaIsland.exe`，保留同目录的 `lib` 和配置文件。手机端使用浏览器即可。

**互传连不上时**，先确认两台设备连着同一个可信的家庭 Wi-Fi。手机或电脑任一端的 VPN 都可能阻止局域网访问。检查 VPN 是否允许本地连接，重新开启互传并扫码。小岛的「连不上？查看网络诊断」可帮助检查当前程序的网络权限。

在「设置 → 玻璃与动效 → 背景效果」选择「Lucent 液态玻璃」。升级保留原来的选择。想看清折射，可以先选 Clear Glass，把小岛移到有明暗交界的壁纸上。

小岛和悬浮歌词按轮廓方向折射桌面。小岛收起时保持圆角轮廓。展开后悬停或按压时，小岛上沿会随指针起伏，播放音乐时还会跟随音量变化。指针移开后，上沿恢复平滑。音乐律动可以单独关闭。开启「减少动态效果」或「安静模式」会暂停液态交互。截图隐藏和背景模糊可以分开设置。

光学算法移植自 [Lucent Obsidian 3.0.10](https://github.com/Ayoub-Yone/Lucent-Obsidian/blob/v3.0.10/crates/lucent-render/src/glass.wgsl)，见 [MIT 许可和版权说明](THIRD-PARTY/Lucent.txt)。WPF 版本沿用 GDI 局部采样，在一张单行纹理中共享上沿高度与斜率，通过单次 HLSL 渲染近似多层折射。文字和交互层独立。

Windows 10/11 桌面上的小岛：音乐、任务与提醒、手机互传、截图，以及独立的悬浮歌词。外观是 Liquid Glass 风格，支持平滑展开、收起和位置记忆。

## 使用

在 Windows 11 x64 上完整解压 Pocket 包，退出托盘中的旧版，双击 MiyaIsland.exe。保留同目录下的 lib 文件夹与 MiyaIsland.exe.config。使用 Windows 11 自带的 .NET Framework 4.8 或 4.8.1。手机使用浏览器。

- **手机互传**。展开小岛，第三栏是「互传」。同一可信家庭网络下，选择自动识别的 Wi-Fi，点击开启。确认服务已监听所选地址后显示二维码，本机回连检查只提供诊断，不决定是否显示二维码。可以从托盘回到同一会话。切换标签、收起小岛或关闭设置均保留连接，隐藏小岛、结束互传、原地址失效或 15 分钟到期时断开。
- **设置**。齿轮直接打开设置窗口。选中底色和标题都由当前页面决定。日常包括小岛、启动、歌词与提醒，个性化包括玻璃、文字、问候、头像和状态灯。管理中可打开接收文件夹和数据目录。
- **文字**。在「文字与问候 → 笔画显示」切换轮廓绘制和原版灰阶。短标签使用同一套 WPF 字形排版，轮廓模式按字形路径填充。可编辑输入框、复杂符号及长段落保留原生文字渲染。

- **普通条**：鼠标移上去展开；**小胶囊 / 小圆**：单击展开。鼠标离开后会回到你选的收起样式。
- **音乐**：系统媒体会话，上一首 / 播放 / 下一首，系统音量，在线同步歌词，也可以导入本地 LRC。没找到歌词时，点歌词框可以重新查找。
- **任务**：添加、完成、删除；一次性、每天、每周指定几天提醒。提醒卡可以选完成、延后或忽略。
- **截图**：小岛先收起，再打开 Windows 截图工具（也可以按 Win + Shift + S）。
- **悬浮歌词**：独立于小岛，可以单行或双行显示。拖到屏幕中线附近会自动吸附并显示参考线（按住 Alt 不吸附）；「⋯」菜单里有一键「水平居中」、锁定位置、字号、对齐、时钟和封面。
- **外观**：烟紫 / Milk / Rose / Lavender / Midnight / Clear Glass 六种玻璃风格，也可以自定义颜色和浓度；背景模糊和模糊强度；呼吸灯颜色；头像与开机问候；安静模式。
- **截图和录屏时隐藏小岛**。实时背景采样仅用于小岛和悬浮歌词；设置窗口使用不透明的静态主题材质，不采集桌面，仍独立遵循截图隐藏设置。小岛和歌词启用模糊时，两种截图模式都会持续刷新背景。关闭隐藏时，几个窗口合并取景，每秒最多 8 次（减少动效时 4 次），取景瞬间可能在截图或录屏中遗漏小岛。需要稳定录到小岛时请同时关闭隐藏和背景模糊。开启隐藏后，展开时最多每秒 15 次。
- **启动**：在「设置 → 小岛与启动」选择是否开机自启动，以及启动时是否显示桌面小岛。托盘的临时隐藏由当前窗口记忆。
- **字体**：默认内置 Miya Round 圆体，覆盖界面、英文和常用简体中文。罕用字由 Windows 字体补齐。设置中可以继续为主岛标题和悬浮歌词选择系统字体。
- 找不到窗口时，去任务栏右下角的托盘找小岛图标。

音乐软件需要把正在播放的歌曲告诉 Windows（系统媒体控制）。简单的判断方法：放歌时按一下键盘的音量键，如果音量弹窗里能看到歌名和封面，小岛就能识别。Spotify、浏览器里的网页播放器等都支持；部分音乐软件的旧版本不支持，更新到最新版通常就好了。

## 隐私

任务、设置、头像和歌词缓存都只保存在本机 `%LocalAppData%\MiyaIsland`。实时玻璃的桌面帧只在内存中用于渲染。

查找在线歌词时，会把**歌名、歌手和时长**发给 [LRCLIB](https://lrclib.net)；没找到时，再发给网易云音乐的公开搜索接口。网易云的接口是非官方的，以后可能会失效，失效时小岛会静默跳过它。

手机互传默认关闭，只在点击开启后监听所选局域网地址，使用明文 HTTP。请勿在公共网络使用，不要外发配对链接和二维码。一次只配对一台手机，15 分钟后、隐藏小岛或点结束互传时断开，未完成的传输会中断。单文件上限 512 MB，手机上传合计 2 GB，列表上限 100 条，文字每条最多 10000 个字符。

## 从源码运行

开发环境需要 .NET 10 SDK。Pocket 桌面端以 .NET Framework 4.8 为目标，核心测试通过 .NET 10 运行。请在 Windows 上验证桌面交互。

```powershell
dotnet build MiyaIsland.csproj -c Release
dotnet test tests/MiyaIsland.Core.Tests -c Release
dotnet test tests/MiyaIsland.Windows.Tests -c Release
```

在干净构建后运行 `python tools/package-pocket.py`，生成的便携压缩包位于 `bin` 目录。包中附带各组件的 SHA-256 和许可文件。

`docs/v0.7/` 保留了早期版本的设计记录。

## 致谢

- 玻璃效果的视觉参考来自 JoyTaung 的 Figma 社区文件「iOS 26 Liquid Glass Simulation」。本项目的设计稿和代码是另外实现的，没有使用其中的素材。
- Miya Round 是 [975 圆体](https://github.com/lxgw/975Yuan/tree/37b753f408b25d3ab3d25cbddb5dd9dacca0289a) 的 Regular 字重子集，包含常用简体中文、拉丁字母和界面文字，按 [SIL Open Font License 1.1](Assets/Fonts/OFL.txt) 分发。
- 互传二维码使用 [QRCoder](THIRD-PARTY/QRCoder.txt)（MIT）。
- 音频控制使用 [NAudio](https://github.com/naudio/NAudio)（MIT）。
- 在线歌词来自 [LRCLIB](https://lrclib.net)。
- 由 Miyayanyan 设计和测试，Claude 与 Codex 协作开发。

### 实时折射实现

评估了 [WPF-Liquid-Glass-Effect](https://github.com/dragosniamtu/WPF-Liquid-Glass-Effect/tree/5351f7c1854a241c04739cd485acb9946d7f370f) 的桌面采集和像素折射。该版本使用 .NET 10、x64 原生预览包和外置 GLSL。其[第三方声明](https://github.com/dragosniamtu/WPF-Liquid-Glass-Effect/blob/5351f7c1854a241c04739cd485acb9946d7f370f/THIRD-PARTY-NOTICES.md)说明了预览包的单独许可证，以及原示例着色器的再分发限制。

MiyaIsland 的 HLSL 在 Windows 上编译为 WPF 支持的 `ps_2_0`，Pocket 版使用 .NET Framework 4.8 和本地桌面采集。着色器只处理背景图层。若着色器初始化失败，原有背景模糊会接管。如果桌面采集不可用，则使用玻璃预设底色。「减少动效」和「安静模式」保留静态折射，关闭鼠标驱动的折射变化。

## 许可证

[MIT](LICENSE)
