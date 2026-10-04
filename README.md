# Miya Island v0.7.0

Windows 10/11 桌面上的小岛：音乐、任务与提醒、下载、截图，以及独立悬浮歌词。Liquid Glass 外壳支持平滑展开、收起与位置记忆。

## 使用

下载发布页的 exe，退出旧版后双击打开。普通条悬停展开；小胶囊和小圆单击展开。在设置中选择收起样式，鼠标离开后自动回到所选形态。

- **音乐**：系统媒体会话、上一首/播放/下一首、系统音量、LRCLIB 同步歌词与本地 LRC 导入。
- **任务**：添加、完成、删除任务；一次性、每天、每周指定日期提醒。提醒卡支持完成、延后和忽略。
- **下载**：粘贴直接下载链接，选择保存位置并查看进度。只显示小岛发起的下载。
- **截图**：自动收起后打开 Windows 截图工具；也可按 Win + Shift + S。结果复制到剪贴板，保存由系统截图工具完成。
- **设置**：待机标题、字体、文字/指示灯颜色、呼吸速度、缩放、自动收起与位置锁定。
- **独立歌词**：小岛与歌词可分别隐藏，通过托盘图标找回；托盘菜单还可以截图或彻底退出程序。

音乐软件需要支持 Windows 系统媒体控制。在线歌词未匹配时可以导入带时间标签的 .lrc 文件。

## 本地数据

数据目录为 `%LocalAppData%\MiyaIsland`：任务在 `tasks.json`，旧 `reminders.json` 首次读取时自动迁移；外观及位置在 `appearance.json`；歌词缓存位于 `lyrics`。任务与设置保存在本机，在线歌词匹配会向 LRCLIB 查询歌曲信息。

## 从源码运行

安装 .NET 8 SDK（或 Visual Studio 2022 的“.NET 桌面开发”），打开 `MiyaIsland.sln` 运行。验证与单文件发布：

```powershell
dotnet build -c Release
dotnet test tests/MiyaIsland.Core.Tests -c Release
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

发布文件在 `bin\Release\net8.0-windows10.0.19041.0\win-x64\publish`。
