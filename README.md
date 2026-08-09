# Miya Island

一个面向 Windows 10/11 的桌面灵动岛原型。它固定在屏幕顶部中央，可展开显示系统音乐、同步歌词、音量、本地提醒、下载进度和 AI 快捷入口。

## 已实现

- 顶部居中、无边框、透明、始终置顶的悬浮岛
- 悬停或单击展开，离开后自动收起
- 读取 Windows 当前媒体会话，显示歌名和歌手
- 播放/暂停、上一首、下一首
- 在线匹配同步歌词，显示上一句、当前句和下一句
- 歌词随系统媒体播放时间逐句更新，收起时显示当前歌词
- 歌词本地缓存与 `.lrc` 文件导入
- 系统主音量调节
- 本地日程提醒与持久化保存
- 内置 URL 下载器和实时进度
- ChatGPT 快捷入口
- 自定义待机标题、标题字体和文字颜色
- 自定义指示灯颜色、呼吸动画与呼吸速度
- 70%～160% 整体等比例缩放
- 外观设置自动保存在本机，可一键恢复默认
- 设置入口与安全退出按钮

## 运行

1. 在 Windows 10/11 安装 Visual Studio 2022 Community。
2. 安装器中勾选“.NET 桌面开发”。
3. 双击 `MiyaIsland.csproj`。
4. 等待 NuGet 自动恢复，然后按 `F5`。

如果音乐信息没有出现，请确认音乐软件或浏览器支持 Windows 系统媒体控制。歌词来自 LRCLIB；歌曲没有匹配结果时可导入带时间标签的 `.lrc` 文件。下载模块只能准确显示由本程序发起的下载。

## 发布为 EXE

在项目目录打开终端：

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

生成文件位于：

```text
bin\Release\net8.0-windows10.0.19041.0\win-x64\publish\
```

## 隐私

提醒数据只保存在 `%LocalAppData%\MiyaIsland\reminders.json`，歌词缓存在 `%LocalAppData%\MiyaIsland\lyrics`，外观设置保存在 `%LocalAppData%\MiyaIsland\appearance.json`。AI 按钮只打开 ChatGPT，不会读取或上传本地文件。
